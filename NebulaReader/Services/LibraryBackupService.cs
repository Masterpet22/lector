using System.Text.Json;
using System.Text.Json.Serialization;
using NebulaReader.Models;

namespace NebulaReader.Services;

/// <summary>Respaldo de datos de lectura; no incluye los documentos originales.</summary>
public sealed class LibraryBackupService : ILibraryBackupService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ILibraryDatabase _database;
    private readonly IReaderSettingsService? _settings;
    private readonly IOnlineTagSettings? _onlineTagSettings;

    public LibraryBackupService(ILibraryDatabase database, IReaderSettingsService? settings = null,
        IOnlineTagSettings? onlineTagSettings = null)
    {
        _database = database;
        _settings = settings;
        _onlineTagSettings = onlineTagSettings;
    }

    public async Task<int> ExportAsync(Stream output, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        var books = await _database.GetBooksAsync(ct).ConfigureAwait(false);
        var bookmarksByBook = (await _database.GetAllBookBookmarksAsync(ct).ConfigureAwait(false))
            .GroupBy(b => b.BookId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(b => b.PageNumber).Order().ToList(), StringComparer.Ordinal);
        var epubBookmarksByBook = (await _database.GetAllEpubBookmarksAsync(ct).ConfigureAwait(false))
            .GroupBy(b => b.BookId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var commentsByBook = (await _database.GetAllFragmentCommentsAsync(ct).ConfigureAwait(false))
            .GroupBy(c => c.BookId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var highlightsByBook = (await _database.GetAllTextHighlightsAsync(ct).ConfigureAwait(false))
            .GroupBy(h => h.BookId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var drawingsByBook = (await _database.GetAllPdfDrawingsAsync(ct).ConfigureAwait(false))
            .GroupBy(d => d.BookId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(d => d.PageNumber).ToList(), StringComparer.Ordinal);
        var prefsByBook = (await _database.GetAllReaderPreferencesAsync(ct).ConfigureAwait(false))
            .ToDictionary(p => p.BookId, StringComparer.Ordinal);

        var backup = new LibraryBackup
        {
            GlobalPreferences = _settings == null && _onlineTagSettings == null ? null : new BackupGlobalPreferences
            {
                LayoutMode = _settings?.LayoutMode ?? ReaderLayoutMode.ContinuousVertical,
                PageFitMode = _settings?.PageFitMode ?? PageFitMode.FitPage,
                RightToLeftManga = _settings?.RightToLeftMangaMode ?? false,
                VisualFilter = _settings?.VisualFilter ?? ReaderVisualFilter.None,
                PreserveImagesInFilter = _settings?.PreserveImagesInFilter,
                VolumeButtonNavigationEnabled = _settings?.VolumeButtonNavigationEnabled,
                DefaultTextFontFamily = _settings?.DefaultTextFontFamily,
                DefaultTextFontPercent = _settings?.DefaultTextFontPercent,
                DefaultTextTheme = _settings?.DefaultTextTheme,
                DefaultTextLineSpacing = _settings?.DefaultTextLineSpacing,
                DefaultTextHorizontalMargins = _settings?.DefaultTextHorizontalMargins,
                OnlineTagLanguage = _onlineTagSettings?.Language
            }
        };
        foreach (var book in books)
        {
            ct.ThrowIfCancellationRequested();
            backup.Books.Add(new BackupBook
            {
                Id = book.Id,
                Title = book.Title,
                FileName = BackupBook.GetFileName(book.FilePath) ?? BackupBook.GetFileName(book.OriginalFilePath),
                Format = book.Format,
                CurrentPage = book.CurrentPage,
                TotalPages = book.TotalPages,
                EpubSpinePath = book.EpubSpinePath,
                EpubTextOffset = book.EpubTextOffset,
                EpubScrollFraction = book.EpubScrollFraction,
                PdfTextOffset = book.PdfTextOffset,
                PdfScrollFraction = book.PdfScrollFraction,
                EpubBookmarks = book.Format == BookFormat.Epub && epubBookmarksByBook.TryGetValue(book.Id, out var epubMarks)
                    ? epubMarks : [],
                FragmentComments = commentsByBook.TryGetValue(book.Id, out var comments) ? comments : [],
                TextHighlights = highlightsByBook.TryGetValue(book.Id, out var highlights) ? highlights : [],
                PdfDrawings = book.Format.IsVisualReaderFormat() && drawingsByBook.TryGetValue(book.Id, out var drawings)
                    ? drawings : [],
                Status = book.Status,
                AddedAtUtc = book.AddedAtUtc,
                LastReadAtUtc = book.LastReadAtUtc,
                SeriesName = book.SeriesName,
                Tags = book.Tags,
                IsFavorite = book.IsFavorite,
                Shelf = book.Shelf,
                Author = book.Author,
                PublicationDate = book.PublicationDate,
                Publisher = book.Publisher,
                Language = book.Language,
                Description = book.Description,
                DetailedMetadataExtracted = book.DetailedMetadataExtracted,
                TitleEditedManually = book.TitleEditedManually,
                SeriesEditedManually = book.SeriesEditedManually,
                TagsEditedManually = book.TagsEditedManually,
                ContentFingerprint = book.ContentFingerprint,
                BookmarkedPages = bookmarksByBook.TryGetValue(book.Id, out var pageMarks) ? pageMarks : [],
                Preferences = prefsByBook.TryGetValue(book.Id, out var prefs) ? prefs : null
            });
        }
        var sessions = await _database.GetReadingSessionsAsync(null, ct).ConfigureAwait(false);
        if (sessions.Count > 0)
        {
            backup.ReadingSessions = sessions.ToList();
        }
        await JsonSerializer.SerializeAsync(output, backup, JsonOptions, ct).ConfigureAwait(false);
        return backup.Books.Count;
    }

    public async Task<BackupImportResult> ImportAsync(Stream input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        LibraryBackup backup;
        try
        {
            backup = await JsonSerializer.DeserializeAsync<LibraryBackup>(input, JsonOptions, ct).ConfigureAwait(false)
                ?? throw new InvalidDataException("El respaldo está vacío.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("El archivo no contiene un respaldo JSON válido.", ex);
        }

        Validate(backup);
        ct.ThrowIfCancellationRequested();
        var result = await _database.MergeBackupAsync(backup, ct).ConfigureAwait(false);
        if (backup.GlobalPreferences is { } preferences && _settings != null)
        {
            _settings.LayoutMode = preferences.LayoutMode;
            _settings.PageFitMode = preferences.PageFitMode;
            _settings.RightToLeftMangaMode = preferences.RightToLeftManga;
            _settings.VisualFilter = preferences.VisualFilter;
            if (preferences.PreserveImagesInFilter is { } preserveImages)
            {
                _settings.PreserveImagesInFilter = preserveImages;
            }
            if (preferences.VolumeButtonNavigationEnabled is { } volumeNavigation)
            {
                _settings.VolumeButtonNavigationEnabled = volumeNavigation;
            }
            if (preferences.DefaultTextFontFamily is { } family) _settings.DefaultTextFontFamily = family;
            if (preferences.DefaultTextFontPercent is { } size) _settings.DefaultTextFontPercent = size;
            if (preferences.DefaultTextTheme is { } textTheme) _settings.DefaultTextTheme = textTheme;
            if (preferences.DefaultTextLineSpacing is { } lineSpacing) _settings.DefaultTextLineSpacing = lineSpacing;
            if (preferences.DefaultTextHorizontalMargins is { } margins) _settings.DefaultTextHorizontalMargins = margins;
        }
        if (backup.GlobalPreferences?.OnlineTagLanguage is { } language && _onlineTagSettings != null)
            _onlineTagSettings.Language = language;
        return result;
    }

    private static void Validate(LibraryBackup backup)
    {
        if (backup.Schema != LibraryBackup.CurrentSchema || backup.Version != LibraryBackup.CurrentVersion)
            throw new InvalidDataException("Versión o tipo de respaldo no compatible.");
        if (backup.Books == null) throw new InvalidDataException("Falta la lista de documentos.");
        if (backup.GlobalPreferences is { } global &&
            (!Enum.IsDefined(global.LayoutMode) || !Enum.IsDefined(global.PageFitMode) ||
             !Enum.IsDefined(global.VisualFilter) ||
             (global.DefaultTextFontFamily is { } family && !Enum.IsDefined(family)) ||
             (global.DefaultTextFontPercent is { } size && size is < 70 or > 200) ||
             (global.DefaultTextTheme is { } textTheme && !Enum.IsDefined(textTheme)) ||
             (global.DefaultTextLineSpacing is { } lineSpacing && !Enum.IsDefined(lineSpacing)) ||
             (global.DefaultTextHorizontalMargins is { } margins && !Enum.IsDefined(margins))))
            throw new InvalidDataException("El respaldo contiene ajustes generales inválidos.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var allNoteIds = new HashSet<string>(StringComparer.Ordinal);
        var allHighlightIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var book in backup.Books)
        {
            if (book == null || string.IsNullOrWhiteSpace(book.Id) || book.Id.Length > 128 ||
                !ids.Add(book.Id) || string.IsNullOrWhiteSpace(book.Title) ||
                (book.FileName != null && (book.FileName.Length > 255 ||
                    book.FileName.IndexOfAny(['/', '\\', '\0']) >= 0 || string.IsNullOrWhiteSpace(book.FileName))) ||
                book.Format is not (BookFormat.Cbz or BookFormat.Cbr or BookFormat.Cb7 or BookFormat.Cbt or BookFormat.Pdf or BookFormat.Epub) ||
                !Enum.IsDefined(book.Status) || book.CurrentPage < 1 || book.TotalPages < 0 ||
                (book.TotalPages > 0 && book.CurrentPage > book.TotalPages) || book.BookmarkedPages == null ||
                book.EpubTextOffset < 0 || !double.IsFinite(book.EpubScrollFraction) ||
                book.EpubScrollFraction is < 0 or > 1 || book.EpubBookmarks == null ||
                book.PdfTextOffset < 0 || !double.IsFinite(book.PdfScrollFraction) ||
                book.PdfScrollFraction is < 0 or > 1 ||
                book.FragmentComments == null ||
                book.TextHighlights == null ||
                book.PdfDrawings == null ||
                (book.EpubSpinePath != null && book.EpubSpinePath.Length > 1024))
                throw new InvalidDataException("El respaldo contiene un documento inválido o duplicado.");

            var pages = new HashSet<int>();
            foreach (var page in book.BookmarkedPages)
                if (page < 1 || (book.TotalPages > 0 && page > book.TotalPages) || !pages.Add(page))
                    throw new InvalidDataException($"Marcador inválido en '{book.Title}'.");

            foreach (var mark in book.EpubBookmarks)
                if (mark.BookId != book.Id || string.IsNullOrWhiteSpace(mark.SpinePath) ||
                    mark.SpinePath.Length > 1024 || mark.TextOffset < 0 ||
                    !double.IsFinite(mark.ScrollFraction) || mark.ScrollFraction is < 0 or > 1)
                    throw new InvalidDataException($"Marcador EPUB inválido en '{book.Title}'.");

            var noteIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var note in book.FragmentComments)
                if (note == null || string.IsNullOrWhiteSpace(note.Id) || note.Id.Length > 128 ||
                    !noteIds.Add(note.Id) || !allNoteIds.Add(note.Id) ||
                    note.BookId != book.Id || note.Format != book.Format ||
                    !note.Format.IsSupportedBookFormat() ||
                    string.IsNullOrWhiteSpace(note.Quote) || note.Quote.Length > 20000 ||
                    string.IsNullOrWhiteSpace(note.AnchorText) || note.AnchorText.Length > 20000 ||
                    note.Prefix == null || note.Suffix == null ||
                    note.Prefix.Length > 128 || note.Suffix.Length > 128 ||
                    string.IsNullOrWhiteSpace(note.Comment) || note.Comment.Length > 4000 ||
                    note.TextOffset < 0 ||
                    (note.Format == BookFormat.Epub && (string.IsNullOrWhiteSpace(note.SpinePath) ||
                        note.SpinePath.Length > 1024)) ||
                    (note.Format.IsVisualReaderFormat() && (note.PageNumber < 1 ||
                        (book.TotalPages > 0 && note.PageNumber > book.TotalPages) ||
                        !double.IsFinite(note.PdfLeft) || !double.IsFinite(note.PdfBottom) ||
                        !double.IsFinite(note.PdfRight) || !double.IsFinite(note.PdfTop) ||
                        note.PdfRight < note.PdfLeft || note.PdfTop < note.PdfBottom)))
                    throw new InvalidDataException($"Comentario inválido en '{book.Title}'.");

            var highlightIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var hl in book.TextHighlights)
                if (hl == null || string.IsNullOrWhiteSpace(hl.Id) || hl.Id.Length > 128 ||
                    !highlightIds.Add(hl.Id) || !allHighlightIds.Add(hl.Id) ||
                    hl.BookId != book.Id || hl.Format != book.Format ||
                    !hl.Format.IsSupportedBookFormat() ||
                    string.IsNullOrWhiteSpace(hl.Quote) || hl.Quote.Length > 20000 ||
                    string.IsNullOrWhiteSpace(hl.AnchorText) || hl.AnchorText.Length > 20000 ||
                    hl.Prefix == null || hl.Suffix == null ||
                    hl.Prefix.Length > 128 || hl.Suffix.Length > 128 ||
                    !HighlightColors.IsValid(hl.ColorKey) ||
                    hl.TextOffset < 0 ||
                    (hl.Format == BookFormat.Epub && (string.IsNullOrWhiteSpace(hl.SpinePath) ||
                        hl.SpinePath.Length > 1024)) ||
                    (hl.Format.IsVisualReaderFormat() && (hl.PageNumber < 1 ||
                        (book.TotalPages > 0 && hl.PageNumber > book.TotalPages) ||
                        !double.IsFinite(hl.PdfLeft) || !double.IsFinite(hl.PdfBottom) ||
                        !double.IsFinite(hl.PdfRight) || !double.IsFinite(hl.PdfTop) ||
                        hl.PdfRight < hl.PdfLeft || hl.PdfTop < hl.PdfBottom ||
                        !HighlightColors.IsValidPdfRectsJson(hl.PdfRectsJson))))
                    throw new InvalidDataException($"Resaltado inválido en '{book.Title}'.");

            var drawingPages = new HashSet<int>();
            foreach (var drawing in book.PdfDrawings)
                if (drawing == null || !book.Format.IsVisualReaderFormat() ||
                    drawing.BookId != book.Id || drawing.PageNumber < 1 ||
                    (book.TotalPages > 0 && drawing.PageNumber > book.TotalPages) ||
                    !drawingPages.Add(drawing.PageNumber) ||
                    !double.IsFinite(drawing.PageWidth) || drawing.PageWidth <= 0 ||
                    !double.IsFinite(drawing.PageHeight) || drawing.PageHeight <= 0 ||
                    !PdfDrawingEngine.IsValidStrokesJson(drawing.StrokesJson, out var parsedCount) ||
                    parsedCount == 0)
                    throw new InvalidDataException($"Dibujo inválido en '{book.Title}'.");

            if (book.Preferences is { } preferences &&
                (preferences.BookId != book.Id || !Enum.IsDefined(preferences.LayoutMode) ||
                 !Enum.IsDefined(preferences.PageFitMode) || !Enum.IsDefined(preferences.VisualFilter) ||
                 !Enum.IsDefined(preferences.TextFontFamily) || preferences.TextFontPercent is < 70 or > 200 ||
                 !Enum.IsDefined(preferences.TextTheme) || !Enum.IsDefined(preferences.TextLineSpacing) ||
                 !Enum.IsDefined(preferences.TextHorizontalMargins)))
                throw new InvalidDataException($"Preferencias inválidas en '{book.Title}'.");
        }
    }
}
