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
        var backup = new LibraryBackup
        {
            GlobalPreferences = _settings == null && _onlineTagSettings == null ? null : new BackupGlobalPreferences
            {
                LayoutMode = _settings?.LayoutMode ?? ReaderLayoutMode.DoublePage,
                PageFitMode = _settings?.PageFitMode ?? PageFitMode.FitPage,
                RightToLeftManga = _settings?.RightToLeftMangaMode ?? false,
                VisualFilter = _settings?.VisualFilter ?? ReaderVisualFilter.None,
                VolumeButtonNavigationEnabled = _settings?.VolumeButtonNavigationEnabled,
                DefaultTextFontFamily = _settings?.DefaultTextFontFamily,
                DefaultTextFontPercent = _settings?.DefaultTextFontPercent,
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
                EpubBookmarks = book.Format == BookFormat.Epub
                    ? (await _database.GetEpubBookmarksAsync(book.Id, ct).ConfigureAwait(false)).ToList() : [],
                FragmentComments = (await _database.GetFragmentCommentsAsync(book.Id, ct).ConfigureAwait(false)).ToList(),
                TextHighlights = (await _database.GetTextHighlightsAsync(book.Id, ct).ConfigureAwait(false)).ToList(),
                PdfDrawings = book.Format == BookFormat.Pdf
                    ? (await _database.GetPdfDrawingsAsync(book.Id, ct).ConfigureAwait(false)).ToList() : [],
                Status = book.Status,
                AddedAtUtc = book.AddedAtUtc,
                LastReadAtUtc = book.LastReadAtUtc,
                SeriesName = book.SeriesName,
                Tags = book.Tags,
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
                BookmarkedPages = (await _database.GetBookmarkedPagesAsync(book.Id, ct).ConfigureAwait(false)).ToList(),
                Preferences = await _database.GetReaderPreferencesAsync(book.Id, ct).ConfigureAwait(false)
            });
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
            if (preferences.VolumeButtonNavigationEnabled is { } volumeNavigation)
            {
                _settings.VolumeButtonNavigationEnabled = volumeNavigation;
            }
            if (preferences.DefaultTextFontFamily is { } family) _settings.DefaultTextFontFamily = family;
            if (preferences.DefaultTextFontPercent is { } size) _settings.DefaultTextFontPercent = size;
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
             (global.DefaultTextFontPercent is { } size && size is < 70 or > 200)))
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
                book.Format is not (BookFormat.Cbz or BookFormat.Cbr or BookFormat.Pdf or BookFormat.Epub) ||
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
                    note.Format is not (BookFormat.Epub or BookFormat.Pdf) ||
                    string.IsNullOrWhiteSpace(note.Quote) || note.Quote.Length > 20000 ||
                    string.IsNullOrWhiteSpace(note.AnchorText) || note.AnchorText.Length > 20000 ||
                    note.Prefix == null || note.Suffix == null ||
                    note.Prefix.Length > 128 || note.Suffix.Length > 128 ||
                    string.IsNullOrWhiteSpace(note.Comment) || note.Comment.Length > 4000 ||
                    note.TextOffset < 0 ||
                    (note.Format == BookFormat.Epub && (string.IsNullOrWhiteSpace(note.SpinePath) ||
                        note.SpinePath.Length > 1024)) ||
                    (note.Format == BookFormat.Pdf && (note.PageNumber < 1 ||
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
                    hl.Format is not (BookFormat.Epub or BookFormat.Pdf) ||
                    string.IsNullOrWhiteSpace(hl.Quote) || hl.Quote.Length > 20000 ||
                    string.IsNullOrWhiteSpace(hl.AnchorText) || hl.AnchorText.Length > 20000 ||
                    hl.Prefix == null || hl.Suffix == null ||
                    hl.Prefix.Length > 128 || hl.Suffix.Length > 128 ||
                    !HighlightColors.IsValid(hl.ColorKey) ||
                    hl.TextOffset < 0 ||
                    (hl.Format == BookFormat.Epub && (string.IsNullOrWhiteSpace(hl.SpinePath) ||
                        hl.SpinePath.Length > 1024)) ||
                    (hl.Format == BookFormat.Pdf && (hl.PageNumber < 1 ||
                        (book.TotalPages > 0 && hl.PageNumber > book.TotalPages) ||
                        !double.IsFinite(hl.PdfLeft) || !double.IsFinite(hl.PdfBottom) ||
                        !double.IsFinite(hl.PdfRight) || !double.IsFinite(hl.PdfTop) ||
                        hl.PdfRight < hl.PdfLeft || hl.PdfTop < hl.PdfBottom ||
                        !HighlightColors.IsValidPdfRectsJson(hl.PdfRectsJson))))
                    throw new InvalidDataException($"Resaltado inválido en '{book.Title}'.");

            var drawingPages = new HashSet<int>();
            foreach (var drawing in book.PdfDrawings)
                if (drawing == null || book.Format != BookFormat.Pdf ||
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
                 !Enum.IsDefined(preferences.TextFontFamily) || preferences.TextFontPercent is < 70 or > 200))
                throw new InvalidDataException($"Preferencias inválidas en '{book.Title}'.");
        }
    }
}
