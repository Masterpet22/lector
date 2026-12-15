using Microsoft.Maui.ApplicationModel.DataTransfer;
using NebulaReader.Models;
using NebulaReader.Services;
using SkiaSharp;

namespace NebulaReader.Views;

internal enum PdfSelectionKeyAction
{
    Copy,
    Clear,
    Search,
    Left,
    Right,
    Up,
    Down
}

public partial class ReaderPage
{
    private ILibraryDatabase? _pdfDatabase;
    private PdfOcrService? _pdfOcr;
    private readonly PdfOcrCache _pdfOcrCache = new(Path.Combine(FileSystem.CacheDirectory, "pdf_ocr"));
    private DocumentSearchPanel? _pdfSearchPanel;
    private ReaderNotesPanel? _pdfNotesPanel;
    private PdfPageTextMap? _pdfTextMap;
    private bool _pdfHasCachedRecognition;
    private FragmentComment[] _pdfComments = [];
    private List<TextHighlight> _pdfHighlights = [];
    private IReadOnlyList<PdfDocumentLink> _pdfLinks = [];
    private TextHighlight? _activeEditHighlight;
    private string _lastHighlightColorKey = HighlightColors.DefaultKey;
    private readonly Dictionary<string, Border> _pdfColorSwatches = new(StringComparer.Ordinal);
    private Button? _pdfRemoveHighlightButton;
    private DocumentSearchHit? _pdfSearchHit;
    private SKRect _pdfCurrentRect;
    private int _pdfSelectionStart = -1;
    private int _pdfSelectionEnd = -1;
    private bool _pdfSelectionDragging;
    private DateTime _pdfSelectionDragEndedUtc;
    private int _pdfTextGeneration;
    private string? _pdfDocumentHash;
    private string? _pdfHashBookId;
    private CancellationTokenSource? _pdfOcrCancellation;
    private string _pdfOcrLanguage = OcrLanguageCatalog.DefaultCode;
    private string? _pdfTransientStatusMessage;
    private CancellationTokenSource? _pdfStatusHideCts;
    private (float Left, float Top, float Right, float Bottom) _lastMenuAnchorPx;
    private bool _menuRepositionQueued;
#if WINDOWS
    private bool _windowsOverlaySyncQueued;
    private int _windowsOverlayRevision;
    private string? _lastWindowsOverlayKey;
#endif

    internal bool HasPdfSelection => _pdfSelectionStart >= 0 && _pdfSelectionEnd >= 0 && _pdfTextMap != null;
    internal bool HasActivePdfHighlightEdit => _activeEditHighlight != null;
    internal bool IsPdfSelectionDragging => _pdfSelectionDragging;
    internal bool IsPdfAuxiliaryPanelOpen =>
        _pdfSearchPanel?.IsExpanded == true || _pdfNotesPanel?.IsVisible == true;

    private void InitializePdfText(ILibraryDatabase database, PdfOcrService ocr)
    {
        _pdfDatabase = database;
        _pdfOcr = ocr;
        _pdfSearchPanel = new DocumentSearchPanel(SearchOriginalPdfAsync, NavigatePdfSearchHitAsync,
            index => $"Página {index + 1}");
        PdfSearchHost.Add(_pdfSearchPanel);
        _pdfSearchPanel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(VisualElement.IsVisible))
            {
                PdfSearchHost.IsVisible = _pdfSearchPanel.IsVisible;
                if (_pdfSearchPanel.IsVisible) ClearPdfSelection();
            }
        };
        _pdfNotesPanel = new ReaderNotesPanel(database, this, () => ViewModel?.CurrentBook?.Id,
            async () => ViewModel?.CurrentBook is { } book
                ? (await database.GetBookmarkedPagesAsync(book.Id))
                    .Select(page => new ReaderNoteBookmark($"Página {page}", null, page, 0, 0)).ToArray()
                : [],
            async bookmark => await NavigatePdfPageAsync(bookmark.PageNumber),
            OpenPdfCommentAsync, note => $"Página {note.PageNumber}",
            OpenPdfHighlightAsync, hl => $"Página {hl.PageNumber}",
            async () =>
            {
                await RefreshPdfTextPageAsync();
                await ReloadVisiblePdfDrawingsAsync();
            },
            OpenPdfDrawingPageAsync,
            showDrawingsTab: true,
            deleteBookmark: async bookmark =>
            {
                if (ViewModel?.CurrentBook is not { } book) return;
                await database.SetBookmarkAsync(book.Id, bookmark.PageNumber, false);
                ViewModel.RemoveBookmarkFromState(bookmark.PageNumber);
            });
        PdfNotesHost.Add(_pdfNotesPanel);
        _pdfNotesPanel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(VisualElement.IsVisible))
            {
                PdfNotesHost.IsVisible = _pdfNotesPanel.IsVisible;
                if (_pdfNotesPanel.IsVisible) ClearPdfSelection();
                else _ = RefreshPdfTextPageAsync();
            }
        };

        Button AddContextAction(string text, string icon, EventHandler action, string? description = null)
        {
            var button = new Button
            {
                Text = text,
                ImageSource = icon,
                ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 4),
                FontSize = 11.5,
                Padding = new Thickness(7, 4),
                MinimumWidthRequest = 40,
                HeightRequest = 38,
                MinimumHeightRequest = 38,
                CornerRadius = 10,
                BackgroundColor = Color.FromArgb("#211C35"),
                BorderColor = Color.FromArgb("#3A2F5E"),
                BorderWidth = 1,
                TextColor = Colors.White
            };
            var desc = description ?? text;
            SemanticProperties.SetDescription(button, desc);
            ToolTipProperties.SetText(button, desc);
            button.Clicked += action;
            PdfSelectionButtons.Children.Add(button);
            return button;
        }

        AddContextAction("Copiar", "nebula_copy.png", async (_, _) => await CopyPdfSelectionAsync());
        AddContextAction("Compartir", "nebula_share.png", async (_, _) => await SharePdfSelectionAsync(), "Compartir texto");
        AddContextAction("Comentar", "nebula_comment.png", async (_, _) => await CommentPdfSelectionAsync());
        AddContextAction("Resaltar", "nebula_highlight.png", (_, _) => TogglePdfHighlightPalette());

        foreach (var option in HighlightColors.Palette)
        {
            var colorOption = option;
            var swatchVisual = new Border
            {
                WidthRequest = 28,
                HeightRequest = 28,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                BackgroundColor = Color.FromArgb(colorOption.SwatchHex),
                Stroke = NebulaTheme.ControlBorder,
                StrokeThickness = 1.5,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
                InputTransparent = true
            };
            var hitButton = new Button
            {
                WidthRequest = 44,
                HeightRequest = 44,
                MinimumWidthRequest = 44,
                MinimumHeightRequest = 44,
                CornerRadius = 22
            };
            NebulaTheme.ApplyOverlayHitStyle(hitButton);
            SemanticProperties.SetDescription(hitButton, $"Resaltar en {colorOption.Label}");
            ToolTipProperties.SetText(hitButton, $"Resaltar en {colorOption.Label}");
            hitButton.Clicked += async (_, _) => await ApplyPdfHighlightColorAsync(colorOption.Key);
            var swatchHost = new Grid { WidthRequest = 44, HeightRequest = 44 };
            swatchHost.Add(swatchVisual);
            swatchHost.Add(hitButton);
            _pdfColorSwatches[colorOption.Key] = swatchVisual;
            PdfHighlightPaletteRow.Children.Add(swatchHost);
        }

        _pdfRemoveHighlightButton = new Button
        {
            Text = "Quitar",
            ImageSource = "nebula_trash.png",
            ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 4),
            FontSize = 12,
            Padding = new Thickness(9, 2),
            MinimumWidthRequest = 40,
            HeightRequest = 32,
            MinimumHeightRequest = 32,
            CornerRadius = 10,
            BackgroundColor = Color.FromArgb("#3A1D2E"),
            BorderColor = Color.FromArgb("#7A3458"),
            BorderWidth = 1,
            TextColor = Colors.White,
            IsVisible = false
        };
        SemanticProperties.SetDescription(_pdfRemoveHighlightButton, "Quitar resaltado");
        ToolTipProperties.SetText(_pdfRemoveHighlightButton, "Quitar resaltado");
        _pdfRemoveHighlightButton.Clicked += async (_, _) => await RemoveActivePdfHighlightAsync();
        PdfHighlightPaletteRow.Children.Add(_pdfRemoveHighlightButton);

        PdfSelectionMenu.SizeChanged += (_, _) =>
        {
            if (PdfSelectionMenu.IsVisible && (HasPdfSelection || HasActivePdfHighlightEdit))
                UpdatePdfSelectionMenuPosition();
        };

        UpdatePdfOcrControls();
    }

    private const double ComicOcrPageDimension = 1000.0;

    private void OnPdfSearchClicked(object? sender, EventArgs e)
    {
        if (ViewModel?.SupportsVisualAnnotations != true || _pdfSearchPanel == null) return;
        ClearPdfSelection();
        ViewModel.IsReadingOptionsVisible = false;
        ViewModel.IsNavigationOverlayVisible = false;
        _pdfNotesPanel?.Hide();
        PdfNotesHost.IsVisible = false;
        _pdfSearchPanel.Show();
        PdfSearchHost.IsVisible = true;
    }

    private async void OnPdfNotesClicked(object? sender, EventArgs e)
    {
        if (ViewModel?.SupportsVisualAnnotations != true || _pdfNotesPanel == null) return;
        ClearPdfSelection();
        ViewModel.IsReadingOptionsVisible = false;
        ViewModel.IsNavigationOverlayVisible = false;
        _pdfSearchPanel?.Hide();
        PdfSearchHost.IsVisible = false;
        PdfNotesHost.IsVisible = true;
        await _pdfNotesPanel.ShowAsync(true);
    }

    private async void OnPdfRecognizePageClicked(object? sender, EventArgs e)
    {
        if (ViewModel?.SupportsVisualAnnotations != true) return;
        ClearPdfSelection();
        ViewModel.IsReadingOptionsVisible = false;
        await RecognizePdfAsync(document: false);
    }

    private async void OnPdfRecognizeDocumentClicked(object? sender, EventArgs e)
    {
        if (ViewModel?.SupportsVisualAnnotations != true) return;
        ClearPdfSelection();
        ViewModel.IsReadingOptionsVisible = false;
        await RecognizePdfAsync(document: true);
    }

    private void OnPdfCancelOcrClicked(object? sender, EventArgs e)
    {
        _pdfOcrCancellation?.Cancel();
    }

    private async Task RefreshPdfTextPageAsync()
    {
        var generation = ++_pdfTextGeneration;
        if (ViewModel?.CurrentBook is not { } book || !book.Format.IsVisualReaderFormat())
        {
            _pdfTextMap = null;
            _pdfComments = [];
            _pdfHighlights = [];
            _pdfLinks = [];
            ClearPdfSelection();
            UpdatePdfOcrControls();
            InvalidateCanvasSurface();
            return;
        }

        var pageNumber = ViewModel.CurrentPageIndex + 1;
        _pdfTextMap = null;
        _pdfHasCachedRecognition = false;
        _pdfComments = [];
        _pdfHighlights = [];
        _pdfLinks = [];
        ClearPdfSelection();
#if WINDOWS
        SyncWindowsPdfOverlay(force: true);
#endif
        UpdatePdfOcrControls();
        try
        {
            PdfPageTextMap? map;
            IReadOnlyList<PdfDocumentLink> extractedLinks;
            var hasOcr = false;

            if (book.Format == BookFormat.Pdf)
            {
                using var extractor = await PdfTextExtractor.OpenAsync(book.FilePath);
                var (native, pageLinks) = await Task.Run(() =>
                {
                    var extractedMap = extractor.ExtractTextMap(pageNumber);
                    var links = extractor.ExtractLinks(pageNumber, extractedMap);
                    return (extractedMap, links);
                });
                map = native;
                extractedLinks = pageLinks;
                if (NeedsPdfRecognition(native))
                {
                    var cached = await ReadPdfOcrAsync(book, pageNumber);
                    if (cached != null)
                    {
                        map = PdfPageTextMap.FromOcr(native.Width, native.Height, cached);
                        hasOcr = true;
                    }
                }
            }
            else
            {
                extractedLinks = Array.Empty<PdfDocumentLink>();
                var cached = await ReadPdfOcrAsync(book, pageNumber);
                if (cached != null)
                {
                    map = PdfPageTextMap.FromOcr(ComicOcrPageDimension, ComicOcrPageDimension, cached);
                    hasOcr = true;
                }
                else
                {
                    map = null;
                }
            }

            var comments = (await _pdfDatabase!.GetFragmentCommentsAsync(book.Id))
                .Where(note => note.Format == book.Format && note.PageNumber == pageNumber).ToArray();
            var highlights = (await _pdfDatabase!.GetTextHighlightsAsync(book.Id))
                .Where(item => item.Format == book.Format && item.PageNumber == pageNumber).ToList();
            if (generation != _pdfTextGeneration || ViewModel?.CurrentBook?.Id != book.Id ||
                ViewModel.CurrentPageIndex + 1 != pageNumber) return;
            _pdfTextMap = map;
            _pdfHasCachedRecognition = hasOcr;
            _pdfComments = comments;
            _pdfHighlights = highlights;
            _pdfLinks = extractedLinks;
#if WINDOWS
            _windowsOverlayRevision++;
#endif
            UpdatePdfOcrControls();
            InvalidateCanvasSurface();
#if WINDOWS
            SyncWindowsPdfOverlay(force: true);
#endif
        }
        catch (Exception ex)
        {
            if (generation == _pdfTextGeneration)
                ShowPdfStatus($"Texto no disponible: {ex.Message}", autoHideSeconds: 4);
        }
    }

    private async Task<string?> GetPdfHashAsync(BookItem book, CancellationToken ct = default)
    {
        if (_pdfHashBookId == book.Id) return _pdfDocumentHash;
        var hash = await Task.Run(async () =>
        {
#if ANDROID
            using var stream = book.FilePath.StartsWith("content://", StringComparison.OrdinalIgnoreCase)
                ? Android.App.Application.Context.ContentResolver?.OpenInputStream(Android.Net.Uri.Parse(book.FilePath)!)
                    ?? throw new FileNotFoundException("No se pudo abrir el documento.")
                : File.OpenRead(book.FilePath.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                    ? new Uri(book.FilePath).LocalPath : book.FilePath);
#else
            using var stream = File.OpenRead(book.FilePath.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                ? new Uri(book.FilePath).LocalPath : book.FilePath);
#endif
            return await PdfOcrCache.FingerprintAsync(stream, ct).ConfigureAwait(false);
        }, ct);
        _pdfHashBookId = book.Id;
        _pdfDocumentHash = hash;
        return hash;
    }

    private async Task<PdfOcrResult?> ReadPdfOcrAsync(BookItem book, int pageNumber,
        CancellationToken ct = default)
    {
        if (!_pdfOcrCache.HasAnyEntries()) return null;
        var hash = await GetPdfHashAsync(book, ct);
        if (hash == null) return null;
        foreach (var language in new[] { "auto", "es", "en" })
        {
            var result = await _pdfOcrCache.ReadAsync(hash, pageNumber, language, ct);
            if (result != null) return result;
        }
        return null;
    }

    private async Task SearchOriginalPdfAsync(string term, IProgress<DocumentSearchProgress> progress,
        CancellationToken ct)
    {
        if (ViewModel?.CurrentBook is not { } book || !book.Format.IsVisualReaderFormat()) return;
        if (book.Format == BookFormat.Pdf)
        {
            using var extractor = await PdfTextExtractor.OpenAsync(book.FilePath, ct);
            await DocumentTextSearch.SearchAsync(extractor.PageCount,
                async (index, token) =>
                {
                    var map = extractor.ExtractTextMap(index + 1);
                    if (!NeedsPdfRecognition(map)) return map.Text;
                    var cached = await ReadPdfOcrAsync(book, index + 1, token);
                    return cached == null ? map.Text : PdfPageTextMap.FromOcr(map.Width, map.Height, cached).Text;
                }, term, progress, ct);
            return;
        }

        var totalPages = Math.Max(0, ViewModel.TotalPages);
        await DocumentTextSearch.SearchAsync(totalPages,
            async (index, token) =>
            {
                var cached = await ReadPdfOcrAsync(book, index + 1, token);
                return cached == null
                    ? string.Empty
                    : PdfPageTextMap.FromOcr(ComicOcrPageDimension, ComicOcrPageDimension, cached).Text;
            }, term, progress, ct);
    }

    private async Task NavigatePdfSearchHitAsync(DocumentSearchHit hit)
    {
        _pdfSearchHit = hit;
        await NavigatePdfPageAsync(hit.UnitIndex + 1);
        InvalidateCanvasSurface();
    }

    private async Task NavigatePdfPageAsync(int pageNumber)
    {
        if (ViewModel is not { } vm || pageNumber < 1 || pageNumber > vm.TotalPages) return;
        ClearPdfSelection();
        if (vm.CurrentPageIndex != pageNumber - 1) await vm.GoToPageAsync(pageNumber - 1);
        await RefreshPdfTextPageAsync();
    }

    private async Task OpenPdfCommentAsync(FragmentComment note)
    {
        _pdfSearchHit = new DocumentSearchHit(note.PageNumber - 1, note.TextOffset,
            note.AnchorText.Length, "");
        await NavigatePdfPageAsync(note.PageNumber);
        if (_pdfTextMap is { } map)
        {
            var found = FragmentCommentAnchor.Locate(map.Text, note);
            if (found.HasValue) _pdfSearchHit = _pdfSearchHit with { TextOffset = found.Value };
        }
        InvalidateCanvasSurface();
    }

    private async Task RecognizePdfAsync(bool document)
    {
        if (_pdfOcrCancellation != null || ViewModel?.CurrentBook is not { } book || !book.Format.IsVisualReaderFormat()) return;
        var isPdf = book.Format == BookFormat.Pdf;
        if (!document)
        {
            if (isPdf && _pdfTextMap != null && !NeedsPdfRecognition(_pdfTextMap))
            {
                ShowPdfStatus("Esta página ya contiene texto seleccionable.", autoHideSeconds: 3);
                return;
            }
            if (!isPdf && _pdfHasCachedRecognition)
            {
                ShowPdfStatus("Esta página ya cuenta con texto reconocido.", autoHideSeconds: 3);
                return;
            }
        }
        var language = await NebulaDialog.ShowOcrLanguagePickerAsync(this, _pdfOcrLanguage);
        if (language == null) return;
        _pdfOcrLanguage = language;
        var cancellation = new CancellationTokenSource();
        _pdfOcrCancellation = cancellation;
        UpdatePdfOcrControls();
        var completed = 0;
        try
        {
            var hash = await GetPdfHashAsync(book, cancellation.Token);
            if (isPdf)
            {
                using var extractor = await PdfTextExtractor.OpenAsync(book.FilePath, cancellation.Token);
                using var renderer = await PdfBookSource.OpenAsync(book.FilePath, book.Title, cancellation.Token);
                var pages = document ? Enumerable.Range(1, extractor.PageCount) : [ViewModel.CurrentPageIndex + 1];
                foreach (var pageNumber in pages)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    ShowPdfStatus($"Reconociendo {pageNumber}/{extractor.PageCount}…");
                    var map = extractor.ExtractTextMap(pageNumber);
                    if (!NeedsPdfRecognition(map) || await ReadPdfOcrAsync(book, pageNumber, cancellation.Token) != null)
                        continue;
                    var page = extractor.ExtractPage(pageNumber, includeImages: false);
                    using var bitmap = await renderer.GetPageBitmapAsync(pageNumber - 1, 1800, cancellation.Token);
                    if (bitmap == null) continue;
                    var result = await _pdfOcr!.RecognizeAsync(bitmap, page, language, cancellation.Token);
                    if (!result.HasText) continue;
                    if (hash != null) await _pdfOcrCache.WriteAsync(hash, result, cancellation.Token);
                    completed++;
                    if (ViewModel?.CurrentPageIndex + 1 == pageNumber) await RefreshPdfTextPageAsync();
                }
            }
            else
            {
                var totalPages = Math.Max(1, ViewModel.TotalPages);
                var pages = document ? Enumerable.Range(1, totalPages) : [ViewModel.CurrentPageIndex + 1];
                foreach (var pageNumber in pages)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    ShowPdfStatus($"Reconociendo {pageNumber}/{totalPages}…");
                    if (await ReadPdfOcrAsync(book, pageNumber, cancellation.Token) != null)
                        continue;
                    if (ViewModel is not { } vm) break;
                    using var bitmap = await vm.DecodePageForOcrAsync(pageNumber - 1, 1800, cancellation.Token);
                    if (bitmap == null) continue;
                    var result = await _pdfOcr!.RecognizeAsync(bitmap, pageNumber,
                        ComicOcrPageDimension, ComicOcrPageDimension, language, cancellation.Token);
                    if (!result.HasText) continue;
                    if (hash != null) await _pdfOcrCache.WriteAsync(hash, result, cancellation.Token);
                    completed++;
                    if (ViewModel?.CurrentPageIndex + 1 == pageNumber) await RefreshPdfTextPageAsync();
                }
            }
            ShowPdfStatus(completed == 0 ? "No se detectó texto nuevo; la página sigue visible."
                : $"OCR completado en {completed} página(s). Revisa el texto reconocido.", autoHideSeconds: 4);
        }
        catch (OperationCanceledException)
        {
            ShowPdfStatus($"OCR cancelado. {completed} página(s) procesada(s).", autoHideSeconds: 4);
        }
        catch (Exception ex)
        {
            ShowPdfStatus($"OCR no disponible: {ex.Message}", autoHideSeconds: 5);
        }
        finally
        {
            _pdfOcrCancellation = null;
            cancellation.Dispose();
            UpdatePdfOcrControls();
        }
    }

    private void ShowPdfStatus(string message, int autoHideSeconds = 0)
    {
        _pdfStatusHideCts?.Cancel();
        _pdfStatusHideCts?.Dispose();
        _pdfStatusHideCts = null;
        _pdfTransientStatusMessage = message;
        UpdatePdfOcrControls();
        if (autoHideSeconds > 0)
        {
            var cts = new CancellationTokenSource();
            _pdfStatusHideCts = cts;
            _ = HidePdfStatusLaterAsync(autoHideSeconds, cts.Token);
        }
    }

    private async Task HidePdfStatusLaterAsync(int seconds, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds), token);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (token.IsCancellationRequested || AppLifetime.IsShuttingDown) return;
                _pdfTransientStatusMessage = null;
                UpdatePdfOcrControls();
            });
        }
        catch (OperationCanceledException) { }
    }

    private void UpdatePdfOcrControls()
    {
        var isVisual = ViewModel?.SupportsVisualAnnotations == true;
        var isPdf = ViewModel?.CurrentBook?.Format == BookFormat.Pdf;
        var ocrRunning = _pdfOcrCancellation != null;
        var needsPageOcr = isPdf
            ? (_pdfTextMap != null && !_pdfHasCachedRecognition && NeedsPdfRecognition(_pdfTextMap))
            : (isVisual && !_pdfHasCachedRecognition);

        if (PdfRecognizePageOptionButton != null)
        {
            PdfRecognizePageOptionButton.IsVisible = isVisual && !ocrRunning && needsPageOcr;
            PdfRecognizePageOptionButton.IsEnabled = !ocrRunning;
        }
        if (PdfRecognizeDocumentOptionButton != null)
        {
            PdfRecognizeDocumentOptionButton.IsVisible = isVisual;
            PdfRecognizeDocumentOptionButton.IsEnabled = !ocrRunning;
        }
        if (PdfCancelOcrOptionButton != null)
            PdfCancelOcrOptionButton.IsVisible = isVisual && ocrRunning;

        if (PdfOcrBanner == null) return;
        var hasStatus = !string.IsNullOrWhiteSpace(_pdfTransientStatusMessage);
        var hudVisible = ViewModel?.IsHudVisible == true && ViewModel.IsReadingLocked == false &&
            !ViewModel.IsReadingOptionsVisible && !ViewModel.IsNavigationOverlayVisible && !IsPdfAuxiliaryPanelOpen;
        var showQuickRecognize = isPdf && needsPageOcr && !ocrRunning && hudVisible && !HasPdfSelection && !IsPdfDrawingMode;

        PdfOcrStatusLabel.Text = _pdfTransientStatusMessage ?? string.Empty;
        PdfOcrStatusLabel.IsVisible = hasStatus;
        PdfOcrQuickRecognizeButton.IsVisible = showQuickRecognize;
        PdfOcrQuickCancelButton.IsVisible = isVisual && ocrRunning;
        PdfOcrBanner.IsVisible = isVisual && (ocrRunning || hasStatus || showQuickRecognize);
    }

    internal bool CanDirectlySelectPdfText() =>
        !IsPdfDrawingMode &&
        ViewModel is { SupportsVisualAnnotations: true, IsReadingLocked: false,
            IsReadingOptionsVisible: false, IsNavigationOverlayVisible: false } &&
        !IsPdfAuxiliaryPanelOpen &&
        _pdfTextMap is { Words.Count: > 0 } &&
        !_pdfCurrentRect.IsEmpty &&
        CanvasPixelWidth > 0 && CanvasPixelHeight > 0;

    internal bool WasPdfSelectionJustFinished() =>
        (DateTime.UtcNow - _pdfSelectionDragEndedUtc).TotalMilliseconds < 280;

    internal int TryHitPdfWordAt(float pixelX, float pixelY, double maxDipDistance)
    {
        if (!CanDirectlySelectPdfText() || _pdfTextMap is not { } map) return -1;
        var (pdfX, pdfY) = PdfSelectionGeometry.ScreenToPdf(pixelX, pixelY,
            CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
            _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
            map.Width, map.Height);
        var scaleX = _pdfCurrentRect.Width / map.Width * _zoom;
        var scaleY = _pdfCurrentRect.Height / map.Height * _zoom;
        var maxPx = maxDipDistance * DipToPixelScale();
        return PdfSelectionGeometry.TryHitWord(map, pdfX, pdfY, scaleX, scaleY, maxPx);
    }

    internal PdfSelectionHandle HitTestPdfSelectionHandle(float pixelX, float pixelY)
    {
        if (!HasPdfSelection || !CanDirectlySelectPdfText() || _pdfTextMap is not { } map)
            return PdfSelectionHandle.None;
        var radiusPx = 30f * DipToPixelScale();
        return PdfSelectionGeometry.HitTestHandle(map, _pdfSelectionStart, _pdfSelectionEnd,
            pixelX, pixelY, CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
            _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
            radiusPx);
    }

    internal void BeginDirectPdfSelectionAtWord(int wordIndex, bool fromTouch)
    {
        if (_pdfTextMap is not { } map || wordIndex < 0 || wordIndex >= map.Words.Count) return;
        StopFlingInertia();
        _activeEditHighlight = null;
        _pdfSelectionStart = wordIndex;
        _pdfSelectionEnd = wordIndex;
        _pdfSelectionDragging = true;
        if (ViewModel != null) ViewModel.IsHudVisible = false;
        PdfSelectionButtons.IsVisible = true;
        PdfHighlightPaletteRow.IsVisible = false;
        PdfSelectionMenu.IsVisible = false;
        UpdatePdfOcrControls();
        if (fromTouch)
        {
            try { HapticFeedback.Default.Perform(HapticFeedbackType.LongPress); }
            catch { /* Haptics are optional on devices without vibrator support. */ }
        }
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfOverlay(force: true);
#endif
    }

    internal void BeginPdfHandleDrag(PdfSelectionHandle handle)
    {
        if (!HasPdfSelection || handle == PdfSelectionHandle.None) return;
        StopFlingInertia();
        var min = Math.Min(_pdfSelectionStart, _pdfSelectionEnd);
        var max = Math.Max(_pdfSelectionStart, _pdfSelectionEnd);
        _pdfSelectionStart = handle == PdfSelectionHandle.Start ? max : min;
        _pdfSelectionEnd = handle == PdfSelectionHandle.Start ? min : max;
        _pdfSelectionDragging = true;
        PdfSelectionMenu.IsVisible = false;
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfOverlay(force: true);
#endif
    }

    internal bool ExtendPdfSelectionAt(float pixelX, float pixelY)
    {
        if (_pdfTextMap is not { Words.Count: > 0 } map || _pdfCurrentRect.IsEmpty ||
            CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0)
            return false;
        var (pdfX, pdfY) = PdfSelectionGeometry.ScreenToPdf(pixelX, pixelY,
            CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
            _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
            map.Width, map.Height);
        var wordIndex = map.ClosestWord(pdfX, pdfY);
        if (wordIndex < 0) return false;
        if (_pdfSelectionStart < 0) _pdfSelectionStart = wordIndex;
        if (_pdfSelectionEnd == wordIndex) return true;
        _pdfSelectionEnd = wordIndex;
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfOverlay(force: true);
#endif
        return true;
    }

    internal void FinishPdfSelectionDrag()
    {
        _pdfSelectionDragging = false;
        _pdfSelectionDragEndedUtc = DateTime.UtcNow;
        if (HasPdfSelection)
        {
            _activeEditHighlight = null;
            PdfSelectionButtons.IsVisible = true;
            PdfHighlightPaletteRow.IsVisible = false;
            PdfSelectionMenu.IsVisible = true;
            UpdatePdfSelectionMenuPosition();
        }
        else
        {
            PdfSelectionMenu.IsVisible = false;
        }
        UpdatePdfOcrControls();
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfOverlay(force: true);
#endif
    }

    internal void ClearPdfSelection()
    {
        var changed = _pdfSelectionStart >= 0 || _pdfSelectionEnd >= 0 || _pdfSelectionDragging ||
            _activeEditHighlight != null || (PdfSelectionMenu?.IsVisible == true);
        _pdfSelectionStart = -1;
        _pdfSelectionEnd = -1;
        _pdfSelectionDragging = false;
        _activeEditHighlight = null;
        if (PdfHighlightPaletteRow != null) PdfHighlightPaletteRow.IsVisible = false;
        if (PdfSelectionButtons != null) PdfSelectionButtons.IsVisible = true;
        if (PdfSelectionMenu != null) PdfSelectionMenu.IsVisible = false;
        if (changed)
        {
            UpdatePdfOcrControls();
            InvalidateCanvasSurface();
#if WINDOWS
            SyncWindowsPdfOverlay(force: true);
#endif
        }
    }

    internal bool TryOpenPdfHighlightAtDip(double dipX, double dipY)
    {
        if (ViewModel is not { SupportsVisualAnnotations: true, IsReadingLocked: false,
                IsReadingOptionsVisible: false, IsNavigationOverlayVisible: false } ||
            IsPdfAuxiliaryPanelOpen || _pdfHighlights.Count == 0 || _pdfTextMap is not { } map ||
            _pdfCurrentRect.IsEmpty || CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0)
            return false;

        var scale = Math.Max(0.5f, DipToPixelScale());
        var pixelX = (float)(dipX * scale);
        var pixelY = (float)(dipY * scale);
        var (pdfX, pdfY) = PdfSelectionGeometry.ScreenToPdf(pixelX, pixelY,
            CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
            _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
            map.Width, map.Height);
        var scaleX = _pdfCurrentRect.Width / map.Width * _zoom;
        var scaleY = _pdfCurrentRect.Height / map.Height * _zoom;
        var hit = PdfSelectionGeometry.HitTestHighlight(_pdfHighlights, map, pdfX, pdfY,
            scaleX, scaleY, maxPixelDistance: 6 * scale);
        if (hit == null) return false;

        _activeEditHighlight = hit;
        if (ViewModel != null) ViewModel.IsHudVisible = false;
        PdfSelectionButtons.IsVisible = false;
        UpdateHighlightPaletteVisuals(hit.ColorKey, showRemove: true);
        PdfHighlightPaletteRow.IsVisible = true;
        PdfSelectionMenu.IsVisible = true;
        UpdatePdfSelectionMenuPosition();
        return true;
    }

    internal bool TryHandlePdfSelectionKey(PdfSelectionKeyAction action, bool shift)
    {
        if (ViewModel?.SupportsVisualAnnotations != true || ViewModel.IsReadingLocked) return false;
        if (action == PdfSelectionKeyAction.Search)
        {
            OnPdfSearchClicked(this, EventArgs.Empty);
            return true;
        }
        if (!HasPdfSelection || _pdfTextMap is not { Words.Count: > 0 } map) return false;

        switch (action)
        {
            case PdfSelectionKeyAction.Copy:
                _ = CopyPdfSelectionAsync();
                return true;
            case PdfSelectionKeyAction.Clear:
                ClearPdfSelection();
                return true;
            case PdfSelectionKeyAction.Left:
            case PdfSelectionKeyAction.Right:
                {
                    var next = Math.Clamp(_pdfSelectionEnd + (action == PdfSelectionKeyAction.Left ? -1 : 1),
                        0, map.Words.Count - 1);
                    if (!shift) _pdfSelectionStart = next;
                    _pdfSelectionEnd = next;
                    PdfSelectionMenu.IsVisible = true;
                    UpdatePdfSelectionMenuPosition();
                    InvalidateCanvasSurface();
#if WINDOWS
                    SyncWindowsPdfOverlay(force: true);
#endif
                    return true;
                }
            case PdfSelectionKeyAction.Up:
            case PdfSelectionKeyAction.Down:
                if (!shift) return false;
                {
                    var next = PdfSelectionGeometry.MoveWordVertical(map, _pdfSelectionEnd,
                        action == PdfSelectionKeyAction.Up ? -1 : 1);
                    _pdfSelectionEnd = next;
                    PdfSelectionMenu.IsVisible = true;
                    UpdatePdfSelectionMenuPosition();
                    InvalidateCanvasSurface();
#if WINDOWS
                    SyncWindowsPdfOverlay(force: true);
#endif
                    return true;
                }
            default:
                return false;
        }
    }

    private void SchedulePdfSelectionMenuReposition()
    {
        if ((!HasPdfSelection && !HasActivePdfHighlightEdit) || _pdfSelectionDragging || _menuRepositionQueued) return;
        _menuRepositionQueued = true;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _menuRepositionQueued = false;
            if (!AppLifetime.IsShuttingDown && (HasPdfSelection || HasActivePdfHighlightEdit) && !_pdfSelectionDragging)
                UpdatePdfSelectionMenuPosition();
        });
    }

    private void UpdatePdfSelectionMenuPosition()
    {
        if (PdfSelectionMenu == null || (!HasPdfSelection && !HasActivePdfHighlightEdit) || _pdfSelectionDragging ||
            _pdfTextMap is not { } map || _pdfCurrentRect.IsEmpty ||
            CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0 || Width <= 0 || Height <= 0)
        {
            if (PdfSelectionMenu != null) PdfSelectionMenu.IsVisible = false;
            return;
        }

        (float Left, float Top, float Right, float Bottom)? boundsPx;
        if (HasPdfSelection)
        {
            boundsPx = PdfSelectionGeometry.GetSelectionScreenBounds(map, _pdfSelectionStart, _pdfSelectionEnd,
                CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height);
        }
        else
        {
            var boxes = PdfSelectionGeometry.ResolveHighlightBoxes(_activeEditHighlight!, map);
            boundsPx = PdfSelectionGeometry.GetBoxesScreenBounds(boxes, map.Width, map.Height,
                CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height);
        }
        if (boundsPx == null)
        {
            PdfSelectionMenu.IsVisible = false;
            return;
        }

        _lastMenuAnchorPx = boundsPx.Value;
        var scale = Math.Max(0.5f, DipToPixelScale());
        var selLeft = boundsPx.Value.Left / scale;
        var selTop = boundsPx.Value.Top / scale;
        var selRight = boundsPx.Value.Right / scale;
        var selBottom = boundsPx.Value.Bottom / scale;

        var menuW = PdfSelectionMenu.Width > 0 ? PdfSelectionMenu.Width : 340;
        var menuH = PdfSelectionMenu.Height > 0 ? PdfSelectionMenu.Height : 48;
#if ANDROID
        var safeLeft = _safeInsets.Left;
        var safeTop = _safeInsets.Top;
        var safeRight = _safeInsets.Right;
        var safeBottom = _safeInsets.Bottom;
#else
        double safeLeft = 0, safeTop = 0, safeRight = 0, safeBottom = 0;
#endif
        var (x, y) = PdfSelectionGeometry.ComputeMenuPosition(
            selLeft, selTop, selRight, selBottom,
            Width, Height, menuW, menuH,
            safeLeft, safeTop, safeRight, safeBottom);

        PdfSelectionMenu.TranslationX = x;
        PdfSelectionMenu.TranslationY = y;
        PdfSelectionMenu.IsVisible = true;
    }

    private (int Start, int Length, string Text)? PdfSelectedText() =>
        _pdfTextMap?.Selection(_pdfSelectionStart, _pdfSelectionEnd);

    private static bool NeedsPdfRecognition(PdfPageTextMap map) =>
        map.Text.Count(char.IsLetterOrDigit) < 40;

    private async Task CopyPdfSelectionAsync()
    {
        if (PdfSelectedText() is not { } selection) return;
        await Clipboard.Default.SetTextAsync(selection.Text);
        ClearPdfSelection();
        ShowPdfStatus("Texto copiado al portapapeles.", autoHideSeconds: 2);
    }

    private async Task SharePdfSelectionAsync()
    {
        if (PdfSelectedText() is not { } selection) return;
        try
        {
            await Share.Default.RequestAsync(new ShareTextRequest
            {
                Text = selection.Text,
                Title = "Compartir texto"
            });
            ClearPdfSelection();
            ShowPdfStatus("Hoja para compartir abierta.", autoHideSeconds: 2);
        }
        catch
        {
            await Clipboard.Default.SetTextAsync(selection.Text);
            ClearPdfSelection();
            await NebulaDialog.ShowAlertAsync(this, "Texto copiado",
                "No hay una aplicación disponible para compartir. El fragmento se copió al portapapeles.",
                "Cerrar", eyebrow: "COMPARTIR TEXTO", icon: "nebula_share.png");
        }
    }

    private async Task CommentPdfSelectionAsync()
    {
        if (PdfSelectedText() is not { } selection || _pdfTextMap is not { } map ||
            ViewModel?.CurrentBook is not { } book || selection.Length > 20000) return;
        var comment = await NebulaDialog.ShowPromptAsync(this, "Comentar fragmento",
            $"«{selection.Text[..Math.Min(120, selection.Text.Length)]}»",
            "Guardar", "Cancelar", placeholder: "Escribe tu nota o comentario…", maxLength: 4000,
            multiline: true, eyebrow: "COMENTARIO", icon: "nebula_comment.png",
            validate: value => string.IsNullOrWhiteSpace(value) ? "Escribe un comentario antes de guardar." : null);
        if (string.IsNullOrWhiteSpace(comment)) return;
        var words = map.InRange(selection.Start, selection.Length).ToArray();
        if (words.Length == 0) return;
        await _pdfDatabase!.SaveFragmentCommentAsync(new FragmentComment
        {
            BookId = book.Id, Format = book.Format, PageNumber = ViewModel.CurrentPageIndex + 1,
            TextOffset = selection.Start, Quote = selection.Text, AnchorText = selection.Text,
            Prefix = map.Text[Math.Max(0, selection.Start - 32)..selection.Start],
            Suffix = map.Text[(selection.Start + selection.Length)..Math.Min(map.Text.Length, selection.Start + selection.Length + 32)],
            Comment = comment.Trim(), PdfLeft = words.Min(word => word.Left),
            PdfBottom = words.Min(word => word.Bottom), PdfRight = words.Max(word => word.Right),
            PdfTop = words.Max(word => word.Top)
        });
        ClearPdfSelection();
        await RefreshPdfTextPageAsync();
    }

    private void UpdateHighlightPaletteVisuals(string activeColorKey, bool showRemove)
    {
        var normalized = HighlightColors.Normalize(activeColorKey);
        foreach (var (key, swatch) in _pdfColorSwatches)
        {
            var selected = string.Equals(key, normalized, StringComparison.Ordinal);
            swatch.Stroke = selected ? Colors.White : NebulaTheme.ControlBorder;
            swatch.StrokeThickness = selected ? 2.5 : 1.5;
        }
        if (_pdfRemoveHighlightButton != null)
            _pdfRemoveHighlightButton.IsVisible = showRemove;
    }

    private void TogglePdfHighlightPalette()
    {
        if (PdfSelectedText() is not { } selection || ViewModel == null) return;
        var pageNumber = ViewModel.CurrentPageIndex + 1;
        var existing = PdfSelectionGeometry.FindOverlappingHighlight(_pdfHighlights, pageNumber,
            selection.Start, selection.Length);
        UpdateHighlightPaletteVisuals(existing?.ColorKey ?? _lastHighlightColorKey, showRemove: existing != null);
        PdfHighlightPaletteRow.IsVisible = !PdfHighlightPaletteRow.IsVisible;
        UpdatePdfSelectionMenuPosition();
    }

    private async Task ApplyPdfHighlightColorAsync(string colorKey)
    {
        if (ViewModel?.CurrentBook is not { } book || _pdfDatabase == null) return;
        var normalized = HighlightColors.Normalize(colorKey);
        _lastHighlightColorKey = normalized;

        if (_activeEditHighlight is { } editing)
        {
            editing.ColorKey = normalized;
            editing.UpdatedAtUtc = DateTime.UtcNow;
            await _pdfDatabase.SaveTextHighlightAsync(editing);
#if WINDOWS
            _windowsOverlayRevision++;
#endif
            ClearPdfSelection();
            ShowPdfStatus($"Resaltado en {HighlightColors.Get(normalized).Label.ToLowerInvariant()}.", autoHideSeconds: 2);
            InvalidateCanvasSurface();
#if WINDOWS
            SyncWindowsPdfOverlay(force: true);
#endif
            return;
        }

        if (PdfSelectedText() is not { } selection || _pdfTextMap is not { } map || selection.Length > 20000) return;
        var pageNumber = ViewModel.CurrentPageIndex + 1;
        var existing = PdfSelectionGeometry.FindOverlappingHighlight(_pdfHighlights, pageNumber,
            selection.Start, selection.Length);
        if (existing != null)
        {
            existing.ColorKey = normalized;
            existing.UpdatedAtUtc = DateTime.UtcNow;
            await _pdfDatabase.SaveTextHighlightAsync(existing);
#if WINDOWS
            _windowsOverlayRevision++;
#endif
            ClearPdfSelection();
            ShowPdfStatus($"Resaltado actualizado a {HighlightColors.Get(normalized).Label.ToLowerInvariant()}.", autoHideSeconds: 2);
            InvalidateCanvasSurface();
#if WINDOWS
            SyncWindowsPdfOverlay(force: true);
#endif
            return;
        }

        var boxes = PdfSelectionGeometry.MergeLineBoxes(map.InRange(selection.Start, selection.Length));
        if (boxes.Count == 0) return;
        var created = new TextHighlight
        {
            BookId = book.Id,
            Format = book.Format,
            PageNumber = pageNumber,
            TextOffset = selection.Start,
            Quote = selection.Text,
            AnchorText = selection.Text,
            Prefix = map.Text[Math.Max(0, selection.Start - 48)..selection.Start],
            Suffix = map.Text[(selection.Start + selection.Length)..Math.Min(map.Text.Length, selection.Start + selection.Length + 48)],
            ColorKey = normalized,
            PdfRectsJson = HighlightColors.SerializePdfRects(boxes),
            PdfLeft = boxes.Min(b => b.Left),
            PdfBottom = boxes.Min(b => b.Bottom),
            PdfRight = boxes.Max(b => b.Right),
            PdfTop = boxes.Max(b => b.Top)
        };
        await _pdfDatabase.SaveTextHighlightAsync(created);
        _pdfHighlights = [.. _pdfHighlights, created];
#if WINDOWS
        _windowsOverlayRevision++;
#endif
        ClearPdfSelection();
        ShowPdfStatus("Fragmento resaltado.", autoHideSeconds: 2);
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfOverlay(force: true);
#endif
    }

    private async Task RemoveActivePdfHighlightAsync()
    {
        if (ViewModel?.CurrentBook is not { } book || _pdfDatabase == null) return;
        TextHighlight? target = _activeEditHighlight;
        if (target == null && PdfSelectedText() is { } selection)
            target = PdfSelectionGeometry.FindOverlappingHighlight(_pdfHighlights,
                ViewModel.CurrentPageIndex + 1, selection.Start, selection.Length);
        if (target == null) return;

        await _pdfDatabase.DeleteTextHighlightAsync(book.Id, target.Id);
        _pdfHighlights = _pdfHighlights.Where(h => h.Id != target.Id).ToList();
#if WINDOWS
        _windowsOverlayRevision++;
#endif
        ClearPdfSelection();
        ShowPdfStatus("Resaltado eliminado.", autoHideSeconds: 2);
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfOverlay(force: true);
#endif
    }

    private async Task OpenPdfHighlightAsync(TextHighlight highlight)
    {
        await NavigatePdfPageAsync(highlight.PageNumber);
        var loaded = _pdfHighlights.FirstOrDefault(h => h.Id == highlight.Id) ?? highlight;
        _activeEditHighlight = loaded;
        PdfSelectionButtons.IsVisible = false;
        UpdateHighlightPaletteVisuals(loaded.ColorKey, showRemove: true);
        PdfHighlightPaletteRow.IsVisible = true;
        PdfSelectionMenu.IsVisible = true;
        UpdatePdfSelectionMenuPosition();
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfOverlay(force: true);
#endif
    }

    internal bool TryActivatePdfLinkAtDip(double dipX, double dipY)
    {
        if (ViewModel?.CurrentBook?.Format != BookFormat.Pdf || ViewModel.IsReadingLocked ||
            IsPdfDrawingMode || _pdfLinks.Count == 0 || _pdfTextMap is not { Width: > 0, Height: > 0 } map ||
            _pdfCurrentRect.IsEmpty || CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0)
            return false;

        var scale = DipToPixelScale();
        var pdfPt = PdfSelectionGeometry.ScreenToPdf((float)(dipX * scale), (float)(dipY * scale),
            CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
            _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
            map.Width, map.Height);

        var link = DocumentLinkHelper.HitTest(_pdfLinks, pdfPt.PdfX, pdfPt.PdfY, tolerancePt: 4.5);
        if (link == null) return false;

        if (link.Kind == PdfLinkKind.InternalPage && link.TargetPageNumber is { } targetPage)
        {
            var fromPage = ViewModel.CurrentPageIndex + 1;
            _ = ActivateInternalPdfLinkAsync(targetPage, fromPage);
            return true;
        }

        if (link.Kind == PdfLinkKind.WebUrl && !string.IsNullOrWhiteSpace(link.Url))
        {
            _ = NebulaDialog.OpenExternalWebLinkAsync(this, link.Url);
            return true;
        }

        return false;
    }

    private async Task ActivateInternalPdfLinkAsync(int targetPage, int fromPage)
    {
        if (ViewModel == null) return;
        await NavigatePdfPageAsync(targetPage);
        if (targetPage != fromPage)
            ShowPdfStatus($"Enlace → página {targetPage} (desde pág. {fromPage})", autoHideSeconds: 3);
    }

    private void DrawPdfTextOverlays(SKCanvas canvas, int pageIndex, SKRect destination)
    {
        if (ViewModel?.SupportsVisualAnnotations != true) return;
        DrawPdfPageStrokes(canvas, pageIndex, destination);
        if (pageIndex == ViewModel.CurrentPageIndex)
        {
            var rectChanged = _pdfCurrentRect != destination;
            _pdfCurrentRect = destination;
#if WINDOWS
            if (rectChanged) ScheduleWindowsPdfOverlaySync();
#endif
        }
        if (_pdfTextMap is not { } map || pageIndex != ViewModel.CurrentPageIndex ||
            map.Width <= 0 || map.Height <= 0) return;

#if !WINDOWS
        var pageNumber = pageIndex + 1;
        foreach (var link in _pdfLinks)
            DrawPdfLinkUnderline(canvas, map, destination, link);
        foreach (var highlight in _pdfHighlights)
        {
            if (highlight.PageNumber != pageNumber) continue;
            var colorOpt = HighlightColors.Get(highlight.ColorKey);
            var skColor = new SKColor(colorOpt.R, colorOpt.G, colorOpt.B, colorOpt.PdfAlpha);
            foreach (var box in PdfSelectionGeometry.ResolveHighlightBoxes(highlight, map))
                DrawPdfBox(canvas, map, destination, box.Left, box.Bottom, box.Right, box.Top, skColor);
        }
        foreach (var note in _pdfComments)
        {
            var located = FragmentCommentAnchor.LocateRange(map.Text, note.TextOffset, note.AnchorText, note.Prefix, note.Suffix);
            if (located is { Length: > 0 })
                DrawCommentRange(canvas, map, destination, located.Value.Offset, located.Value.Length);
            else if (note.PdfRight > note.PdfLeft && note.PdfTop > note.PdfBottom)
                DrawCommentBox(canvas, map, destination, note.PdfLeft, note.PdfBottom, note.PdfRight, note.PdfTop);
        }
        if (_pdfSearchHit is { } hit && hit.UnitIndex == pageIndex)
            DrawSearchRange(canvas, map, destination, hit.TextOffset, hit.Length);
#endif
        if (PdfSelectedText() is { } selection)
        {
#if !WINDOWS
            DrawMappedRange(canvas, map, destination, selection.Start, selection.Length,
                new SKColor(76, 150, 255, 110));
            var first = map.Words[Math.Min(_pdfSelectionStart, _pdfSelectionEnd)];
            var last = map.Words[Math.Max(_pdfSelectionStart, _pdfSelectionEnd)];
            DrawSelectionHandle(canvas, map, destination, first.Left, first.Bottom, first.Top);
            DrawSelectionHandle(canvas, map, destination, last.Right, last.Bottom, last.Top);
#endif
            if (!_pdfSelectionDragging)
            {
                var boundsPx = PdfSelectionGeometry.GetSelectionScreenBounds(map, _pdfSelectionStart, _pdfSelectionEnd,
                    CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                    destination.Left, destination.Top, destination.Width, destination.Height);
                if (boundsPx != null &&
                    (Math.Abs(boundsPx.Value.Left - _lastMenuAnchorPx.Left) > 1f ||
                     Math.Abs(boundsPx.Value.Top - _lastMenuAnchorPx.Top) > 1f ||
                     Math.Abs(boundsPx.Value.Right - _lastMenuAnchorPx.Right) > 1f ||
                     Math.Abs(boundsPx.Value.Bottom - _lastMenuAnchorPx.Bottom) > 1f))
                {
                    SchedulePdfSelectionMenuReposition();
                }
            }
        }
        else if (_activeEditHighlight is { } activeHl)
        {
            var boxes = PdfSelectionGeometry.ResolveHighlightBoxes(activeHl, map);
            var boundsPx = PdfSelectionGeometry.GetBoxesScreenBounds(boxes, map.Width, map.Height,
                CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                destination.Left, destination.Top, destination.Width, destination.Height);
            if (boundsPx != null &&
                (Math.Abs(boundsPx.Value.Left - _lastMenuAnchorPx.Left) > 1f ||
                 Math.Abs(boundsPx.Value.Top - _lastMenuAnchorPx.Top) > 1f ||
                 Math.Abs(boundsPx.Value.Right - _lastMenuAnchorPx.Right) > 1f ||
                 Math.Abs(boundsPx.Value.Bottom - _lastMenuAnchorPx.Bottom) > 1f))
            {
                SchedulePdfSelectionMenuReposition();
            }
        }
    }

#if WINDOWS
    private void ScheduleWindowsPdfOverlaySync()
    {
        if (_windowsOverlaySyncQueued || AppLifetime.IsShuttingDown) return;
        _windowsOverlaySyncQueued = true;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _windowsOverlaySyncQueued = false;
            if (!AppLifetime.IsShuttingDown)
                SyncWindowsPdfOverlay(force: false);
        });
    }

    private void SyncWindowsPdfOverlay(bool force)
    {
        if (PdfOverlayHost == null) return;
        var vm = ViewModel;
        if (vm?.SupportsVisualAnnotations != true || _pdfCurrentRect.IsEmpty ||
            CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0)
        {
            if (PdfOverlayHost.IsVisible || PdfOverlayHost.Children.Count > 0)
            {
                PdfOverlayHost.Children.Clear();
                PdfOverlayHost.IsVisible = false;
                _lastWindowsOverlayKey = null;
            }
            return;
        }

        var pageIndex = vm.CurrentPageIndex;
        var pageNumber = pageIndex + 1;
        var map = _pdfTextMap;
        var hasPageHighlights = _pdfHighlights.Any(h => h.PageNumber == pageNumber);
        var hasComments = _pdfComments.Length > 0;
        var hasLinks = _pdfLinks.Count > 0;
        var hasSearchHit = _pdfSearchHit is { } hitCheck && hitCheck.UnitIndex == pageIndex;
        var hasOcr = _ocrHighlight?.PageNumber == pageNumber && _ocrHighlightPageWidth > 0 && _ocrHighlightPageHeight > 0;
        var selection = PdfSelectedText();

        if (!hasPageHighlights && !hasComments && !hasLinks && !hasSearchHit && !hasOcr && selection == null)
        {
            if (PdfOverlayHost.IsVisible || PdfOverlayHost.Children.Count > 0)
            {
                PdfOverlayHost.Children.Clear();
                PdfOverlayHost.IsVisible = false;
                _lastWindowsOverlayKey = null;
            }
            return;
        }

        var key = FormattableString.Invariant(
            $"{pageIndex}|{_pdfCurrentRect.Left:F1},{_pdfCurrentRect.Top:F1},{_pdfCurrentRect.Width:F1},{_pdfCurrentRect.Height:F1}|{_zoom:F3}|{_panX:F1},{_panY:F1}|{CanvasPixelWidth:F0}x{CanvasPixelHeight:F0}|{_pdfSelectionStart}..{_pdfSelectionEnd}|{_windowsOverlayRevision}|{_pdfComments.Length}|{_pdfLinks.Count}|{_pdfSearchHit?.UnitIndex}:{_pdfSearchHit?.TextOffset}:{_pdfSearchHit?.Length}|{_ocrHighlight?.PageNumber}:{_ocrHighlightOffset}:{_ocrHighlightLength}");
        if (!force && key == _lastWindowsOverlayKey) return;
        _lastWindowsOverlayKey = key;

        var scale = Math.Max(0.5f, DipToPixelScale());
        PdfOverlayHost.Children.Clear();

        void AddPdfBoxDip(double pageW, double pageH, double left, double bottom, double right, double top,
            Color fillColor, Color? borderColor = null)
        {
            var topLeft = PdfSelectionGeometry.PdfToScreen(left, top,
                CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
                pageW, pageH);
            var bottomRight = PdfSelectionGeometry.PdfToScreen(right, bottom,
                CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
                pageW, pageH);

            var x = Math.Min(topLeft.ScreenX, bottomRight.ScreenX) / scale;
            var y = Math.Min(topLeft.ScreenY, bottomRight.ScreenY) / scale;
            var w = Math.Max(1.0, Math.Abs(bottomRight.ScreenX - topLeft.ScreenX) / scale);
            var h = Math.Max(1.0, Math.Abs(bottomRight.ScreenY - topLeft.ScreenY) / scale);

            View rectView = borderColor != null
                ? new Border
                {
                    BackgroundColor = fillColor,
                    Stroke = borderColor,
                    StrokeThickness = 2,
                    Padding = 0,
                    InputTransparent = true
                }
                : new BoxView
                {
                    Color = fillColor,
                    CornerRadius = 2,
                    InputTransparent = true
                };
            AbsoluteLayout.SetLayoutBounds(rectView, new Rect(x, y, w, h));
            AbsoluteLayout.SetLayoutFlags(rectView, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.None);
            PdfOverlayHost.Children.Add(rectView);
        }

        void AddMappedRangeDip(PdfPageTextMap textMap, int start, int length, Color color)
        {
            foreach (var box in PdfSelectionGeometry.MergeLineBoxes(textMap.InRange(start, length)))
                AddPdfBoxDip(textMap.Width, textMap.Height, box.Left, box.Bottom, box.Right, box.Top, color);
        }

        void AddHandleDip(PdfPageTextMap textMap, double pdfX, double pdfBottom, double pdfTop)
        {
            var topPt = PdfSelectionGeometry.PdfToScreen(pdfX, pdfTop,
                CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
                textMap.Width, textMap.Height);
            var botPt = PdfSelectionGeometry.PdfToScreen(pdfX, pdfBottom,
                CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
                textMap.Width, textMap.Height);

            var hx = topPt.ScreenX / scale;
            var hyTop = Math.Min(topPt.ScreenY, botPt.ScreenY) / scale;
            var hyBot = Math.Max(topPt.ScreenY, botPt.ScreenY) / scale;
            const double radius = 7.5;
            var dropY = hyBot + radius * 1.05;

            var handleBlue = Color.FromArgb("#FF3C7AE6");
            var stem = new BoxView
            {
                Color = handleBlue,
                InputTransparent = true
            };
            AbsoluteLayout.SetLayoutBounds(stem, new Rect(hx - 1.0, hyTop, 2.0, Math.Max(2.0, dropY - hyTop)));
            AbsoluteLayout.SetLayoutFlags(stem, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.None);
            PdfOverlayHost.Children.Add(stem);

            var knob = new Border
            {
                BackgroundColor = handleBlue,
                Stroke = Colors.White,
                StrokeThickness = 1.6,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.Ellipse(),
                Padding = 0,
                InputTransparent = true
            };
            AbsoluteLayout.SetLayoutBounds(knob, new Rect(hx - radius, dropY - radius, radius * 2.0, radius * 2.0));
            AbsoluteLayout.SetLayoutFlags(knob, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.None);
            PdfOverlayHost.Children.Add(knob);
        }

        if (hasOcr && _ocrHighlight != null)
        {
            var ocrBox = PdfOcrPageComposer.BoundsForRange(_ocrHighlight, _ocrHighlightOffset, _ocrHighlightLength);
            if (ocrBox != null)
            {
                AddPdfBoxDip(_ocrHighlightPageWidth, _ocrHighlightPageHeight,
                    ocrBox.Value.Left, ocrBox.Value.Bottom, ocrBox.Value.Right, ocrBox.Value.Top,
                    Color.FromArgb("#58FFD443"), Color.FromArgb("#DCFFC628"));
            }
        }

        if (map is { Width: > 0, Height: > 0 })
        {
            foreach (var link in _pdfLinks)
            {
                var startPt = PdfSelectionGeometry.PdfToScreen(link.Left, link.Bottom,
                    CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                    _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
                    map.Width, map.Height);
                var endPt = PdfSelectionGeometry.PdfToScreen(link.Right, link.Bottom,
                    CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                    _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
                    map.Width, map.Height);
                var ux = Math.Min(startPt.ScreenX, endPt.ScreenX) / scale;
                var uy = Math.Max(startPt.ScreenY, endPt.ScreenY) / scale - 1.0;
                var uw = Math.Max(2.0, Math.Abs(endPt.ScreenX - startPt.ScreenX) / scale);
                var lineColor = link.Kind == PdfLinkKind.WebUrl
                    ? Color.FromArgb("#9960A5FA")
                    : Color.FromArgb("#99C084FC");
                var underline = new BoxView { Color = lineColor, InputTransparent = true };
                AbsoluteLayout.SetLayoutBounds(underline, new Rect(ux, uy, uw, 1.5));
                AbsoluteLayout.SetLayoutFlags(underline, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.None);
                PdfOverlayHost.Children.Add(underline);
            }
            foreach (var highlight in _pdfHighlights)
            {
                if (highlight.PageNumber != pageNumber) continue;
                var fill = Color.FromArgb(HighlightColors.GetArgbHex(highlight.ColorKey));
                foreach (var box in PdfSelectionGeometry.ResolveHighlightBoxes(highlight, map))
                    AddPdfBoxDip(map.Width, map.Height, box.Left, box.Bottom, box.Right, box.Top, fill);
            }
            void AddCommentBoxDip(double left, double bottom, double right, double top)
            {
                AddPdfBoxDip(map.Width, map.Height, left, bottom, right, top, Color.FromArgb("#34AA5FE6"));
                var topLeft = PdfSelectionGeometry.PdfToScreen(left, bottom,
                    CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                    _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
                    map.Width, map.Height);
                var bottomRight = PdfSelectionGeometry.PdfToScreen(right, bottom,
                    CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
                    _pdfCurrentRect.Left, _pdfCurrentRect.Top, _pdfCurrentRect.Width, _pdfCurrentRect.Height,
                    map.Width, map.Height);
                var ux = Math.Min(topLeft.ScreenX, bottomRight.ScreenX) / scale;
                var uy = Math.Max(topLeft.ScreenY, bottomRight.ScreenY) / scale - 1.5;
                var uw = Math.Max(2.0, Math.Abs(bottomRight.ScreenX - topLeft.ScreenX) / scale);
                var underline = new BoxView { Color = Color.FromArgb("#C8A855F7"), InputTransparent = true };
                AbsoluteLayout.SetLayoutBounds(underline, new Rect(ux, uy, uw, 2.0));
                AbsoluteLayout.SetLayoutFlags(underline, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.None);
                PdfOverlayHost.Children.Add(underline);
            }
            foreach (var note in _pdfComments)
            {
                var located = FragmentCommentAnchor.LocateRange(map.Text, note.TextOffset, note.AnchorText, note.Prefix, note.Suffix);
                if (located is { Length: > 0 })
                {
                    foreach (var box in PdfSelectionGeometry.MergeLineBoxes(map.InRange(located.Value.Offset, located.Value.Length)))
                        AddCommentBoxDip(box.Left, box.Bottom, box.Right, box.Top);
                }
                else if (note.PdfRight > note.PdfLeft && note.PdfTop > note.PdfBottom)
                    AddCommentBoxDip(note.PdfLeft, note.PdfBottom, note.PdfRight, note.PdfTop);
            }
            if (_pdfSearchHit is { } hit && hit.UnitIndex == pageIndex)
            {
                foreach (var box in PdfSelectionGeometry.MergeLineBoxes(map.InRange(hit.TextOffset, hit.Length)))
                    AddPdfBoxDip(map.Width, map.Height, box.Left, box.Bottom, box.Right, box.Top,
                        Color.FromArgb("#78FFCC2A"), Color.FromArgb("#E0F59E0B"));
            }
            if (selection is { } sel)
            {
                AddMappedRangeDip(map, sel.Start, sel.Length, Color.FromArgb("#6E4C96FF"));
                var first = map.Words[Math.Min(_pdfSelectionStart, _pdfSelectionEnd)];
                var last = map.Words[Math.Max(_pdfSelectionStart, _pdfSelectionEnd)];
                AddHandleDip(map, first.Left, first.Bottom, first.Top);
                AddHandleDip(map, last.Right, last.Bottom, last.Top);
            }
        }

        PdfOverlayHost.IsVisible = PdfOverlayHost.Children.Count > 0;
    }
#else
    private void DrawSelectionHandle(SKCanvas canvas, PdfPageTextMap map, SKRect destination,
        double pdfX, double pdfBottom, double pdfTop)
    {
        var invZoom = 1f / Math.Max(1f, _zoom);
        var scale = DipToPixelScale();
        var x = destination.Left + (float)(pdfX / map.Width * destination.Width);
        var yTop = destination.Top + (float)((map.Height - pdfTop) / map.Height * destination.Height);
        var yBottom = destination.Top + (float)((map.Height - pdfBottom) / map.Height * destination.Height);
        var radius = 7.5f * scale * invZoom;
        var dropY = yBottom + radius * 1.05f;

        using var stem = new SKPaint
        {
            Color = new SKColor(60, 122, 230),
            StrokeWidth = 2f * scale * invZoom,
            IsAntialias = true
        };
        canvas.DrawLine(x, yTop, x, dropY, stem);

        using var fill = new SKPaint { Color = new SKColor(60, 122, 230), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var border = new SKPaint
        {
            Color = SKColors.White,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.6f * scale * invZoom,
            IsAntialias = true
        };
        canvas.DrawCircle(x, dropY, radius, fill);
        canvas.DrawCircle(x, dropY, radius, border);
    }

    private static void DrawMappedRange(SKCanvas canvas, PdfPageTextMap map, SKRect destination,
        int start, int length, SKColor color)
    {
        foreach (var box in PdfSelectionGeometry.MergeLineBoxes(map.InRange(start, length)))
            DrawPdfBox(canvas, map, destination, box.Left, box.Bottom, box.Right, box.Top, color);
    }

    private static void DrawPdfBox(SKCanvas canvas, PdfPageTextMap map, SKRect dest,
        double left, double bottom, double right, double top, SKColor color)
    {
        var box = new SKRect(dest.Left + (float)(left / map.Width * dest.Width),
            dest.Top + (float)((map.Height - top) / map.Height * dest.Height),
            dest.Left + (float)(right / map.Width * dest.Width),
            dest.Top + (float)((map.Height - bottom) / map.Height * dest.Height));
        using var paint = new SKPaint { Color = color, Style = SKPaintStyle.Fill };
        canvas.DrawRect(box, paint);
    }

    private void DrawCommentRange(SKCanvas canvas, PdfPageTextMap map, SKRect destination, int start, int length)
    {
        foreach (var box in PdfSelectionGeometry.MergeLineBoxes(map.InRange(start, length)))
            DrawCommentBox(canvas, map, destination, box.Left, box.Bottom, box.Right, box.Top);
    }

    private void DrawPdfLinkUnderline(SKCanvas canvas, PdfPageTextMap map, SKRect dest, PdfDocumentLink link)
    {
        var left = dest.Left + (float)(link.Left / map.Width * dest.Width);
        var right = dest.Left + (float)(link.Right / map.Width * dest.Width);
        var bottom = dest.Top + (float)((map.Height - link.Bottom) / map.Height * dest.Height);
        using var paint = new SKPaint
        {
            Color = link.Kind == PdfLinkKind.WebUrl
                ? new SKColor(96, 165, 250, 155)
                : new SKColor(192, 132, 252, 150),
            StrokeWidth = Math.Max(1.2f, 1.5f * DipToPixelScale() / Math.Max(1f, _zoom)),
            IsAntialias = true
        };
        canvas.DrawLine(left, bottom, right, bottom, paint);
    }

    private void DrawCommentBox(SKCanvas canvas, PdfPageTextMap map, SKRect dest,
        double left, double bottom, double right, double top)
    {
        var rect = new SKRect(dest.Left + (float)(left / map.Width * dest.Width),
            dest.Top + (float)((map.Height - top) / map.Height * dest.Height),
            dest.Left + (float)(right / map.Width * dest.Width),
            dest.Top + (float)((map.Height - bottom) / map.Height * dest.Height));
        using var fill = new SKPaint { Color = new SKColor(170, 95, 230, 52), Style = SKPaintStyle.Fill };
        canvas.DrawRect(rect, fill);
        using var underline = new SKPaint
        {
            Color = new SKColor(168, 85, 247, 200),
            StrokeWidth = Math.Max(1.5f, 2f * DipToPixelScale() / Math.Max(1f, _zoom)),
            IsAntialias = true
        };
        canvas.DrawLine(rect.Left, rect.Bottom, rect.Right, rect.Bottom, underline);
    }

    private void DrawSearchRange(SKCanvas canvas, PdfPageTextMap map, SKRect dest, int start, int length)
    {
        var strokeW = Math.Max(1.2f, 1.6f * DipToPixelScale() / Math.Max(1f, _zoom));
        using var fill = new SKPaint { Color = new SKColor(255, 204, 42, 120), Style = SKPaintStyle.Fill };
        using var border = new SKPaint
        {
            Color = new SKColor(245, 158, 11, 224),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeW,
            IsAntialias = true
        };
        foreach (var box in PdfSelectionGeometry.MergeLineBoxes(map.InRange(start, length)))
        {
            var rect = new SKRect(dest.Left + (float)(box.Left / map.Width * dest.Width),
                dest.Top + (float)((map.Height - box.Top) / map.Height * dest.Height),
                dest.Left + (float)(box.Right / map.Width * dest.Width),
                dest.Top + (float)((map.Height - box.Bottom) / map.Height * dest.Height));
            canvas.DrawRect(rect, fill);
            canvas.DrawRect(rect, border);
        }
    }
#endif

    private void StopPdfTextActivities()
    {
        _pdfTextGeneration++;
        _pdfOcrCancellation?.Cancel();
        _pdfStatusHideCts?.Cancel();
        _pdfStatusHideCts?.Dispose();
        _pdfStatusHideCts = null;
        _pdfTransientStatusMessage = null;
        _pdfSearchPanel?.Hide();
        _pdfNotesPanel?.Hide();
        PdfSearchHost.IsVisible = false;
        PdfNotesHost.IsVisible = false;
        ClearPdfSelection();
        UpdatePdfOcrControls();
#if WINDOWS
        SyncWindowsPdfOverlay(force: true);
#endif
    }
}
