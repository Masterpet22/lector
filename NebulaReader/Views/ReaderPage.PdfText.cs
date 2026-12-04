using NebulaReader.Models;
using NebulaReader.Services;
using SkiaSharp;

namespace NebulaReader.Views;

public partial class ReaderPage
{
    private ILibraryDatabase? _pdfDatabase;
    private PdfOcrService? _pdfOcr;
    private readonly PdfOcrCache _pdfOcrCache = new(Path.Combine(FileSystem.CacheDirectory, "pdf_ocr"));
    private DocumentSearchPanel? _pdfSearchPanel;
    private ReaderNotesPanel? _pdfNotesPanel;
    private Label? _pdfTextStatus;
    private Button? _pdfSelectButton;
    private Button? _pdfRecognizeButton;
    private Button? _pdfCopyButton;
    private Button? _pdfShareButton;
    private Button? _pdfCommentButton;
    private Button? _pdfCancelOcrButton;
    private PdfPageTextMap? _pdfTextMap;
    private bool _pdfHasCachedRecognition;
    private FragmentComment[] _pdfComments = [];
    private DocumentSearchHit? _pdfSearchHit;
    private SKRect _pdfCurrentRect;
    private bool _pdfSelectionMode;
    private int _pdfSelectionStart = -1;
    private int _pdfSelectionEnd = -1;
    private int _pdfTextGeneration;
    private string? _pdfDocumentHash;
    private string? _pdfHashBookId;
    private CancellationTokenSource? _pdfOcrCancellation;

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
                PdfSearchHost.IsVisible = _pdfSearchPanel.IsVisible;
        };
        _pdfNotesPanel = new ReaderNotesPanel(database, this, () => ViewModel?.CurrentBook?.Id,
            async () => ViewModel?.CurrentBook is { } book
                ? (await database.GetBookmarkedPagesAsync(book.Id))
                    .Select(page => new ReaderNoteBookmark($"Página {page}", null, page, 0, 0)).ToArray()
                : [],
            async bookmark => await NavigatePdfPageAsync(bookmark.PageNumber),
            OpenPdfCommentAsync, note => $"Página {note.PageNumber}");
        PdfNotesHost.Add(_pdfNotesPanel);
        _pdfNotesPanel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(VisualElement.IsVisible))
            {
                PdfNotesHost.IsVisible = _pdfNotesPanel.IsVisible;
                if (!_pdfNotesPanel.IsVisible) _ = RefreshPdfTextPageAsync();
            }
        };

        Button Add(string text, EventHandler action)
        {
            var button = new Button { Text = text, FontSize = 12, Padding = new Thickness(9, 4),
                MinimumWidthRequest = 40, HeightRequest = 40 };
            button.Clicked += action;
            PdfTextButtons.Children.Add(button);
            return button;
        }
        Add("Buscar", (_, _) => { _pdfSearchPanel.Show(); PdfSearchHost.IsVisible = true; });
        _pdfSelectButton = Add("Seleccionar", (_, _) => TogglePdfSelectionMode());
        _pdfRecognizeButton = Add("Reconocer texto", async (_, _) => await RecognizePdfAsync(false));
        Add("OCR documento", async (_, _) => await RecognizePdfAsync(true));
        _pdfCancelOcrButton = Add("Cancelar OCR", (_, _) => _pdfOcrCancellation?.Cancel());
        Add("Notas", async (_, _) => { PdfNotesHost.IsVisible = true; await _pdfNotesPanel.ShowAsync(true); });
        _pdfCopyButton = Add("Copiar", async (_, _) => await CopyPdfSelectionAsync());
        _pdfShareButton = Add("Compartir", async (_, _) => await SharePdfSelectionAsync());
        _pdfCommentButton = Add("Comentar", async (_, _) => await CommentPdfSelectionAsync());
        Add("Cerrar", (_, _) => { ExitPdfSelectionMode(); PdfTextToolbar.IsVisible = false; });
        _pdfTextStatus = new Label { TextColor = Colors.White, FontSize = 12, IsVisible = false,
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(12, 0, 12, 190), BackgroundColor = Color.FromArgb("#211E2A") };
        ((Grid)Content).Add(_pdfTextStatus);
        UpdatePdfTextButtons();
    }

    private void OnPdfTextToolsClicked(object? sender, EventArgs e)
    {
        if (ViewModel?.CurrentBook?.Format != BookFormat.Pdf) return;
        ViewModel.IsReadingOptionsVisible = false;
        PdfTextToolbar.IsVisible = true;
        _ = RefreshPdfTextPageAsync();
        UpdatePdfTextButtons();
    }

    private async Task RefreshPdfTextPageAsync()
    {
        var generation = ++_pdfTextGeneration;
        if (ViewModel?.CurrentBook is not { Format: BookFormat.Pdf } book)
        {
            _pdfTextMap = null;
            _pdfComments = [];
            PdfTextToolbar.IsVisible = false;
            InvalidateCanvasSurface();
            return;
        }
        var pageNumber = ViewModel.CurrentPageIndex + 1;
        _pdfTextMap = null;
        _pdfHasCachedRecognition = false;
        _pdfComments = [];
        _pdfSelectionStart = _pdfSelectionEnd = -1;
        UpdatePdfTextButtons();
        try
        {
            using var extractor = await PdfTextExtractor.OpenAsync(book.FilePath);
            var native = await Task.Run(() => extractor.ExtractTextMap(pageNumber));
            var map = native;
            var hasOcr = false;
            if (NeedsPdfRecognition(native))
            {
                var cached = await ReadPdfOcrAsync(book, pageNumber);
                if (cached != null)
                {
                    map = PdfPageTextMap.FromOcr(native.Width, native.Height, cached);
                    hasOcr = true;
                }
            }
            var comments = (await _pdfDatabase!.GetFragmentCommentsAsync(book.Id))
                .Where(note => note.Format == BookFormat.Pdf && note.PageNumber == pageNumber).ToArray();
            if (generation != _pdfTextGeneration || ViewModel?.CurrentBook?.Id != book.Id ||
                ViewModel.CurrentPageIndex + 1 != pageNumber) return;
            _pdfTextMap = map;
            _pdfHasCachedRecognition = hasOcr;
            _pdfComments = comments;
            UpdatePdfTextButtons();
            InvalidateCanvasSurface();
        }
        catch (Exception ex)
        {
            if (generation == _pdfTextGeneration && _pdfTextStatus != null)
            {
                _pdfTextStatus.Text = $"Texto PDF no disponible: {ex.Message}";
                _pdfTextStatus.IsVisible = PdfTextToolbar.IsVisible;
            }
        }
    }

    private async Task<string?> GetPdfHashAsync(BookItem book, CancellationToken ct = default)
    {
        if (_pdfHashBookId == book.Id) return _pdfDocumentHash;
#if ANDROID
        using var stream = book.FilePath.StartsWith("content://", StringComparison.OrdinalIgnoreCase)
            ? Android.App.Application.Context.ContentResolver?.OpenInputStream(Android.Net.Uri.Parse(book.FilePath)!)
                ?? throw new FileNotFoundException("No se pudo abrir el PDF.")
            : File.OpenRead(book.FilePath.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                ? new Uri(book.FilePath).LocalPath : book.FilePath);
#else
        using var stream = File.OpenRead(book.FilePath.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
            ? new Uri(book.FilePath).LocalPath : book.FilePath);
#endif
        var hash = await PdfOcrCache.FingerprintAsync(stream, ct);
        _pdfHashBookId = book.Id;
        _pdfDocumentHash = hash;
        return hash;
    }

    private async Task<PdfOcrResult?> ReadPdfOcrAsync(BookItem book, int pageNumber,
        CancellationToken ct = default)
    {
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
        if (ViewModel?.CurrentBook is not { Format: BookFormat.Pdf } book) return;
        using var extractor = await PdfTextExtractor.OpenAsync(book.FilePath, ct);
        await DocumentTextSearch.SearchAsync(extractor.PageCount,
            async (index, token) =>
            {
                var map = extractor.ExtractTextMap(index + 1);
                if (!NeedsPdfRecognition(map)) return map.Text;
                var cached = await ReadPdfOcrAsync(book, index + 1, token);
                return cached == null ? map.Text : PdfPageTextMap.FromOcr(map.Width, map.Height, cached).Text;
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
        if (_pdfOcrCancellation != null || ViewModel?.CurrentBook is not { Format: BookFormat.Pdf } book) return;
        var choice = await DisplayActionSheetAsync("Idioma del texto", "Cancelar", null,
            "Automático", "Español", "Inglés");
        var language = choice switch { "Automático" => "auto", "Español" => "es", "Inglés" => "en", _ => null };
        if (language == null) return;
        var cancellation = new CancellationTokenSource();
        _pdfOcrCancellation = cancellation;
        UpdatePdfTextButtons();
        var completed = 0;
        try
        {
            using var extractor = await PdfTextExtractor.OpenAsync(book.FilePath, cancellation.Token);
            using var renderer = await PdfBookSource.OpenAsync(book.FilePath, book.Title, cancellation.Token);
            var hash = await GetPdfHashAsync(book, cancellation.Token);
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
            ShowPdfStatus(completed == 0 ? "No se detectó texto nuevo; la página sigue visible."
                : $"OCR completado en {completed} página(s). Revisa el texto reconocido.");
        }
        catch (OperationCanceledException) { ShowPdfStatus($"OCR cancelado. {completed} página(s) procesada(s)."); }
        catch (Exception ex) { ShowPdfStatus($"OCR no disponible: {ex.Message}"); }
        finally
        {
            _pdfOcrCancellation = null;
            cancellation.Dispose();
            UpdatePdfTextButtons();
        }
    }

    private void ShowPdfStatus(string message)
    {
        if (_pdfTextStatus == null) return;
        _pdfTextStatus.Text = message;
        _pdfTextStatus.IsVisible = true;
    }

    private void TogglePdfSelectionMode()
    {
        if (_pdfTextMap?.Words.Count == 0) return;
        _pdfSelectionMode = !_pdfSelectionMode;
        if (!_pdfSelectionMode) _pdfSelectionStart = _pdfSelectionEnd = -1;
        UpdatePdfTextButtons();
        InvalidateCanvasSurface();
    }

    private void ExitPdfSelectionMode()
    {
        _pdfSelectionMode = false;
        _pdfSelectionStart = _pdfSelectionEnd = -1;
        UpdatePdfTextButtons();
        InvalidateCanvasSurface();
    }

    private void UpdatePdfTextButtons()
    {
        if (_pdfSelectButton == null) return;
        _pdfSelectButton.IsEnabled = _pdfTextMap?.Words.Count > 0;
        _pdfSelectButton.Text = _pdfSelectionMode ? "Terminar selección" : "Seleccionar";
        _pdfRecognizeButton!.IsVisible = _pdfTextMap != null && !_pdfHasCachedRecognition &&
            NeedsPdfRecognition(_pdfTextMap);
        _pdfCancelOcrButton!.IsVisible = _pdfOcrCancellation != null;
        var hasSelection = PdfSelectedText() != null;
        _pdfCopyButton!.IsVisible = hasSelection;
        _pdfShareButton!.IsVisible = hasSelection;
        _pdfCommentButton!.IsVisible = hasSelection;
    }

    private (int Start, int Length, string Text)? PdfSelectedText() =>
        _pdfTextMap?.Selection(_pdfSelectionStart, _pdfSelectionEnd);

    private static bool NeedsPdfRecognition(PdfPageTextMap map) =>
        map.Text.Count(char.IsLetterOrDigit) < 40;

    private async Task CopyPdfSelectionAsync()
    {
        if (PdfSelectedText() is { } selection)
            await Clipboard.Default.SetTextAsync(selection.Text);
    }

    private async Task SharePdfSelectionAsync()
    {
        if (PdfSelectedText() is { } selection)
            await Share.Default.RequestAsync(new ShareTextRequest { Text = selection.Text, Title = "Compartir texto" });
    }

    private async Task CommentPdfSelectionAsync()
    {
        if (PdfSelectedText() is not { } selection || _pdfTextMap is not { } map ||
            ViewModel?.CurrentBook is not { } book || selection.Length > 20000) return;
        var comment = await DisplayPromptAsync("Comentar fragmento",
            $"«{selection.Text[..Math.Min(120, selection.Text.Length)]}»",
            "Guardar", "Cancelar", maxLength: 4000);
        if (string.IsNullOrWhiteSpace(comment)) return;
        var words = map.InRange(selection.Start, selection.Length).ToArray();
        if (words.Length == 0) return;
        await _pdfDatabase!.SaveFragmentCommentAsync(new FragmentComment
        {
            BookId = book.Id, Format = BookFormat.Pdf, PageNumber = ViewModel.CurrentPageIndex + 1,
            TextOffset = selection.Start, Quote = selection.Text, AnchorText = selection.Text,
            Prefix = map.Text[Math.Max(0, selection.Start - 32)..selection.Start],
            Suffix = map.Text[(selection.Start + selection.Length)..Math.Min(map.Text.Length, selection.Start + selection.Length + 32)],
            Comment = comment.Trim(), PdfLeft = words.Min(word => word.Left),
            PdfBottom = words.Min(word => word.Bottom), PdfRight = words.Max(word => word.Right),
            PdfTop = words.Max(word => word.Top)
        });
        await RefreshPdfTextPageAsync();
    }

    private void DrawPdfTextOverlays(SKCanvas canvas, int pageIndex, SKRect destination)
    {
        if (ViewModel?.CurrentBook?.Format != BookFormat.Pdf) return;
        if (pageIndex == ViewModel.CurrentPageIndex) _pdfCurrentRect = destination;
        if (_pdfTextMap is not { } map || pageIndex != ViewModel.CurrentPageIndex ||
            map.Width <= 0 || map.Height <= 0) return;
        foreach (var note in _pdfComments)
        {
            var located = FragmentCommentAnchor.Locate(map.Text, note);
            if (located.HasValue && note.AnchorText.Length > 0)
                DrawMappedRange(canvas, map, destination, located.Value, note.AnchorText.Length,
                    new SKColor(170, 95, 230, 72));
            else if (note.PdfRight > note.PdfLeft && note.PdfTop > note.PdfBottom)
                DrawPdfBox(canvas, map, destination, note.PdfLeft, note.PdfBottom,
                    note.PdfRight, note.PdfTop, new SKColor(170, 95, 230, 72));
        }
        if (_pdfSearchHit is { } hit && hit.UnitIndex == pageIndex)
            DrawMappedRange(canvas, map, destination, hit.TextOffset, hit.Length,
                new SKColor(255, 204, 42, 130));
        if (PdfSelectedText() is { } selection)
        {
            DrawMappedRange(canvas, map, destination, selection.Start, selection.Length,
                new SKColor(76, 150, 255, 110));
            var first = map.Words[Math.Min(_pdfSelectionStart, _pdfSelectionEnd)];
            var last = map.Words[Math.Max(_pdfSelectionStart, _pdfSelectionEnd)];
            using var handle = new SKPaint { Color = new SKColor(60, 122, 230), IsAntialias = true };
            var radius = 7f / Math.Max(1, _zoom);
            canvas.DrawCircle(destination.Left + (float)(first.Left / map.Width * destination.Width),
                destination.Top + (float)((map.Height - first.Bottom) / map.Height * destination.Height),
                radius, handle);
            canvas.DrawCircle(destination.Left + (float)(last.Right / map.Width * destination.Width),
                destination.Top + (float)((map.Height - last.Bottom) / map.Height * destination.Height),
                radius, handle);
        }
    }

    private static void DrawMappedRange(SKCanvas canvas, PdfPageTextMap map, SKRect destination,
        int start, int length, SKColor color)
    {
        foreach (var word in map.InRange(start, length))
            DrawPdfBox(canvas, map, destination, word.Left, word.Bottom, word.Right, word.Top, color);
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

    private bool SelectPdfWordAt(float pixelX, float pixelY, bool extend)
    {
        if (!_pdfSelectionMode || _pdfTextMap is not { Words.Count: > 0 } map ||
            _pdfCurrentRect.IsEmpty || CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0) return false;
        var x = (pixelX - CanvasPixelWidth / 2f - _panX) / _zoom + CanvasPixelWidth / 2f;
        var y = (pixelY - CanvasPixelHeight / 2f - _panY) / _zoom + CanvasPixelHeight / 2f;
        var pdfX = (x - _pdfCurrentRect.Left) / _pdfCurrentRect.Width * map.Width;
        var pdfY = map.Height - (y - _pdfCurrentRect.Top) / _pdfCurrentRect.Height * map.Height;
        if (pdfX < -20 || pdfX > map.Width + 20 || pdfY < -20 || pdfY > map.Height + 20) return false;
        var wordIndex = map.ClosestWord(pdfX, pdfY);
        if (wordIndex < 0) return false;
        if (!extend)
        {
            var word = map.Words[wordIndex];
            var dx = Math.Max(Math.Max(word.Left - pdfX, 0), pdfX - word.Right) *
                _pdfCurrentRect.Width / map.Width * _zoom;
            var dy = Math.Max(Math.Max(word.Bottom - pdfY, 0), pdfY - word.Top) *
                _pdfCurrentRect.Height / map.Height * _zoom;
            if (dx * dx + dy * dy > 32 * 32) return false;
        }
        if (!extend && _pdfSelectionStart >= 0 && _pdfSelectionEnd >= 0)
        {
            var first = map.Words[Math.Min(_pdfSelectionStart, _pdfSelectionEnd)];
            var last = map.Words[Math.Max(_pdfSelectionStart, _pdfSelectionEnd)];
            var startPoint = PdfBoxPointToScreen(map, first.Left, first.Bottom);
            var endPoint = PdfBoxPointToScreen(map, last.Right, last.Bottom);
            var nearStart = Math.Abs(pixelX - startPoint.X) < 32 && Math.Abs(pixelY - startPoint.Y) < 32;
            var nearEnd = Math.Abs(pixelX - endPoint.X) < 32 && Math.Abs(pixelY - endPoint.Y) < 32;
            if (nearStart || nearEnd)
            {
                _pdfSelectionStart = nearStart ? Math.Max(_pdfSelectionStart, _pdfSelectionEnd)
                    : Math.Min(_pdfSelectionStart, _pdfSelectionEnd);
                extend = true;
            }
        }
        if (!extend || _pdfSelectionStart < 0) _pdfSelectionStart = wordIndex;
        _pdfSelectionEnd = wordIndex;
        UpdatePdfTextButtons();
        InvalidateCanvasSurface();
        return true;
    }

    private (float X, float Y) PdfBoxPointToScreen(PdfPageTextMap map, double x, double y)
    {
        var worldX = _pdfCurrentRect.Left + (float)(x / map.Width * _pdfCurrentRect.Width);
        var worldY = _pdfCurrentRect.Top + (float)((map.Height - y) / map.Height * _pdfCurrentRect.Height);
        return ((worldX - CanvasPixelWidth / 2f) * _zoom + CanvasPixelWidth / 2f + _panX,
            (worldY - CanvasPixelHeight / 2f) * _zoom + CanvasPixelHeight / 2f + _panY);
    }

    private void StopPdfTextActivities()
    {
        _pdfTextGeneration++;
        _pdfOcrCancellation?.Cancel();
        _pdfSearchPanel?.Hide();
        _pdfNotesPanel?.Hide();
        PdfSearchHost.IsVisible = false;
        PdfNotesHost.IsVisible = false;
        ExitPdfSelectionMode();
    }
}
