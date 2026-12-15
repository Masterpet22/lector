using NebulaReader.Models;
using SQLite;

namespace NebulaReader.Services;

/// <summary>
/// Persistencia local de biblioteca y progreso de lectura sobre SQLite.
/// </summary>
public sealed class LibraryDatabase : ILibraryDatabase
{
    private const SQLiteOpenFlags DbFlags =
        SQLiteOpenFlags.ReadWrite |
        SQLiteOpenFlags.Create |
        SQLiteOpenFlags.SharedCache;

    private readonly string _databasePath;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private SQLiteAsyncConnection? _connection;

    public LibraryDatabase()
#if WINDOWS
        : this(Path.Combine(AppContext.BaseDirectory, "Data", "nebulareader_library.db3"))
#elif ANDROID
        : this(Path.Combine(FileSystem.AppDataDirectory, "nebulareader_library.db3"))
#else
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NebulaReader", "nebulareader_library.db3"))
#endif
    {
    }

    public LibraryDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = databasePath;
    }

    public async Task CloseAsync()
    {
        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_connection is { } connection)
            {
                _connection = null;
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
        finally { _initLock.Release(); }
    }

    public async Task<IReadOnlyList<BookItem>> GetBooksAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var items = await conn.Table<BookItem>().ToListAsync().ConfigureAwait(false);

        return items
            .OrderBy(b => b.Title, NaturalSortComparer.Instance)
            .ThenBy(b => b.FilePath, NaturalSortComparer.Instance)
            .ToList();
    }

    public async Task<BookItem?> GetBookByPathAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ct.ThrowIfCancellationRequested();

        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<BookItem>()
            .Where(b => b.FilePath == filePath)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
    }

    public async Task SaveBookAsync(BookItem book, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(book);
        ct.ThrowIfCancellationRequested();

        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.InsertOrReplaceAsync(book).ConfigureAwait(false);
    }

    public async Task UpdateBookMetadataAsync(BookItem book, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(book);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        // Una portada puede terminar después de una lectura: no guardar su copia antigua del progreso.
        await conn.ExecuteAsync(
            "UPDATE Books SET CoverThumbnailPath = ?, TotalPages = CASE WHEN ? > 0 THEN ? ELSE TotalPages END, " +
            "Title = CASE WHEN TitleEditedManually = 1 THEN Title ELSE ? END, " +
            "SeriesName = CASE WHEN SeriesEditedManually = 1 THEN SeriesName ELSE ? END, " +
            "Tags = CASE WHEN TagsEditedManually = 1 THEN Tags ELSE ? END, " +
            "Author = CASE WHEN Author IS NULL OR TRIM(Author) = '' THEN ? ELSE Author END, " +
            "PublicationDate = COALESCE(PublicationDate, ?), " +
            "Publisher = CASE WHEN Publisher IS NULL OR TRIM(Publisher) = '' THEN ? ELSE Publisher END, " +
            "Language = CASE WHEN Language IS NULL OR TRIM(Language) = '' THEN ? ELSE Language END, " +
            "Description = CASE WHEN Description IS NULL OR TRIM(Description) = '' THEN ? ELSE Description END, " +
            "MetadataExtracted = ?, DetailedMetadataExtracted = ? WHERE Id = ? AND FilePath = ?",
            book.CoverThumbnailPath, book.TotalPages, book.TotalPages,
            book.Title, book.SeriesName, book.Tags, book.Author, book.PublicationDate,
            book.Publisher, book.Language, book.Description,
            book.MetadataExtracted, book.DetailedMetadataExtracted, book.Id, book.FilePath).ConfigureAwait(false);
    }

    public async Task ClearCoverCacheReferencesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("UPDATE Books SET CoverThumbnailPath = NULL WHERE CoverThumbnailPath IS NOT NULL")
            .ConfigureAwait(false);
    }

    public async Task UpdateProgressAsync(ReadingProgress progress, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        ct.ThrowIfCancellationRequested();

        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var book = await conn.Table<BookItem>()
            .Where(b => b.Id == progress.BookId)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        if (book == null)
        {
            return;
        }

        book.CurrentPage = progress.CurrentPage;
        if (progress.TotalPages > 0)
        {
            book.TotalPages = progress.TotalPages;
        }

        book.LastReadAtUtc = progress.UpdatedAtUtc == default ? DateTime.UtcNow : progress.UpdatedAtUtc;
        book.Status = (book.Format == BookFormat.Epub ? progress.IsFinished :
            book.TotalPages > 0 && book.CurrentPage >= book.TotalPages)
            ? ReadingStatus.Completed
            : ReadingStatus.Reading;

        // No sobrescribir portadas o metadatos que hayan cambiado durante la lectura.
        await conn.ExecuteAsync(
            "UPDATE Books SET CurrentPage = ?, " +
            "TotalPages = CASE WHEN ? > 0 THEN ? ELSE TotalPages END, LastReadAtUtc = ?, Status = ?, " +
            "EpubSpinePath = ?, EpubTextOffset = ?, EpubScrollFraction = ?, " +
            "PdfTextOffset = ?, PdfScrollFraction = ? WHERE Id = ?",
            book.CurrentPage, progress.TotalPages, progress.TotalPages, book.LastReadAtUtc, book.Status,
            progress.EpubSpinePath, progress.EpubTextOffset, progress.EpubScrollFraction,
            progress.PdfTextOffset, progress.PdfScrollFraction, book.Id)
            .ConfigureAwait(false);
    }

    public void UpdateProgressSynchronously(ReadingProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var conn = _connection?.GetConnection();
        if (conn != null)
        {
            using (conn.Lock())
            {
                UpdateProgressCore(conn, progress);
            }
            return;
        }

        var directory = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var direct = new SQLiteConnection(_databasePath, DbFlags);
        direct.CreateTable<BookItem>();
        UpdateProgressCore(direct, progress);
    }

    private static void UpdateProgressCore(SQLiteConnection db, ReadingProgress progress)
    {
        var book = db.Find<BookItem>(progress.BookId);
        if (book == null)
        {
            return;
        }

        var currentPage = progress.CurrentPage;
        var totalPages = progress.TotalPages > 0 ? progress.TotalPages : book.TotalPages;
        var lastReadAtUtc = progress.UpdatedAtUtc == default ? DateTime.UtcNow : progress.UpdatedAtUtc;
        var status = (book.Format == BookFormat.Epub ? progress.IsFinished :
            totalPages > 0 && currentPage >= totalPages)
            ? ReadingStatus.Completed
            : ReadingStatus.Reading;

        db.Execute(
            "UPDATE Books SET CurrentPage = ?, " +
            "TotalPages = CASE WHEN ? > 0 THEN ? ELSE TotalPages END, LastReadAtUtc = ?, Status = ?, " +
            "EpubSpinePath = ?, EpubTextOffset = ?, EpubScrollFraction = ?, " +
            "PdfTextOffset = ?, PdfScrollFraction = ? WHERE Id = ?",
            currentPage, progress.TotalPages, progress.TotalPages, lastReadAtUtc, status,
            progress.EpubSpinePath, progress.EpubTextOffset, progress.EpubScrollFraction,
            progress.PdfTextOffset, progress.PdfScrollFraction, book.Id);
    }

    public async Task<IReadOnlyList<int>> GetBookmarkedPagesAsync(string bookId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var bookmarks = await conn.Table<BookBookmark>()
            .Where(b => b.BookId == bookId)
            .ToListAsync().ConfigureAwait(false);
        return bookmarks.Select(b => b.PageNumber).Order().ToArray();
    }

    public async Task SetBookmarkAsync(string bookId, int pageNumber, bool bookmarked, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageNumber);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var id = BookBookmark.CreateId(bookId, pageNumber);
        if (bookmarked)
        {
            var book = await GetBookByIdAsync(bookId, ct).ConfigureAwait(false);
            if (book == null || (book.TotalPages > 0 && pageNumber > book.TotalPages))
                throw new ArgumentOutOfRangeException(nameof(pageNumber), "La página no pertenece al documento.");
            await conn.InsertOrReplaceAsync(new BookBookmark { Id = id, BookId = bookId, PageNumber = pageNumber })
                .ConfigureAwait(false);
        }
        else
        {
            await conn.DeleteAsync<BookBookmark>(id).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<EpubBookmark>> GetEpubBookmarksAsync(string bookId, CancellationToken ct = default)
    {
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<EpubBookmark>().Where(mark => mark.BookId == bookId)
            .ToListAsync().ConfigureAwait(false);
    }

    public async Task SetEpubBookmarkAsync(EpubBookmark bookmark, bool bookmarked, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bookmark);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        if (bookmarked) await conn.InsertOrReplaceAsync(bookmark).ConfigureAwait(false);
        else await conn.DeleteAsync<EpubBookmark>(bookmark.Id).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<FragmentComment>> GetFragmentCommentsAsync(string bookId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<FragmentComment>().Where(note => note.BookId == bookId)
            .ToListAsync().ConfigureAwait(false);
    }

    public async Task SaveFragmentCommentAsync(FragmentComment comment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(comment);
        ArgumentException.ThrowIfNullOrWhiteSpace(comment.BookId);
        if (string.IsNullOrWhiteSpace(comment.Id) || string.IsNullOrWhiteSpace(comment.Quote) ||
            string.IsNullOrWhiteSpace(comment.AnchorText) || string.IsNullOrWhiteSpace(comment.Comment) ||
            comment.TextOffset < 0 || !comment.Format.IsSupportedBookFormat() ||
            (comment.Format == BookFormat.Epub && string.IsNullOrWhiteSpace(comment.SpinePath)) ||
            (comment.Format.IsVisualReaderFormat() && comment.PageNumber < 1))
            throw new ArgumentException("El comentario o su anclaje es inválido.", nameof(comment));
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var book = await GetBookByIdAsync(comment.BookId, ct).ConfigureAwait(false);
        if (book == null || book.Format != comment.Format)
            throw new InvalidOperationException("El documento ya no está en la biblioteca.");
        var existing = await conn.Table<FragmentComment>().Where(note => note.Id == comment.Id)
            .FirstOrDefaultAsync().ConfigureAwait(false);
        if (existing != null && existing.BookId != comment.BookId)
            throw new InvalidOperationException("El comentario pertenece a otro documento.");
        await conn.InsertOrReplaceAsync(comment).ConfigureAwait(false);
    }

    public async Task DeleteFragmentCommentAsync(string bookId, string commentId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        ArgumentException.ThrowIfNullOrWhiteSpace(commentId);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("DELETE FROM FragmentComments WHERE Id = ? AND BookId = ?", commentId, bookId)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TextHighlight>> GetTextHighlightsAsync(string bookId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<TextHighlight>().Where(item => item.BookId == bookId)
            .ToListAsync().ConfigureAwait(false);
    }

    public async Task SaveTextHighlightAsync(TextHighlight highlight, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(highlight);
        ArgumentException.ThrowIfNullOrWhiteSpace(highlight.BookId);
        if (string.IsNullOrWhiteSpace(highlight.Id) || string.IsNullOrWhiteSpace(highlight.Quote) ||
            string.IsNullOrWhiteSpace(highlight.AnchorText) ||
            highlight.TextOffset < 0 || !highlight.Format.IsSupportedBookFormat() ||
            (highlight.Format == BookFormat.Epub && string.IsNullOrWhiteSpace(highlight.SpinePath)) ||
            (highlight.Format.IsVisualReaderFormat() && highlight.PageNumber < 1) ||
            !HighlightColors.IsValidPdfRectsJson(highlight.PdfRectsJson))
            throw new ArgumentException("El resaltado o su anclaje es inválido.", nameof(highlight));
        highlight.ColorKey = HighlightColors.Normalize(highlight.ColorKey);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var book = await GetBookByIdAsync(highlight.BookId, ct).ConfigureAwait(false);
        if (book == null || book.Format != highlight.Format)
            throw new InvalidOperationException("El documento ya no está en la biblioteca.");
        var existing = await conn.Table<TextHighlight>().Where(item => item.Id == highlight.Id)
            .FirstOrDefaultAsync().ConfigureAwait(false);
        if (existing != null && existing.BookId != highlight.BookId)
            throw new InvalidOperationException("El resaltado pertenece a otro documento.");
        await conn.InsertOrReplaceAsync(highlight).ConfigureAwait(false);
    }

    public async Task DeleteTextHighlightAsync(string bookId, string highlightId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        ArgumentException.ThrowIfNullOrWhiteSpace(highlightId);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("DELETE FROM TextHighlights WHERE Id = ? AND BookId = ?", highlightId, bookId)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PdfPageDrawing>> GetPdfDrawingsAsync(string bookId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<PdfPageDrawing>()
            .Where(item => item.BookId == bookId)
            .OrderBy(item => item.PageNumber)
            .ToListAsync().ConfigureAwait(false);
    }

    public async Task<PdfPageDrawing?> GetPdfPageDrawingAsync(string bookId, int pageNumber, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        if (pageNumber < 1) return null;
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var id = PdfPageDrawing.CreateId(bookId, pageNumber);
        return await conn.Table<PdfPageDrawing>().Where(item => item.Id == id)
            .FirstOrDefaultAsync().ConfigureAwait(false);
    }

    public async Task SavePdfPageDrawingAsync(PdfPageDrawing drawing, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(drawing);
        ArgumentException.ThrowIfNullOrWhiteSpace(drawing.BookId);
        if (drawing.PageNumber < 1 || !double.IsFinite(drawing.PageWidth) || drawing.PageWidth <= 0 ||
            !double.IsFinite(drawing.PageHeight) || drawing.PageHeight <= 0 ||
            !PdfDrawingEngine.IsValidStrokesJson(drawing.StrokesJson, out var strokeCount))
            throw new ArgumentException("El dibujo o sus coordenadas son inválidos.", nameof(drawing));
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var book = await GetBookByIdAsync(drawing.BookId, ct).ConfigureAwait(false);
        if (book == null || !book.Format.IsVisualReaderFormat())
            throw new InvalidOperationException("El documento ya no está en la biblioteca.");
        drawing.Id = PdfPageDrawing.CreateId(drawing.BookId, drawing.PageNumber);
        drawing.StrokeCount = strokeCount;
        if (strokeCount == 0)
        {
            await conn.DeleteAsync<PdfPageDrawing>(drawing.Id).ConfigureAwait(false);
            return;
        }
        await conn.InsertOrReplaceAsync(drawing).ConfigureAwait(false);
    }

    public async Task DeletePdfPageDrawingAsync(string bookId, int pageNumber, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        if (pageNumber < 1) return;
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("DELETE FROM PdfPageDrawings WHERE Id = ? AND BookId = ?",
            PdfPageDrawing.CreateId(bookId, pageNumber), bookId).ConfigureAwait(false);
    }

    public async Task<BookReaderPreferences?> GetReaderPreferencesAsync(string bookId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<BookReaderPreferences>()
            .Where(p => p.BookId == bookId).FirstOrDefaultAsync().ConfigureAwait(false);
    }

    public async Task SaveReaderPreferencesAsync(BookReaderPreferences preferences, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentException.ThrowIfNullOrWhiteSpace(preferences.BookId);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var book = await GetBookByIdAsync(preferences.BookId, ct).ConfigureAwait(false);
        if (book == null) throw new InvalidOperationException("El documento ya no está en la biblioteca.");
        await conn.InsertOrReplaceAsync(preferences).ConfigureAwait(false);
    }

    public async Task DeleteReaderPreferencesAsync(string bookId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.DeleteAsync<BookReaderPreferences>(bookId).ConfigureAwait(false);
    }

    public async Task<BackupImportResult> MergeBackupAsync(LibraryBackup backup, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var added = 0;
        var merged = 0;
        var backupIds = backup.Books.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        var uniqueNames = backup.Books.Where(entry => !string.IsNullOrWhiteSpace(entry.FileName))
            .GroupBy(entry => entry.FileName!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        await conn.RunInTransactionAsync(db =>
        {
            var localBooks = db.Table<BookItem>().ToList();
            var claimedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in backup.Books)
            {
                ct.ThrowIfCancellationRequested();
                var book = db.Find<BookItem>(entry.Id);
                if (book == null && entry.FileName is { } name && uniqueNames.Contains(name))
                {
                    var candidates = localBooks.Where(local =>
                        !local.FilePath.StartsWith("backup://", StringComparison.OrdinalIgnoreCase) &&
                        !backupIds.Contains(local.Id) &&
                        !claimedIds.Contains(local.Id) && local.Format == entry.Format &&
                        string.Equals(BackupBook.GetFileName(local.FilePath), name, StringComparison.OrdinalIgnoreCase) &&
                        (local.TotalPages <= 0 || entry.TotalPages <= 0 || local.TotalPages == entry.TotalPages) &&
                        (string.IsNullOrWhiteSpace(local.ContentFingerprint) ||
                         string.IsNullOrWhiteSpace(entry.ContentFingerprint) ||
                         string.Equals(local.ContentFingerprint, entry.ContentFingerprint, StringComparison.Ordinal)))
                        .Take(2).ToList();
                    if (candidates.Count == 1) book = candidates[0];
                }
                if (book == null)
                {
                    book = new BookItem
                    {
                        Id = entry.Id,
                        FilePath = $"backup://{Uri.EscapeDataString(entry.Id)}",
                        OriginalFilePath = entry.FileName,
                        Title = entry.Title,
                        SeriesName = entry.SeriesName,
                        Tags = entry.Tags,
                        IsFavorite = entry.IsFavorite,
                        Shelf = LibraryBrowseService.NormalizeShelves([entry.Shelf ?? string.Empty]),
                        Author = entry.Author,
                        PublicationDate = entry.PublicationDate,
                        Publisher = entry.Publisher,
                        Language = entry.Language,
                        Description = entry.Description,
                        DetailedMetadataExtracted = entry.DetailedMetadataExtracted,
                        Format = entry.Format,
                        CurrentPage = entry.CurrentPage,
                        EpubSpinePath = entry.EpubSpinePath,
                        EpubTextOffset = entry.EpubTextOffset,
                        EpubScrollFraction = entry.EpubScrollFraction,
                        PdfTextOffset = entry.PdfTextOffset,
                        PdfScrollFraction = entry.PdfScrollFraction,
                        TotalPages = entry.TotalPages,
                        Status = entry.Status,
                        AddedAtUtc = entry.AddedAtUtc == default ? DateTime.UtcNow : entry.AddedAtUtc,
                        LastReadAtUtc = entry.LastReadAtUtc,
                        TitleEditedManually = entry.TitleEditedManually,
                        SeriesEditedManually = entry.SeriesEditedManually,
                        TagsEditedManually = entry.TagsEditedManually,
                        ContentFingerprint = entry.ContentFingerprint
                    };
                    db.Insert(book);
                    added++;
                }
                else
                {
                    // La ruta local gana. El progreso más reciente gana; en empate, gana el local.
                    if (entry.LastReadAtUtc.HasValue &&
                        (!book.LastReadAtUtc.HasValue || entry.LastReadAtUtc.Value > book.LastReadAtUtc.Value))
                    {
                        if (book.TotalPages <= 0) book.TotalPages = entry.TotalPages;
                        book.CurrentPage = book.TotalPages > 0
                            ? Math.Clamp(entry.CurrentPage, 1, book.TotalPages)
                            : entry.CurrentPage;
                        book.EpubSpinePath = entry.EpubSpinePath;
                        book.EpubTextOffset = entry.EpubTextOffset;
                        book.EpubScrollFraction = entry.EpubScrollFraction;
                        book.PdfTextOffset = entry.PdfTextOffset;
                        book.PdfScrollFraction = entry.PdfScrollFraction;
                        book.Status = entry.Status;
                        book.LastReadAtUtc = entry.LastReadAtUtc;
                    }
                    if (entry.TitleEditedManually && !book.TitleEditedManually)
                    {
                        book.Title = entry.Title;
                        book.TitleEditedManually = true;
                    }
                    if (entry.SeriesEditedManually && !book.SeriesEditedManually)
                    {
                        book.SeriesName = entry.SeriesName;
                        book.SeriesEditedManually = true;
                    }
                    if (entry.TagsEditedManually && !book.TagsEditedManually)
                    {
                        book.Tags = entry.Tags;
                        book.TagsEditedManually = true;
                    }
                    else if (!book.TagsEditedManually && string.IsNullOrWhiteSpace(book.Tags)) book.Tags = entry.Tags;
                    book.IsFavorite |= entry.IsFavorite;
                    if (!string.IsNullOrWhiteSpace(entry.Shelf))
                    {
                        book.Shelf = LibraryBrowseService.NormalizeShelves([book.Shelf ?? string.Empty, entry.Shelf]);
                    }
                    if (string.IsNullOrWhiteSpace(book.Author)) book.Author = entry.Author;
                    if (book.PublicationDate == null) book.PublicationDate = entry.PublicationDate;
                    if (string.IsNullOrWhiteSpace(book.Publisher)) book.Publisher = entry.Publisher;
                    if (string.IsNullOrWhiteSpace(book.Language)) book.Language = entry.Language;
                    if (string.IsNullOrWhiteSpace(book.Description)) book.Description = entry.Description;
                    book.DetailedMetadataExtracted |= entry.DetailedMetadataExtracted;
                    if (string.IsNullOrWhiteSpace(book.ContentFingerprint)) book.ContentFingerprint = entry.ContentFingerprint;
                    db.Update(book);
                    merged++;
                }

                claimedIds.Add(book.Id);

                foreach (var page in entry.BookmarkedPages)
                    db.Execute("INSERT OR IGNORE INTO BookBookmarks (Id, BookId, PageNumber) VALUES (?, ?, ?)",
                        BookBookmark.CreateId(book.Id, page), book.Id, page);

                foreach (var mark in entry.EpubBookmarks)
                    db.Execute("INSERT OR IGNORE INTO EpubBookmarks (Id, BookId, SpinePath, TextOffset, ScrollFraction) " +
                        "VALUES (?, ?, ?, ?, ?)", EpubBookmark.CreateId(book.Id, mark.SpinePath, mark.TextOffset),
                        book.Id, mark.SpinePath, mark.TextOffset, mark.ScrollFraction);

                foreach (var note in entry.FragmentComments)
                {
                    if (db.Find<FragmentComment>(note.Id) != null) continue;
                    db.Insert(new FragmentComment
                    {
                        Id = note.Id, BookId = book.Id, Format = note.Format,
                        SpinePath = note.SpinePath, PageNumber = note.PageNumber,
                        TextOffset = note.TextOffset, Quote = note.Quote,
                        AnchorText = note.AnchorText, Prefix = note.Prefix, Suffix = note.Suffix,
                        Comment = note.Comment, PdfLeft = note.PdfLeft, PdfBottom = note.PdfBottom,
                        PdfRight = note.PdfRight, PdfTop = note.PdfTop,
                        CreatedAtUtc = note.CreatedAtUtc, UpdatedAtUtc = note.UpdatedAtUtc
                    });
                }

                foreach (var hl in entry.TextHighlights)
                {
                    var existingHl = db.Find<TextHighlight>(hl.Id);
                    if (existingHl != null)
                    {
                        if (existingHl.BookId == book.Id && hl.UpdatedAtUtc > existingHl.UpdatedAtUtc)
                        {
                            existingHl.ColorKey = HighlightColors.Normalize(hl.ColorKey);
                            existingHl.PdfRectsJson = hl.PdfRectsJson;
                            existingHl.PdfLeft = hl.PdfLeft;
                            existingHl.PdfBottom = hl.PdfBottom;
                            existingHl.PdfRight = hl.PdfRight;
                            existingHl.PdfTop = hl.PdfTop;
                            existingHl.UpdatedAtUtc = hl.UpdatedAtUtc;
                            db.Update(existingHl);
                        }
                        continue;
                    }
                    db.Insert(new TextHighlight
                    {
                        Id = hl.Id, BookId = book.Id, Format = hl.Format,
                        SpinePath = hl.SpinePath, PageNumber = hl.PageNumber,
                        TextOffset = hl.TextOffset, Quote = hl.Quote,
                        AnchorText = hl.AnchorText, Prefix = hl.Prefix, Suffix = hl.Suffix,
                        ColorKey = HighlightColors.Normalize(hl.ColorKey),
                        PdfRectsJson = hl.PdfRectsJson,
                        PdfLeft = hl.PdfLeft, PdfBottom = hl.PdfBottom,
                        PdfRight = hl.PdfRight, PdfTop = hl.PdfTop,
                        CreatedAtUtc = hl.CreatedAtUtc, UpdatedAtUtc = hl.UpdatedAtUtc
                    });
                }

                foreach (var drawing in entry.PdfDrawings)
                {
                    var drawingId = PdfPageDrawing.CreateId(book.Id, drawing.PageNumber);
                    var existingDrawing = db.Find<PdfPageDrawing>(drawingId);
                    if (existingDrawing != null)
                    {
                        if (drawing.UpdatedAtUtc > existingDrawing.UpdatedAtUtc)
                        {
                            existingDrawing.PageWidth = drawing.PageWidth;
                            existingDrawing.PageHeight = drawing.PageHeight;
                            existingDrawing.StrokeCount = drawing.StrokeCount;
                            existingDrawing.StrokesJson = drawing.StrokesJson;
                            existingDrawing.UpdatedAtUtc = drawing.UpdatedAtUtc;
                            db.Update(existingDrawing);
                        }
                        continue;
                    }
                    db.Insert(new PdfPageDrawing
                    {
                        Id = drawingId,
                        BookId = book.Id,
                        PageNumber = drawing.PageNumber,
                        PageWidth = drawing.PageWidth,
                        PageHeight = drawing.PageHeight,
                        StrokeCount = drawing.StrokeCount,
                        StrokesJson = drawing.StrokesJson,
                        UpdatedAtUtc = drawing.UpdatedAtUtc
                    });
                }

                if (entry.Preferences != null && db.Find<BookReaderPreferences>(book.Id) == null)
                    db.Insert(new BookReaderPreferences
                    {
                        BookId = book.Id,
                        LayoutMode = entry.Preferences.LayoutMode,
                        PageFitMode = entry.Preferences.PageFitMode,
                        RightToLeftManga = entry.Preferences.RightToLeftManga,
                        VisualFilter = entry.Preferences.VisualFilter,
                        PreserveImagesInFilter = entry.Preferences.PreserveImagesInFilter,
                        CoverSoloInDoublePage = entry.Preferences.CoverSoloInDoublePage,
                        SmartCropMargins = entry.Preferences.SmartCropMargins,
                        TextNightMode = entry.Preferences.TextNightMode,
                        TextFontPercent = entry.Preferences.TextFontPercent,
                        TextFontFamily = entry.Preferences.TextFontFamily,
                        TextTheme = entry.Preferences.GetEffectiveTextTheme(),
                        TextLineSpacing = entry.Preferences.TextLineSpacing,
                        TextHorizontalMargins = entry.Preferences.TextHorizontalMargins
                    });
            }

            if (backup.ReadingSessions is { Count: > 0 } sessions)
            {
                foreach (var session in sessions)
                {
                    if (session == null || string.IsNullOrWhiteSpace(session.Id) ||
                        string.IsNullOrWhiteSpace(session.BookId) || session.ActiveSeconds <= 0)
                        continue;
                    if (db.Find<ReadingSession>(session.Id) != null) continue;
                    db.Insert(new ReadingSession
                    {
                        Id = session.Id,
                        BookId = session.BookId,
                        StartedAtUtc = session.StartedAtUtc == default ? DateTime.UtcNow : session.StartedAtUtc,
                        ActiveSeconds = session.ActiveSeconds,
                        PagesRead = Math.Max(0, session.PagesRead),
                        ProgressDelta = Math.Clamp(session.ProgressDelta, 0, 1)
                    });
                }
            }
        }).ConfigureAwait(false);
        return new BackupImportResult(added, merged);
    }

    public async Task<IReadOnlyList<BookBookmark>> GetAllBookBookmarksAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<BookBookmark>().ToListAsync().ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<EpubBookmark>> GetAllEpubBookmarksAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<EpubBookmark>().ToListAsync().ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<FragmentComment>> GetAllFragmentCommentsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<FragmentComment>().ToListAsync().ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TextHighlight>> GetAllTextHighlightsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<TextHighlight>().ToListAsync().ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PdfPageDrawing>> GetAllPdfDrawingsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<PdfPageDrawing>().OrderBy(item => item.PageNumber).ToListAsync().ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<BookReaderPreferences>> GetAllReaderPreferencesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<BookReaderPreferences>().ToListAsync().ConfigureAwait(false);
    }

    public async Task<string> GetJournalModeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.ExecuteScalarAsync<string>("PRAGMA journal_mode;").ConfigureAwait(false) ?? string.Empty;
    }

    public async Task DeleteBookAsync(string bookId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        ct.ThrowIfCancellationRequested();

        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.RunInTransactionAsync(db =>
        {
            db.Execute("DELETE FROM BookBookmarks WHERE BookId = ?", bookId);
            db.Execute("DELETE FROM EpubBookmarks WHERE BookId = ?", bookId);
            db.Execute("DELETE FROM FragmentComments WHERE BookId = ?", bookId);
            db.Execute("DELETE FROM TextHighlights WHERE BookId = ?", bookId);
            db.Execute("DELETE FROM PdfPageDrawings WHERE BookId = ?", bookId);
            db.Execute("DELETE FROM ReadingSessions WHERE BookId = ?", bookId);
            db.Delete<BookReaderPreferences>(bookId);
            db.Delete<BookItem>(bookId);
        }).ConfigureAwait(false);
    }

    public async Task<BookItem?> GetBookByIdAsync(string bookId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        return await conn.Table<BookItem>().Where(b => b.Id == bookId).FirstOrDefaultAsync().ConfigureAwait(false);
    }

    public async Task UpdateDetailsAsync(string bookId, string title, string? series, bool titleEdited, bool seriesEdited, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("UPDATE Books SET Title = ?, SeriesName = ?, TitleEditedManually = ?, SeriesEditedManually = ? WHERE Id = ?",
            title, series, titleEdited, seriesEdited, bookId).ConfigureAwait(false);
    }

    public async Task UpdateSeriesAsync(IReadOnlyCollection<string> bookIds, string? series, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bookIds);
        ct.ThrowIfCancellationRequested();
        var ids = bookIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) throw new ArgumentException("Selecciona al menos un documento.", nameof(bookIds));
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.RunInTransactionAsync(db =>
        {
            foreach (var id in ids)
            {
                ct.ThrowIfCancellationRequested();
                if (db.Execute("UPDATE Books SET SeriesName = ?, SeriesEditedManually = 1 WHERE Id = ?", series, id) != 1)
                    throw new InvalidOperationException("Uno de los documentos ya no está en la biblioteca.");
            }
        }).ConfigureAwait(false);
    }

    public async Task UpdateTagsAsync(string bookId, string? tags, bool editedManually, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("UPDATE Books SET Tags = ?, TagsEditedManually = ? WHERE Id = ?",
            tags, editedManually, bookId).ConfigureAwait(false);
    }

    public async Task SetFavoriteAsync(string bookId, bool isFavorite, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("UPDATE Books SET IsFavorite = ? WHERE Id = ?", isFavorite, bookId).ConfigureAwait(false);
    }

    public async Task UpdateShelfAsync(string bookId, string? shelf, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("UPDATE Books SET Shelf = ? WHERE Id = ?", shelf, bookId).ConfigureAwait(false);
    }

    public async Task SaveReadingSessionAsync(ReadingSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ct.ThrowIfCancellationRequested();
        if (session.ActiveSeconds <= 0 || string.IsNullOrWhiteSpace(session.BookId)) return;
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.InsertOrReplaceAsync(session).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ReadingSession>> GetReadingSessionsAsync(string? bookId = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var query = conn.Table<ReadingSession>();
        if (!string.IsNullOrWhiteSpace(bookId))
        {
            query = query.Where(s => s.BookId == bookId);
        }
        return await query.OrderByDescending(s => s.StartedAtUtc).ToListAsync().ConfigureAwait(false);
    }

    public async Task UpdateDocumentMetadataAsync(string bookId, DocumentMetadataEdit metadata, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        var affected = await conn.ExecuteAsync(
            "UPDATE Books SET Title = ?, SeriesName = ?, Author = ?, PublicationDate = ?, " +
            "Publisher = ?, Language = ?, Description = ?, Tags = ?, " +
            "TitleEditedManually = CASE WHEN Title IS NOT ? THEN 1 ELSE TitleEditedManually END, " +
            "SeriesEditedManually = CASE WHEN SeriesName IS NOT ? THEN 1 ELSE SeriesEditedManually END, " +
            "TagsEditedManually = CASE WHEN Tags IS NOT ? THEN 1 ELSE TagsEditedManually END WHERE Id = ?",
            metadata.Title, metadata.SeriesName, metadata.Author, metadata.PublicationDate,
            metadata.Publisher, metadata.Language, metadata.Description, metadata.Tags,
            metadata.Title, metadata.SeriesName, metadata.Tags, bookId).ConfigureAwait(false);
        if (affected != 1)
            throw new InvalidOperationException("El documento ya no está en la biblioteca.");
    }

    public async Task SetReadingStatusAsync(string bookId, ReadingStatus status, int page, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("UPDATE Books SET Status = ?, CurrentPage = ? WHERE Id = ?", status, page, bookId).ConfigureAwait(false);
    }

    public async Task RelocateBookAsync(string bookId, string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("UPDATE Books SET FilePath = ?, OriginalFilePath = NULL, CoverThumbnailPath = NULL, CoverError = NULL WHERE Id = ?",
            filePath, bookId).ConfigureAwait(false);
    }

    public async Task UpdateCoverResultAsync(string bookId, string? coverPath, int pageCount, string? error, string? expectedPath = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("UPDATE Books SET CoverThumbnailPath = ?, CoverError = ?, TotalPages = CASE WHEN ? > 0 THEN ? ELSE TotalPages END WHERE Id = ? AND (? IS NULL OR FilePath = ?)",
            coverPath, error, pageCount, pageCount, bookId, expectedPath, expectedPath).ConfigureAwait(false);
    }

    public async Task UpdateFingerprintAsync(string bookId, string fingerprint, string expectedPath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conn = await GetConnectionAsync(ct).ConfigureAwait(false);
        await conn.ExecuteAsync("UPDATE Books SET ContentFingerprint = ? WHERE Id = ? AND FilePath = ?", fingerprint, bookId, expectedPath).ConfigureAwait(false);
    }

    private async Task<SQLiteAsyncConnection> GetConnectionAsync(CancellationToken ct)
    {
        if (_connection != null)
        {
            return _connection;
        }

        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_connection != null)
            {
                return _connection;
            }

            var directory = Path.GetDirectoryName(_databasePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var connection = new SQLiteAsyncConnection(_databasePath, DbFlags);
            try
            {
                await connection.EnableWriteAheadLoggingAsync().ConfigureAwait(false);
                await connection.ExecuteScalarAsync<int>("PRAGMA busy_timeout=5000;").ConfigureAwait(false);
                await connection.ExecuteAsync("PRAGMA synchronous=NORMAL;").ConfigureAwait(false);
                await connection.CreateTableAsync<BookItem>().ConfigureAwait(false);
                var bookColumns = await connection.GetTableInfoAsync("Books").ConfigureAwait(false);
                if (!bookColumns.Any(c => c.Name == nameof(BookItem.PdfTextOffset)))
                    await connection.ExecuteAsync("ALTER TABLE Books ADD COLUMN PdfTextOffset INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
                if (!bookColumns.Any(c => c.Name == nameof(BookItem.PdfScrollFraction)))
                    await connection.ExecuteAsync("ALTER TABLE Books ADD COLUMN PdfScrollFraction REAL NOT NULL DEFAULT 0").ConfigureAwait(false);
                if (!bookColumns.Any(c => c.Name == nameof(BookItem.IsFavorite)))
                    await connection.ExecuteAsync("ALTER TABLE Books ADD COLUMN IsFavorite INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
                if (!bookColumns.Any(c => c.Name == nameof(BookItem.Shelf)))
                    await connection.ExecuteAsync("ALTER TABLE Books ADD COLUMN Shelf TEXT").ConfigureAwait(false);
                await connection.CreateTableAsync<BookBookmark>().ConfigureAwait(false);
                await connection.CreateTableAsync<EpubBookmark>().ConfigureAwait(false);
                await connection.CreateTableAsync<FragmentComment>().ConfigureAwait(false);
                await connection.CreateTableAsync<TextHighlight>().ConfigureAwait(false);
                await connection.CreateTableAsync<PdfPageDrawing>().ConfigureAwait(false);
                await connection.CreateTableAsync<ReadingSession>().ConfigureAwait(false);
                await connection.CreateTableAsync<BookReaderPreferences>().ConfigureAwait(false);
                // SQLite-net does not add fields to an existing table when its model grows.
                var preferenceColumns = await connection.GetTableInfoAsync("BookReaderPreferences").ConfigureAwait(false);
                if (!preferenceColumns.Any(c => c.Name == nameof(BookReaderPreferences.TextNightMode)))
                    await connection.ExecuteAsync("ALTER TABLE BookReaderPreferences ADD COLUMN TextNightMode INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
                if (!preferenceColumns.Any(c => c.Name == nameof(BookReaderPreferences.TextFontPercent)))
                    await connection.ExecuteAsync("ALTER TABLE BookReaderPreferences ADD COLUMN TextFontPercent INTEGER NOT NULL DEFAULT 100").ConfigureAwait(false);
                if (!preferenceColumns.Any(c => c.Name == nameof(BookReaderPreferences.TextFontFamily)))
                    await connection.ExecuteAsync("ALTER TABLE BookReaderPreferences ADD COLUMN TextFontFamily INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
                if (!preferenceColumns.Any(c => c.Name == nameof(BookReaderPreferences.TextTheme)))
                    await connection.ExecuteAsync("ALTER TABLE BookReaderPreferences ADD COLUMN TextTheme INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
                if (!preferenceColumns.Any(c => c.Name == nameof(BookReaderPreferences.TextLineSpacing)))
                    await connection.ExecuteAsync("ALTER TABLE BookReaderPreferences ADD COLUMN TextLineSpacing INTEGER NOT NULL DEFAULT 1").ConfigureAwait(false);
                if (!preferenceColumns.Any(c => c.Name == nameof(BookReaderPreferences.TextHorizontalMargins)))
                    await connection.ExecuteAsync("ALTER TABLE BookReaderPreferences ADD COLUMN TextHorizontalMargins INTEGER NOT NULL DEFAULT 1").ConfigureAwait(false);
                if (!preferenceColumns.Any(c => c.Name == nameof(BookReaderPreferences.CoverSoloInDoublePage)))
                    await connection.ExecuteAsync("ALTER TABLE BookReaderPreferences ADD COLUMN CoverSoloInDoublePage INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
                if (!preferenceColumns.Any(c => c.Name == nameof(BookReaderPreferences.SmartCropMargins)))
                    await connection.ExecuteAsync("ALTER TABLE BookReaderPreferences ADD COLUMN SmartCropMargins INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
                if (!preferenceColumns.Any(c => c.Name == nameof(BookReaderPreferences.PreserveImagesInFilter)))
                    await connection.ExecuteAsync("ALTER TABLE BookReaderPreferences ADD COLUMN PreserveImagesInFilter INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
                _connection = connection;
                return _connection;
            }
            catch
            {
                await connection.CloseAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _initLock.Release();
        }
    }
}

