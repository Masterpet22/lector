using System.Collections.Concurrent;
using NebulaReader.Models;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace NebulaReader.Services;

/// <summary>
/// Implementación Singleton de biblioteca respaldada por SQLite y generación de portadas en segundo plano.
/// </summary>
public class LibraryService : ILibraryService
{
    private readonly ILibraryDatabase _database;
    private readonly IBookSourceFactory _bookSourceFactory;
    private readonly IFilePickerService _filePickerService;
    private readonly ICoverThumbnailService _coverThumbnailService;
    private readonly SemaphoreSlim _coverThrottle = new(2, 2);
    private readonly ConcurrentDictionary<string, byte> _queuedBookIds = new(StringComparer.Ordinal);
    private readonly WeakEventManager _bookUpdatedWeakEvent = new();
    private readonly WeakEventManager _coverCountWeakEvent = new();
    private long _catalogRevision;

    public int PendingCoverCount => _queuedBookIds.Count;
    public long CatalogRevision => Volatile.Read(ref _catalogRevision);

    public void NotifyCatalogChanged() => Interlocked.Increment(ref _catalogRevision);

    public Task<BookItem?> GetBookByIdAsync(string bookId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookId);
        return _database.GetBookByIdAsync(bookId, ct);
    }

    public event EventHandler<int>? PendingCoverCountChanged
    {
        add => _coverCountWeakEvent.AddEventHandler(value);
        remove => _coverCountWeakEvent.RemoveEventHandler(value);
    }

    public event EventHandler<BookItem>? BookUpdated
    {
        add => _bookUpdatedWeakEvent.AddEventHandler(value);
        remove => _bookUpdatedWeakEvent.RemoveEventHandler(value);
    }

    public LibraryService(
        ILibraryDatabase database,
        IBookSourceFactory bookSourceFactory,
        IFilePickerService filePickerService,
        ICoverThumbnailService coverThumbnailService)
    {
        _database = database;
        _bookSourceFactory = bookSourceFactory;
        _filePickerService = filePickerService;
        _coverThumbnailService = coverThumbnailService;
    }

    public async Task<IReadOnlyList<BookItem>> GetBooksAsync(CancellationToken ct = default)
    {
        var books = await _database.GetBooksAsync(ct).ConfigureAwait(false);
        foreach (var book in books)
        {
            if (NeedsBackgroundEnrichment(book) && (book.CoverError == null || !book.DetailedMetadataExtracted))
            {
                QueueBackgroundCoverGeneration(book);
            }
        }
        return books;
    }

    public async Task<BookItem> ImportFileAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ct.ThrowIfCancellationRequested();

        var existing = await _database.GetBookByPathAsync(filePath, ct).ConfigureAwait(false);
        if (existing != null)
        {
            if (NeedsBackgroundEnrichment(existing))
            {
                QueueBackgroundCoverGeneration(existing);
            }
            return existing;
        }

        BookFormat format;
        try
        {
            format = await _bookSourceFactory.DetectFormatAsync(filePath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or NotSupportedException)
        {
            format = _bookSourceFactory.DetectFormat([], filePath);
        }

        var item = new BookItem
        {
            Title = ResolveDisplayTitle(filePath),
            FilePath = filePath,
            Format = format
        };

        await _database.SaveBookAsync(item, ct).ConfigureAwait(false);
        NotifyCatalogChanged();
        QueueBackgroundCoverGeneration(item);
        return item;
    }

    public async Task<FolderImportResult> ImportFolderAsync(
        string folderPath, IProgress<FolderImportProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        try
        {
            var files = await _filePickerService.EnumerateBookFilesAsync(folderPath, ct).ConfigureAwait(false);
            return await RetryImportFailuresAsync(files, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new FolderImportResult(0, 0, 0, 0, 0, true, []);
        }
    }

    public async Task<FolderImportResult> RetryImportFailuresAsync(
        IReadOnlyList<string> files, IProgress<FolderImportProgress>? progress = null, CancellationToken ct = default)
    {
        return await FolderImportRunner.RunAsync(files, async (file, token) =>
        {
            if (await _database.GetBookByPathAsync(file, token).ConfigureAwait(false) != null) return false;
            // Valida, genera portada y huella en una sola apertura del archivo sin reabrirlo múltiples veces.
            using var source = await _bookSourceFactory.CreateAsync(file, token).ConfigureAwait(false);
            if (source.PageCount <= 0) throw new InvalidDataException("El documento no contiene páginas legibles.");

            var format = ResolveFormatFromSource(source, file);
            var item = new BookItem
            {
                Title = ResolveDisplayTitle(file),
                FilePath = file,
                Format = format,
                TotalPages = source.PageCount
            };

            try
            {
                var (thumbPath, pageCount) = await _coverThumbnailService
                    .GenerateCoverFromSourceAsync(item.Id, source, token)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(thumbPath))
                    item.CoverThumbnailPath = thumbPath;
                if (pageCount > 0)
                    item.TotalPages = pageCount;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Trace.TraceWarning("Portada diferida durante importación de {0}: {1}", file, ex.Message);
            }

            try
            {
                item.ContentFingerprint = await FingerprintAsync(source, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Trace.TraceWarning("Huella diferida durante importación de {0}: {1}", file, ex.Message);
            }

            await _database.SaveBookAsync(item, token).ConfigureAwait(false);
            NotifyCatalogChanged();
            QueueBackgroundCoverGeneration(item);
            return true;
        }, () => PendingCoverCount, progress, ct).ConfigureAwait(false);
    }

    public Task UpdateProgressAsync(ReadingProgress progress, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return _database.UpdateProgressAsync(progress, ct);
    }

    public void UpdateProgressSynchronously(ReadingProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        _database.UpdateProgressSynchronously(progress);
    }

    public async Task ClearCoverCacheAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await Task.Run(_coverThumbnailService.ClearCache, ct).ConfigureAwait(false);
        await _database.ClearCoverCacheReferencesAsync(ct).ConfigureAwait(false);
        NotifyCatalogChanged();
    }

    public Task<IReadOnlyList<int>> GetBookmarkedPagesAsync(string bookId, CancellationToken ct = default) =>
        _database.GetBookmarkedPagesAsync(bookId, ct);

    public Task SetBookmarkAsync(string bookId, int pageNumber, bool bookmarked, CancellationToken ct = default) =>
        _database.SetBookmarkAsync(bookId, pageNumber, bookmarked, ct);

    public Task<BookReaderPreferences?> GetReaderPreferencesAsync(string bookId, CancellationToken ct = default) =>
        _database.GetReaderPreferencesAsync(bookId, ct);

    public Task SaveReaderPreferencesAsync(BookReaderPreferences preferences, CancellationToken ct = default) =>
        _database.SaveReaderPreferencesAsync(preferences, ct);

    public Task DeleteReaderPreferencesAsync(string bookId, CancellationToken ct = default) =>
        _database.DeleteReaderPreferencesAsync(bookId, ct);

    public async Task RemoveBookAsync(string bookId, CancellationToken ct = default)
    {
        await _database.DeleteBookAsync(bookId, ct).ConfigureAwait(false);
        NotifyCatalogChanged();
    }

    public async Task<BookItem> SetReadingStatusAsync(string bookId, ReadingStatus status, CancellationToken ct = default)
    {
        var book = await RequireBookAsync(bookId, ct).ConfigureAwait(false);
        var page = status switch
        {
            ReadingStatus.Unread => 1,
            ReadingStatus.Completed when book.TotalPages > 0 => book.TotalPages,
            ReadingStatus.Completed => throw new InvalidOperationException("No se puede marcar como leído sin conocer el total de páginas."),
            _ => book.CurrentPage
        };
        await _database.SetReadingStatusAsync(bookId, status, page, ct).ConfigureAwait(false);
        return (await RequireBookAsync(bookId, ct).ConfigureAwait(false));
    }

    public async Task<BookItem> EditDetailsAsync(string bookId, string title, string? series, CancellationToken ct = default)
    {
        title = title.Trim();
        if (title.Length == 0) throw new ArgumentException("El título no puede estar vacío.", nameof(title));
        var book = await RequireBookAsync(bookId, ct).ConfigureAwait(false);
        await _database.UpdateDetailsAsync(bookId, title, string.IsNullOrWhiteSpace(series) ? null : series.Trim(),
            true, true, ct).ConfigureAwait(false);
        return await RequireBookAsync(bookId, ct).ConfigureAwait(false);
    }

    public Task UpdateSeriesAsync(IReadOnlyCollection<string> bookIds, string? series, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bookIds);
        var normalized = string.IsNullOrWhiteSpace(series) ? null : series.Trim();
        if (normalized?.Length > 255)
            throw new ArgumentException("La serie no puede superar los 255 caracteres.", nameof(series));
        return _database.UpdateSeriesAsync(bookIds, normalized, ct);
    }

    public async Task<BookItem> EditTagsAsync(string bookId, string? tags, CancellationToken ct = default)
    {
        var normalized = string.IsNullOrWhiteSpace(tags) ? null : string.Join(", ",
            tags.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(tag => tag.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(32));
        if (normalized?.Length > 1000)
            throw new ArgumentException("Las etiquetas no pueden superar los 1000 caracteres.", nameof(tags));
        await RequireBookAsync(bookId, ct).ConfigureAwait(false);
        await _database.UpdateTagsAsync(bookId, normalized, editedManually: true, ct).ConfigureAwait(false);
        return await RequireBookAsync(bookId, ct).ConfigureAwait(false);
    }

    public async Task<BookItem> SetFavoriteAsync(string bookId, bool isFavorite, CancellationToken ct = default)
    {
        await RequireBookAsync(bookId, ct).ConfigureAwait(false);
        await _database.SetFavoriteAsync(bookId, isFavorite, ct).ConfigureAwait(false);
        NotifyCatalogChanged();
        return await RequireBookAsync(bookId, ct).ConfigureAwait(false);
    }

    public async Task<BookItem> UpdateShelfAsync(string bookId, string? shelf, CancellationToken ct = default)
    {
        var normalized = LibraryBrowseService.NormalizeShelves(string.IsNullOrWhiteSpace(shelf) ? null : [shelf]);
        if (normalized?.Length > 500)
            throw new ArgumentException("Las estanterías no pueden superar los 500 caracteres.", nameof(shelf));
        await RequireBookAsync(bookId, ct).ConfigureAwait(false);
        await _database.UpdateShelfAsync(bookId, normalized, ct).ConfigureAwait(false);
        NotifyCatalogChanged();
        return await RequireBookAsync(bookId, ct).ConfigureAwait(false);
    }

    public Task RecordReadingSessionAsync(ReadingSession session, CancellationToken ct = default) =>
        _database.SaveReadingSessionAsync(session, ct);

    public Task<IReadOnlyList<ReadingSession>> GetReadingSessionsAsync(string? bookId = null, CancellationToken ct = default) =>
        _database.GetReadingSessionsAsync(bookId, ct);

    public async Task<BookItem> EditDocumentMetadataAsync(string bookId, DocumentMetadataEdit metadata, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var title = metadata.Title.Trim();
        if (title.Length is 0 or > 255)
            throw new ArgumentException("El título debe tener entre 1 y 255 caracteres.", nameof(metadata));

        static string? Optional(string? value, int maxLength, string field)
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (normalized?.Length > maxLength)
                throw new ArgumentException($"{field} no puede superar los {maxLength} caracteres.");
            return normalized;
        }

        var series = Optional(metadata.SeriesName, 255, "La serie");
        var author = Optional(metadata.Author, 255, "El autor");
        var publisher = Optional(metadata.Publisher, 255, "La editorial");
        var language = Optional(metadata.Language, 100, "El idioma");
        var description = Optional(metadata.Description, 4000, "La descripción");
        var tags = string.IsNullOrWhiteSpace(metadata.Tags) ? null : string.Join(", ",
            metadata.Tags.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(tag => tag.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase));
        if (tags?.Split(',').Length > 32 || tags?.Length > 1000)
            throw new ArgumentException("Las etiquetas superan el límite de 32 o de 1000 caracteres.", nameof(metadata));

        await RequireBookAsync(bookId, ct).ConfigureAwait(false);
        var normalizedMetadata = new DocumentMetadataEdit(title, series, author, metadata.PublicationDate?.Date,
            publisher, language, description, tags);
        await _database.UpdateDocumentMetadataAsync(bookId, normalizedMetadata, ct).ConfigureAwait(false);
        return await RequireBookAsync(bookId, ct).ConfigureAwait(false);
    }

    public async Task<BookItem> ApplyOnlineMetadataAsync(string bookId, string title, string? series,
        string? tags, OnlineTagSuggestion suggestion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        var current = await RequireBookAsync(bookId, ct).ConfigureAwait(false);
        static string? KeepExisting(string? existing, string? suggested) =>
            string.IsNullOrWhiteSpace(existing) ? suggested : existing;
        return await EditDocumentMetadataAsync(bookId, new DocumentMetadataEdit(title, series,
            KeepExisting(current.Author, suggestion.Author),
            current.PublicationDate ?? suggestion.PublicationDate,
            KeepExisting(current.Publisher, suggestion.Publisher),
            KeepExisting(current.Language, suggestion.Language),
            KeepExisting(current.Description, suggestion.Description), tags), ct).ConfigureAwait(false);
    }

    public async Task<BookItem> RelocateBookAsync(string bookId, string newPath, CancellationToken ct = default)
    {
        var book = await RequireBookAsync(bookId, ct).ConfigureAwait(false);
        if (await _database.GetBookByPathAsync(newPath, ct).ConfigureAwait(false) is { } duplicate && duplicate.Id != bookId)
            throw new InvalidOperationException("El archivo elegido ya figura en la biblioteca.");
        using var source = await _bookSourceFactory.CreateAsync(newPath, ct).ConfigureAwait(false);
        var format = await _bookSourceFactory.DetectFormatAsync(newPath, ct).ConfigureAwait(false);
        if (format != book.Format || source.PageCount <= 0 ||
            (book.TotalPages > 0 && book.TotalPages != source.PageCount))
            throw new InvalidOperationException("El documento elegido no coincide en formato y número de páginas con el original.");
        if (!string.IsNullOrWhiteSpace(book.ContentFingerprint))
        {
            var newFp = await FingerprintAsync(source, ct).ConfigureAwait(false);
            var matches = string.Equals(book.ContentFingerprint, newFp, StringComparison.Ordinal);
            if (!matches && source is EpubBookSource legacyEpub)
            {
                var legacyFp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(legacyEpub.BuildChapterHtml(0))));
                matches = string.Equals(book.ContentFingerprint, legacyFp, StringComparison.Ordinal);
            }
            if (!matches)
                throw new InvalidOperationException("La primera página del archivo elegido no coincide con el documento original.");
        }
        await _database.RelocateBookAsync(bookId, newPath, ct).ConfigureAwait(false);
        var updated = await RequireBookAsync(bookId, ct).ConfigureAwait(false);
        if (!_queuedBookIds.ContainsKey(bookId))
        {
            _coverThumbnailService.Invalidate(bookId);
            QueueBackgroundCoverGeneration(updated);
        }
        return updated;
    }

    public async Task RetryCoverAsync(string bookId, CancellationToken ct = default)
    {
        var book = await RequireBookAsync(bookId, ct).ConfigureAwait(false);
        await _database.UpdateCoverResultAsync(bookId, book.CoverThumbnailPath, book.TotalPages, null, ct: ct).ConfigureAwait(false);
        book.CoverError = null;
        QueueBackgroundCoverGeneration(book);
    }

    public Task<BookAccessState> CheckAccessAsync(BookItem book, CancellationToken ct = default)
    {
        if (book.FilePath.StartsWith("backup://", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(BookAccessState.Missing);
        return Task.Run(() => ProbeFileAccess(book.FilePath, ct), ct);
    }

    /// <summary>
    /// Sonda ligera de existencia y permisos sin parsear el archivo completo (evita abrir ZIP/RAR/PDF/EPUB dos veces).
    /// </summary>
    private static BookAccessState ProbeFileAccess(string filePathOrUri, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(filePathOrUri))
            return BookAccessState.Missing;

        try
        {
            if (filePathOrUri.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
#if ANDROID
                var uri = Android.Net.Uri.Parse(filePathOrUri);
                if (uri == null) return BookAccessState.Missing;
                var resolver = Android.App.Application.Context.ContentResolver;
                if (resolver == null) return BookAccessState.Missing;
                using var pfd = resolver.OpenFileDescriptor(uri, "r");
                if (pfd == null) return BookAccessState.Missing;
                return pfd.StatSize == 0 ? BookAccessState.Damaged : BookAccessState.Available;
#else
                return BookAccessState.Missing;
#endif
            }

            var localPath = filePathOrUri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                ? new Uri(filePathOrUri).LocalPath
                : filePathOrUri;

            if (!File.Exists(localPath))
                return BookAccessState.Missing;

            using var stream = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return stream.Length > 0 ? BookAccessState.Available : BookAccessState.Damaged;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return BookAccessState.Missing;
        }
        catch (UnauthorizedAccessException)
        {
            return BookAccessState.PermissionDenied;
        }
#if ANDROID
        catch (Java.Lang.SecurityException)
        {
            return BookAccessState.PermissionDenied;
        }
        catch (Java.IO.FileNotFoundException)
        {
            return BookAccessState.Missing;
        }
#endif
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return BookAccessState.Damaged;
        }
    }

    private BookFormat ResolveFormatFromSource(IBookSource source, string filePathOrUri) => source switch
    {
        CbzBookSource => BookFormat.Cbz,
        CbrBookSource => BookFormat.Cbr,
        EpubBookSource => BookFormat.Epub,
        PdfBookSource => BookFormat.Pdf,
        _ => _bookSourceFactory.DetectFormat([], filePathOrUri)
    };

    private async Task<BookItem> RequireBookAsync(string bookId, CancellationToken ct) =>
        await _database.GetBookByIdAsync(bookId, ct).ConfigureAwait(false)
        ?? throw new InvalidOperationException("El documento ya no está en la biblioteca.");

    private static string LimitMetadata(string value, int maxLength)
    {
        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength].TrimEnd() : trimmed;
    }

    private static async Task<string> FingerprintAsync(IBookSource source, CancellationToken ct)
    {
        if (source is EpubBookSource epub)
        {
            ct.ThrowIfCancellationRequested();
            // Evita construir HTML con imágenes base64 solo para calcular la huella digital del primer capítulo.
            var text = epub.ReadChapterText(0);
            var payload = !string.IsNullOrEmpty(text) ? text : epub.BuildChapterHtml(0);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        }
        await using var page = await source.GetPageStreamAsync(0, ct).ConfigureAwait(false);
        var hash = await SHA256.HashDataAsync(page, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private bool NeedsBackgroundEnrichment(BookItem book)
    {
        if (book.FilePath.StartsWith("backup://", StringComparison.OrdinalIgnoreCase)) return false;
        var missingCover = _coverThumbnailService.NeedsRefresh(book.Id, book.CoverThumbnailPath)
            || book.TotalPages <= 0;
        return missingCover || !book.MetadataExtracted || !book.DetailedMetadataExtracted
            || string.IsNullOrWhiteSpace(book.ContentFingerprint);
    }

    private void QueueBackgroundCoverGeneration(BookItem book)
    {
        if (AppLifetime.IsShuttingDown || !_queuedBookIds.TryAdd(book.Id, 0))
        {
            return;
        }

        _coverCountWeakEvent.HandleEvent(this, PendingCoverCount, nameof(PendingCoverCountChanged));

        _ = Task.Run(async () =>
        {
            await _coverThrottle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (AppLifetime.IsShuttingDown) return;
                var changed = false;

                var needsCover = _coverThumbnailService.NeedsRefresh(book.Id, book.CoverThumbnailPath)
                    || book.TotalPages <= 0;
                var needsFingerprint = string.IsNullOrWhiteSpace(book.ContentFingerprint);

                // Reutiliza una sola apertura de IBookSource para portada y huella digital.
                if (needsCover || needsFingerprint)
                {
                    using var source = await _bookSourceFactory.CreateAsync(book.FilePath).ConfigureAwait(false);

                    if (needsCover)
                    {
                        var (thumbnailPath, pageCount) = await _coverThumbnailService
                            .GenerateCoverFromSourceAsync(book.Id, source)
                            .ConfigureAwait(false);

                        if (!string.IsNullOrWhiteSpace(thumbnailPath) &&
                            !string.Equals(book.CoverThumbnailPath, thumbnailPath, StringComparison.Ordinal))
                        {
                            book.CoverThumbnailPath = thumbnailPath;
                            changed = true;
                        }

                        if (pageCount > 0 && book.TotalPages != pageCount)
                        {
                            book.TotalPages = pageCount;
                            changed = true;
                        }
                    }

                    if (AppLifetime.IsShuttingDown) return;

                    if (needsFingerprint && (book.TotalPages > 0 || source.PageCount > 0))
                    {
                        var fingerprint = await FingerprintAsync(source, CancellationToken.None).ConfigureAwait(false);
                        if (AppLifetime.IsShuttingDown) return;
                        await _database.UpdateFingerprintAsync(book.Id, fingerprint, book.FilePath).ConfigureAwait(false);
                        book.ContentFingerprint = fingerprint;
                    }
                }

                if (AppLifetime.IsShuttingDown) return;

                if (!book.MetadataExtracted || !book.DetailedMetadataExtracted)
                {
                    var metadata = await _bookSourceFactory
                        .ExtractMetadataAsync(book.FilePath)
                        .ConfigureAwait(false);

                    if (!book.TitleEditedManually && !string.IsNullOrWhiteSpace(metadata.EmbeddedTitle)
                        && !string.Equals(book.Title, metadata.EmbeddedTitle, StringComparison.Ordinal))
                    {
                        book.Title = metadata.EmbeddedTitle;
                        changed = true;
                    }

                    if (!book.SeriesEditedManually && !string.IsNullOrWhiteSpace(metadata.SeriesName) &&
                        !string.Equals(book.SeriesName, metadata.SeriesName, StringComparison.Ordinal))
                    {
                        book.SeriesName = metadata.SeriesName;
                        changed = true;
                    }

                    var formattedTags = metadata.FormattedTags;
                    if (!book.TagsEditedManually && !string.IsNullOrWhiteSpace(formattedTags) &&
                        !string.Equals(book.Tags, formattedTags, StringComparison.Ordinal))
                    {
                        book.Tags = formattedTags;
                        changed = true;
                    }

                    if (string.IsNullOrWhiteSpace(book.Author) && !string.IsNullOrWhiteSpace(metadata.Author))
                        book.Author = LimitMetadata(metadata.Author, 255);
                    if (book.PublicationDate == null)
                        book.PublicationDate = metadata.PublicationDate;
                    if (string.IsNullOrWhiteSpace(book.Publisher) && !string.IsNullOrWhiteSpace(metadata.Publisher))
                        book.Publisher = LimitMetadata(metadata.Publisher, 255);
                    if (string.IsNullOrWhiteSpace(book.Language) && !string.IsNullOrWhiteSpace(metadata.Language))
                        book.Language = LimitMetadata(metadata.Language, 100);
                    if (string.IsNullOrWhiteSpace(book.Description) && !string.IsNullOrWhiteSpace(metadata.Description))
                        book.Description = LimitMetadata(metadata.Description, 4000);

                    book.MetadataExtracted = true;
                    book.DetailedMetadataExtracted = true;
                    changed = true;
                }

                if (AppLifetime.IsShuttingDown) return;

                if (changed)
                {
                    await _database.UpdateBookMetadataAsync(book).ConfigureAwait(false);
                    await _database.UpdateCoverResultAsync(book.Id, book.CoverThumbnailPath, book.TotalPages, null, book.FilePath).ConfigureAwait(false);
                    var current = await _database.GetBookByPathAsync(book.FilePath).ConfigureAwait(false);
                    if (current != null && !AppLifetime.IsShuttingDown)
                    {
                        _bookUpdatedWeakEvent.HandleEvent(this, current, nameof(BookUpdated));
                    }
                }
                if (string.IsNullOrWhiteSpace(book.CoverThumbnailPath))
                    throw new InvalidDataException("No se encontró una página válida para crear la portada.");
            }
            catch (Exception ex)
            {
                if (AppLifetime.IsShuttingDown) return;
                Trace.TraceError("Error al generar portada del libro {0} ({1}): {2}", book.Id, book.FilePath, ex);
                try
                {
                    await _database.UpdateCoverResultAsync(book.Id, book.CoverThumbnailPath, book.TotalPages, ex.Message, book.FilePath).ConfigureAwait(false);
                    var current = await _database.GetBookByIdAsync(book.Id).ConfigureAwait(false);
                    if (current != null && !AppLifetime.IsShuttingDown)
                        _bookUpdatedWeakEvent.HandleEvent(this, current, nameof(BookUpdated));
                }
                catch (Exception persistError) { Trace.TraceError("Error al registrar fallo de portada {0}: {1}", book.Id, persistError); }
            }
            finally
            {
                _queuedBookIds.TryRemove(book.Id, out _);
                if (!AppLifetime.IsShuttingDown)
                    _coverCountWeakEvent.HandleEvent(this, PendingCoverCount, nameof(PendingCoverCountChanged));
                _coverThrottle.Release();
                if (!AppLifetime.IsShuttingDown)
                {
                    try
                    {
                        var current = await _database.GetBookByIdAsync(book.Id).ConfigureAwait(false);
                        if (current != null && !string.Equals(current.FilePath, book.FilePath, StringComparison.Ordinal))
                        {
                            _coverThumbnailService.Invalidate(book.Id);
                            QueueBackgroundCoverGeneration(current);
                        }
                    }
                    catch (Exception ex) { Trace.TraceError("Error al refrescar portada reubicada {0}: {1}", book.Id, ex); }
                }
            }
        });
    }

    private static string ResolveDisplayTitle(string filePathOrUri)
    {
        var unescaped = Uri.UnescapeDataString(filePathOrUri);
        var normalized = unescaped.Replace('\\', '/');
        var lastSegment = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? unescaped;
        var title = Path.GetFileNameWithoutExtension(lastSegment);
        return string.IsNullOrWhiteSpace(title) ? lastSegment : title;
    }
}
