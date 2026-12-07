using System.Globalization;
using System.Text.Json;
using Microsoft.Maui.Dispatching;
using NebulaReader.Models;
using NebulaReader.Services;
using SkiaSharp;

namespace NebulaReader.Views;

/// <summary>Page-based, local PDF text view with the original page always available.</summary>
public sealed class PdfAdaptiveReaderPage : ContentPage, IQueryAttributable
{
    private readonly ILibraryDatabase _database;
    private readonly IReaderSettingsService _settings;
    private readonly IFullScreenService _fullScreenService;
    private readonly PdfOcrService _ocr;
    private readonly PdfOcrCache _ocrCache = new(Path.Combine(FileSystem.CacheDirectory, "pdf_ocr"));
    private readonly WebView _web = new();
    private readonly Label _title = new() { FontSize = 16, FontAttributes = FontAttributes.Bold,
        TextColor = Colors.White, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Label _position = new() { FontSize = 13, TextColor = Colors.White,
        HorizontalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center };
    private readonly Slider _pageSlider = new() { Minimum = 1, Maximum = 2,
        MinimumTrackColor = Color.FromArgb("#A443EE"), ThumbColor = Color.FromArgb("#D582FF") };
    private readonly DocumentSearchPanel _searchPanel;
    private readonly TextSelectionBar _selectionBar;
    private readonly ReaderNotesPanel _notesPanel;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly Button _recognizeCurrent = TextReaderChrome.Labeled("Reconocer texto", "nebula_ocr.png", "Reconocer texto de esta página con OCR");
    private readonly Button _recognizeDocument = TextReaderChrome.Labeled("OCR documento", "nebula_ocr.png", "Reconocer texto de todo el documento con OCR");
    private readonly Button _cancelRecognition = TextReaderChrome.Labeled("Cancelar OCR", "nebula_stop.png", "Cancelar reconocimiento OCR");
    private readonly Button _family = TextReaderChrome.Labeled("Fuente", "nebula_font.png", "Elegir fuente de lectura");
    private readonly Button _night = TextReaderChrome.Icon("nebula_filter_night.png", "Activar modo nocturno");
    private readonly Button _fullScreen = TextReaderChrome.Icon("nebula_fullscreen_enter.png", "Activar pantalla completa");
    private readonly Button _optionsButton = TextReaderChrome.Icon("nebula_reading_options.png", "Abrir opciones de lectura");
    private Border? _optionsPanel;
    private ContentView? _optionsBackdrop;
    private readonly Label _ocrStatus = new() { TextColor = Colors.White, FontSize = 12,
        VerticalOptions = LayoutOptions.Center, IsVisible = false };
    private readonly Label _drawingNoticeLabel = new() { TextColor = Color.FromArgb("#E9D5FF"), FontSize = 12,
        VerticalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Border _drawingNoticeBanner;
    private IDispatcherTimer? _timer;
    private PdfTextExtractor? _extractor;
    private PdfBookSource? _imagePageSource;
    private PdfTextPage? _pageData;
    private PdfOcrResult? _ocrResult;
    private CancellationTokenSource? _ocrCancellation;
    private string? _documentHash;
    private string _ocrLanguage = "auto";
    private BookReaderPreferences _preferences = new();
    private BookItem? _book;
    private ReaderPage? _originalReader;
    private int _pageNumber;
    private int _pendingOffset;
    private double _pendingFraction;
    private bool _ready;
    private bool _loaded;
    private int _lastSavedPage = -1;
    private int _lastSavedOffset = -1;
    private double _lastSavedFraction = -1;
    private DocumentSearchHit? _pendingSearchHit;
    private DocumentSearchHit? _activeSearchHit;
    private Task _searchNavigation = Task.CompletedTask;
    private bool _returningToOriginal;
    private bool _pageSliderDragging;
    private bool _settingPageSlider;
    private int _pageJumpGeneration;
    private CancellationTokenSource? _pageJumpDelay;
    private CancellationTokenSource? _pageLoadCancellation;
    private readonly SemaphoreSlim _pageLoadGate = new(1, 1);

    public PdfAdaptiveReaderPage(ILibraryDatabase database, IReaderSettingsService settings,
        PdfOcrService ocr, IFullScreenService fullScreenService)
    {
        _database = database;
        _settings = settings;
        _fullScreenService = fullScreenService;
        _ocr = ocr;
        Title = "Texto PDF";
        BackgroundColor = Color.FromArgb("#08070E");
        Shell.SetNavBarIsVisible(this, false);
#if ANDROID
        SafeAreaEdges = new Microsoft.Maui.SafeAreaEdges(Microsoft.Maui.SafeAreaRegions.Container);
#endif
        _web.Navigating += (_, e) =>
        {
            if (e.Url is not { } url) return;
            if (DocumentLinkHelper.TryParsePdfPageHref(url, out var targetPage))
            {
                e.Cancel = true;
                Dispatcher.Dispatch(async () => await JumpToPageAsync(targetPage));
                return;
            }
            if (DocumentLinkHelper.TryNormalizeWebUrl(url, out var webUrl))
            {
                e.Cancel = true;
                Dispatcher.Dispatch(async () => await NebulaDialog.OpenExternalWebLinkAsync(this, webUrl));
                return;
            }
            if (!url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                !url.Equals("file:///android_asset/", StringComparison.OrdinalIgnoreCase))
                e.Cancel = true;
        };
        _web.Navigated += OnNavigated;
        TextWebInteraction.SuppressNativeSelectionMenu(_web);
        _searchPanel = new DocumentSearchPanel(SearchDocumentAsync, NavigateToSearchHitAsync,
            index => $"Página {index + 1}");
        _selectionBar = new TextSelectionBar(_web, this, AddCommentAsync,
            HighlightSelectionAsync, FindOverlappingHighlightAsync, DeleteHighlightAsync);
        _notesPanel = new ReaderNotesPanel(_database, this, () => _book?.Id,
            LoadBookmarksAsync, OpenBookmarkAsync, OpenCommentAsync,
            note => $"Página {note.PageNumber}",
            OpenHighlightAsync, hl => $"Página {hl.PageNumber}",
            RefreshPageAnnotationsAsync,
            OpenDrawingOnOriginalPageAsync,
            showDrawingsTab: true);

        var openOriginalDrawingBtn = new Button
        {
            Text = "Ver o editar en original",
            FontSize = 12,
            Padding = new Thickness(9, 4),
            HeightRequest = 34,
            MinimumHeightRequest = 34,
            CornerRadius = 10,
            BackgroundColor = Color.FromArgb("#7C3AED"),
            TextColor = Colors.White
        };
        SemanticProperties.SetDescription(openOriginalDrawingBtn, "Volver a la página original para ver o editar los dibujos");
        openOriginalDrawingBtn.Clicked += async (_, _) => await ReturnToOriginalAsync();
        var drawingBannerGrid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 8
        };
        drawingBannerGrid.Add(_drawingNoticeLabel, 0, 0);
        drawingBannerGrid.Add(openOriginalDrawingBtn, 1, 0);
        _drawingNoticeBanner = new Border
        {
            IsVisible = false,
            Margin = new Thickness(10, 4, 10, 2),
            Padding = new Thickness(10, 6),
            BackgroundColor = Color.FromArgb("#211C35"),
            Stroke = Color.FromArgb("#4C387A"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Content = drawingBannerGrid
        };

        var originalBack = TextReaderChrome.Icon("nebula_back.png", "Volver a la página original del PDF");
        originalBack.Clicked += async (_, _) => await ReturnToOriginalAsync();
        var original = TextReaderChrome.Icon("nebula_original_page.png", "Volver a la página original del PDF");
        original.Clicked += async (_, _) => await ReturnToOriginalAsync();
        var notes = TextReaderChrome.Icon("nebula_notes.png", "Abrir marcadores y comentarios");
        notes.Clicked += async (_, _) =>
        {
            HideOptions();
            await _selectionBar.ClearAsync();
            await _notesPanel.ShowAsync(true);
        };
        var search = TextReaderChrome.Icon("nebula_search.png", "Buscar en el documento");
        search.Clicked += async (_, _) => { HideOptions(); _notesPanel.Hide(); await _selectionBar.ClearAsync(); _searchPanel.Show(); };
        _optionsButton.Clicked += async (_, _) => await ToggleOptionsAsync();
        var header = new VerticalStackLayout { Spacing = 0 };
        header.Children.Add(TextReaderChrome.Header(_title, originalBack, search, _optionsButton));
        header.Children.Add(_ocrStatus);
        header.Children.Add(_drawingNoticeBanner);

        _night.Clicked += async (_, _) => await ChangeStyleAsync(p => p.TextNightMode = !p.TextNightMode);
        var smaller = TextReaderChrome.Icon("nebula_text_smaller.png", "Reducir tamaño de letra");
        smaller.Clicked += async (_, _) => await ChangeStyleAsync(p => p.TextFontPercent = Math.Max(70, p.TextFontPercent - 10));
        var larger = TextReaderChrome.Icon("nebula_text_larger.png", "Aumentar tamaño de letra");
        larger.Clicked += async (_, _) => await ChangeStyleAsync(p => p.TextFontPercent = Math.Min(200, p.TextFontPercent + 10));
        _cancelRecognition.IsVisible = false;
        _family.Clicked += async (_, _) =>
        {
            var chosen = await TextFontPicker.ChooseAsync(this, _preferences.TextFontFamily);
            if (chosen is { } selected && selected != _preferences.TextFontFamily)
                await ChangeStyleAsync(p => p.TextFontFamily = selected);
        };
        var reset = TextReaderChrome.Icon("nebula_reset_book.png", "Restablecer fuente y tamaño de este libro");
        reset.Clicked += async (_, _) => await ChangeStyleAsync(p =>
        { p.TextNightMode = false; p.TextFontPercent = _settings.DefaultTextFontPercent; p.TextFontFamily = _settings.DefaultTextFontFamily; });
        _fullScreen.Clicked += (_, _) =>
        {
            _fullScreenService.ToggleFullScreen();
            SyncFullScreenButton();
        };
        _recognizeCurrent.Clicked += async (_, _) => await StartRecognitionAsync(document: false);
        _recognizeDocument.Clicked += async (_, _) => await StartRecognitionAsync(document: true);
        _cancelRecognition.Clicked += (_, _) => _ocrCancellation?.Cancel();
        _optionsPanel = TextReaderChrome.Options(original, notes, _recognizeCurrent,
            _recognizeDocument, _cancelRecognition, _night, smaller, larger, _family, reset, _fullScreen);
        var toolbar = new Grid();
        toolbar.Add(_optionsPanel);
        toolbar.Add(_selectionBar);
        _selectionBar.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsVisible) && _selectionBar.IsVisible) HideOptions();
        };

        var previous = TextReaderChrome.Icon("nebula_previous.png", "Página anterior del PDF adaptable");
        previous.Clicked += async (_, _) => await ChangePageAsync(-1);
        var next = TextReaderChrome.Icon("nebula_next.png", "Página siguiente del PDF adaptable");
        next.Clicked += async (_, _) => await ChangePageAsync(1);
        SemanticProperties.SetDescription(_pageSlider, "Ir a página del PDF adaptable");
        _pageSlider.DragStarted += (_, _) =>
        {
            _pageSliderDragging = true;
            CancelPageJump();
            ShowPagePreview();
        };
        _pageSlider.ValueChanged += (_, _) =>
        {
            if (_settingPageSlider || _extractor == null) return;
            ShowPagePreview();
            if (!_pageSliderDragging) SchedulePageJump();
        };
        _pageSlider.DragCompleted += (_, _) =>
        {
            _pageSliderDragging = false;
            _ = JumpToPageAsync((int)Math.Round(_pageSlider.Value));
        };
        _optionsBackdrop = new ContentView
        {
            IsVisible = false,
            BackgroundColor = Colors.Transparent,
            ZIndex = 10
        };
        var optionsBackdropTap = new TapGestureRecognizer();
        optionsBackdropTap.Tapped += (_, _) => HideOptions();
        _optionsBackdrop.GestureRecognizers.Add(optionsBackdropTap);

        var footer = TextReaderChrome.Navigation(_position, previous, next, _pageSlider);
        var root = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto),
            new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star),
            new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) } };
        root.Add(header, 0, 0); root.Add(_searchPanel, 0, 1); root.Add(_web, 0, 2);
        root.Add(_optionsBackdrop, 0, 2);
        root.Add(_notesPanel, 0, 2);
        root.Add(toolbar, 0, 3); root.Add(footer, 0, 4);
        Content = root;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("Book", out var value) && value is BookItem book) _book = book;
        if (query.TryGetValue("Page", out var page) && page is int number) _pageNumber = number;
        if (query.TryGetValue("OriginalReader", out var original) && original is ReaderPage reader)
            _originalReader = reader;
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        _searchPanel.SetAvailableHeight(height);
    }

    protected override bool OnBackButtonPressed()
    {
        if (NebulaDialog.TryDismissActive()) return true;
        if (_optionsPanel?.IsVisible == true) { HideOptions(); return true; }
        if (_notesPanel.IsVisible) { _notesPanel.Hide(); return true; }
        if (_searchPanel.IsVisible) { _searchPanel.Hide(); return true; }
        if (_selectionBar.IsVisible) { _ = _selectionBar.ClearAsync(); return true; }
        return base.OnBackButtonPressed();
    }

    private async Task ToggleOptionsAsync()
    {
        if (_optionsPanel == null) return;
        var show = !_optionsPanel.IsVisible;
        if (show)
        {
            await _selectionBar.ClearAsync();
            _searchPanel.Hide();
            _notesPanel.Hide();
        }
        _optionsPanel.IsVisible = show;
        if (_optionsBackdrop != null) _optionsBackdrop.IsVisible = show;
        TextReaderChrome.SetSelected(_optionsButton, show,
            "Cerrar opciones de lectura", "Abrir opciones de lectura");
    }

    private void HideOptions()
    {
        if (_optionsPanel != null) _optionsPanel.IsVisible = false;
        if (_optionsBackdrop != null) _optionsBackdrop.IsVisible = false;
        TextReaderChrome.SetSelected(_optionsButton, false,
            "Cerrar opciones de lectura", "Abrir opciones de lectura");
    }

    private void SyncFullScreenButton()
    {
        _fullScreen.ImageSource = _fullScreenService.IsFullScreen
            ? "nebula_fullscreen_exit.png" : "nebula_fullscreen_enter.png";
        SemanticProperties.SetDescription(_fullScreen, _fullScreenService.IsFullScreen
            ? "Salir de pantalla completa" : "Activar pantalla completa");
    }

    private void SyncFontButtonLabel()
    {
        var activeName = TextFontCatalog.GetDisplayName(_preferences.TextFontFamily);
        _family.Text = $"Fuente: {activeName}";
        SemanticProperties.SetDescription(_family, $"Cambiar fuente, activa: {activeName}");
        ToolTipProperties.SetText(_family, $"Cambiar fuente (activa: {activeName})");
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        SyncFullScreenButton();
        if (_loaded) { _timer?.Start(); _selectionBar.Start(); return; }
        _loaded = true;
        try
        {
            if (_book == null) throw new InvalidOperationException("No se recibió el PDF.");
            _book = await _database.GetBookByIdAsync(_book.Id) ?? _book;
            _preferences = await _database.GetReaderPreferencesAsync(_book.Id) ??
                new BookReaderPreferences { BookId = _book.Id, LayoutMode = _settings.LayoutMode,
                    PageFitMode = _settings.PageFitMode, RightToLeftManga = _settings.RightToLeftMangaMode,
                    VisualFilter = _settings.VisualFilter,
                    TextNightMode = _settings.VisualFilter == ReaderVisualFilter.NightInvert,
                    TextFontPercent = _settings.DefaultTextFontPercent, TextFontFamily = _settings.DefaultTextFontFamily };
            TextReaderChrome.SetSelected(_night, _preferences.TextNightMode,
                "Desactivar modo nocturno", "Activar modo nocturno");
            SyncFontButtonLabel();
            _extractor = await PdfTextExtractor.OpenAsync(_book.FilePath);
            try
            {
                using var document = OpenPdfStream(_book.FilePath);
                _documentHash = await PdfOcrCache.FingerprintAsync(document);
            }
            catch { _documentHash = null; }
            if (_pageNumber <= 0) _pageNumber = Math.Clamp(_book.CurrentPage, 1, _extractor.PageCount);
            _timer = Dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(2);
            _timer.Tick += async (_, _) => await PersistPositionAsync();
            await OpenPageAsync(_pageNumber,
                _pageNumber == _book.CurrentPage ? _book.PdfTextOffset : 0,
                _pageNumber == _book.CurrentPage ? _book.PdfScrollFraction : 0);
            _timer.Start();
            _selectionBar.Start();
        }
        catch (Exception ex)
        {
            await NebulaDialog.ShowAlertAsync(this, "No se pudo abrir el texto PDF", ex.Message, "Cerrar");
            await Shell.Current.GoToAsync("..");
        }
    }

    protected override async void OnDisappearing()
    {
        _loaded = false;
        CancelPageJump();
        _pageLoadCancellation?.Cancel();
        if (!_returningToOriginal) await _searchNavigation;
        _ocrCancellation?.Cancel();
        _timer?.Stop();
        _selectionBar.Stop();
        HideOptions();
        _searchPanel.Hide();
        _notesPanel.Hide();
        await _pageLoadGate.WaitAsync();
        _pageLoadGate.Release();
        await PersistPositionAsync(force: true);
        if (!_returningToOriginal && _book != null) await ((_originalReader ?? FindOriginalReader())?.GoToPdfPageAsync(_pageNumber,
            _book.PdfTextOffset, _book.PdfScrollFraction) ?? Task.CompletedTask);
        _extractor?.Dispose();
        _extractor = null;
        _imagePageSource?.Dispose();
        _imagePageSource = null;
        base.OnDisappearing();
    }

    private async Task OpenPageAsync(int pageNumber, int offset = 0, double fraction = 0)
    {
        var extractor = _extractor;
        if (extractor == null || pageNumber < 1 || pageNumber > extractor.PageCount) return;
        await _selectionBar.ClearAsync();
        var cancellation = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _pageLoadCancellation, cancellation);
        try { previous?.Cancel(); }
        catch (ObjectDisposedException) { }
        var returnToOriginal = false;
        try
        {
            await _pageLoadGate.WaitAsync(cancellation.Token);
            try
            {
                cancellation.Token.ThrowIfCancellationRequested();
                _ready = false;
                var page = await Task.Run(() => extractor.ExtractPage(pageNumber), cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                PdfOcrResult? ocrResult = null;
                if (PdfOcrPageComposer.NeedsOcr(page))
                {
                    ocrResult = await LoadCachedRecognitionAsync(pageNumber, cancellation.Token);
                    if (ocrResult != null) page = PdfOcrPageComposer.WithRecognizedText(page, ocrResult);
                }
                if (!page.HasText)
                {
                    try
                    {
                        if (_book == null) throw new InvalidOperationException("No se recibió el PDF.");
                        _imagePageSource ??= await PdfBookSource.OpenAsync(_book.FilePath, _book.Title,
                            cancellation.Token);
                        using var bitmap = await _imagePageSource.GetPageBitmapAsync(pageNumber - 1, 1600,
                            cancellation.Token);
                        var imageData = await Task.Run(() =>
                        {
                            using var encoded = bitmap?.Encode(SKEncodedImageFormat.Jpeg, 88);
                            return encoded?.ToArray();
                        }, cancellation.Token);
                        if (imageData != null)
                            page = page with { Images = [new PdfImageElement(imageData, 0, 0,
                                page.Width, page.Height, "image/jpeg")] };
                    }
                    catch (OperationCanceledException) { throw; }
                    catch
                    {
                        // Embedded images may still provide a readable page; otherwise use the original.
                    }
                    returnToOriginal = page.Images.Count == 0;
                }
                cancellation.Token.ThrowIfCancellationRequested();
                if (!_loaded) return;
                _pageNumber = pageNumber;
                _pageData = page;
                _ocrResult = ocrResult;
                _pendingOffset = Math.Max(0, offset);
                _pendingFraction = Math.Clamp(fraction, 0, 1);
                if (_ocrCancellation == null) _ocrStatus.IsVisible = ocrResult != null;
                if (ocrResult != null)
                    _ocrStatus.Text = $"Texto reconocido ({ocrResult.Language}); revísalo, puede contener errores.";
                _title.Text = _book?.Title ?? "PDF";
                SyncPageSlider();
                _recognizeCurrent.IsVisible = ocrResult == null && PdfOcrPageComposer.NeedsOcr(page);
                if (!returnToOriginal) RenderPage();
            }
            finally { _pageLoadGate.Release(); }
        }
        catch (OperationCanceledException) { return; }
        finally
        {
            if (ReferenceEquals(_pageLoadCancellation, cancellation)) _pageLoadCancellation = null;
            cancellation.Dispose();
        }
        if (returnToOriginal && _loaded)
        {
            await PersistStartAsync();
            await NebulaDialog.ShowAlertAsync(this, "Página sin contenido adaptable",
                "No se pudieron mostrar sus imágenes. Se abrirá la página original.", "Entendido");
            await ReturnToOriginalAsync(waitForSearch: false);
        }
    }

    private void SyncPageSlider()
    {
        if (_extractor == null || _pageSliderDragging) return;
        _settingPageSlider = true;
        try
        {
            _pageSlider.Maximum = Math.Max(1, _extractor.PageCount);
            _pageSlider.IsEnabled = _extractor.PageCount > 1;
            _pageSlider.Value = _pageNumber;
        }
        finally { _settingPageSlider = false; }
        _position.Text = $"Página {_pageNumber}/{_extractor.PageCount}";
    }

    private void ShowPagePreview()
    {
        if (_extractor == null) return;
        var target = Math.Clamp((int)Math.Round(_pageSlider.Value), 1, _extractor.PageCount);
        _position.Text = $"Página {target}/{_extractor.PageCount}";
    }

    private void CancelPageJump()
    {
        _pageJumpGeneration++;
        try { _pageJumpDelay?.Cancel(); }
        catch (ObjectDisposedException) { }
        try { _pageLoadCancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void SchedulePageJump()
    {
        try { _pageJumpDelay?.Cancel(); }
        catch (ObjectDisposedException) { }
        var cancellation = new CancellationTokenSource();
        _pageJumpDelay = cancellation;
        _ = DebouncedPageJumpAsync(cancellation);
    }

    private async Task DebouncedPageJumpAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(400, cancellation.Token);
            if (!_pageSliderDragging && !cancellation.IsCancellationRequested)
                await JumpToPageAsync((int)Math.Round(_pageSlider.Value));
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_pageJumpDelay, cancellation)) _pageJumpDelay = null;
            cancellation.Dispose();
        }
    }

    private async Task JumpToPageAsync(int requestedPage)
    {
        if (_extractor == null || !_loaded) return;
        CancelPageJump();
        var generation = _pageJumpGeneration;
        var target = Math.Clamp(requestedPage, 1, _extractor.PageCount);
        if (target == _pageNumber) { SyncPageSlider(); return; }
        try
        {
            await PersistPositionAsync(force: true);
            if (generation != _pageJumpGeneration || !_loaded) return;
            _pendingSearchHit = _activeSearchHit = null;
            await OpenPageAsync(target);
            if (generation == _pageJumpGeneration && _loaded && _pageNumber == target)
                await PersistStartAsync();
        }
        catch (Exception ex)
        {
            _ocrStatus.Text = $"No se pudo abrir la página: {ex.Message}";
            _ocrStatus.IsVisible = true;
            SyncPageSlider();
        }
    }

    private static Stream OpenPdfStream(string path)
    {
#if ANDROID
        if (path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            return Android.App.Application.Context.ContentResolver?.OpenInputStream(Android.Net.Uri.Parse(path)!)
                ?? throw new FileNotFoundException("No se pudo abrir el PDF para la caché OCR.");
#endif
        return File.OpenRead(path.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
            ? new Uri(path).LocalPath : path);
    }

    private async Task StartRecognitionAsync(bool document)
    {
        if (_book == null || _extractor == null || _ocrCancellation != null) return;
        var language = await NebulaDialog.ShowOcrLanguagePickerAsync(this, _ocrLanguage);
        if (language == null) return;
        _ocrLanguage = language;
        var cancellation = new CancellationTokenSource();
        _ocrCancellation = cancellation;
        _recognizeCurrent.IsEnabled = false;
        _recognizeDocument.IsEnabled = false;
        _cancelRecognition.IsVisible = true;
        _ocrStatus.IsVisible = true;
        var processed = 0;
        try
        {
            using var extractor = await PdfTextExtractor.OpenAsync(_book.FilePath, cancellation.Token);
            using var renderer = await PdfBookSource.OpenAsync(_book.FilePath, _book.Title, cancellation.Token);
            var pages = document ? Enumerable.Range(1, extractor.PageCount) : [_pageNumber];
            foreach (var pageNumber in pages)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                _ocrStatus.Text = $"Reconociendo {pageNumber}/{extractor.PageCount}…";
                var result = await RecognizePageAsync(extractor, renderer, pageNumber, language,
                    cancellation.Token);
                if (result == null) continue;
                processed++;
                if (!document && _pageData?.Number == pageNumber)
                {
                    _ocrResult = result;
                    _pageData = PdfOcrPageComposer.WithRecognizedText(_pageData, result);
                    _recognizeCurrent.IsVisible = false;
                    _pendingOffset = 0;
                    _pendingFraction = 0;
                    RenderPage();
                }
            }
            if (document && _loaded && _extractor != null)
                await OpenPageAsync(_pageNumber);
            _ocrStatus.Text = processed == 0
                ? "No se detectó texto nuevo. Las imágenes siguen disponibles."
                : $"OCR completado en {processed} página(s); el texto puede contener errores.";
        }
        catch (OperationCanceledException)
        {
            _ocrStatus.Text = $"OCR cancelado. {processed} página(s) procesada(s).";
        }
        catch (Exception ex)
        {
            _ocrStatus.Text = $"OCR no disponible: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_ocrCancellation, cancellation)) _ocrCancellation = null;
            cancellation.Dispose();
            _recognizeCurrent.IsEnabled = true;
            _recognizeDocument.IsEnabled = true;
            _cancelRecognition.IsVisible = false;
        }
    }

    private async Task<PdfOcrResult?> RecognizePageAsync(PdfTextExtractor extractor,
        PdfBookSource renderer, int pageNumber, string language, CancellationToken ct)
    {
        var page = await Task.Run(() => extractor.ExtractPage(pageNumber, includeImages: false), ct);
        if (!PdfOcrPageComposer.NeedsOcr(page)) return null;
        if (_documentHash != null)
        {
            var cached = await _ocrCache.ReadAsync(_documentHash, pageNumber, language, ct);
            if (cached != null) return cached;
        }
        using var bitmap = await renderer.GetPageBitmapAsync(pageNumber - 1, 1800, ct);
        if (bitmap == null) return null;
        var recognized = await _ocr.RecognizeAsync(bitmap, page, language, ct);
        if (!recognized.HasText) return null;
        if (_documentHash != null)
            await _ocrCache.WriteAsync(_documentHash, recognized, ct);
        return recognized;
    }

    private async Task<PdfOcrResult?> LoadCachedRecognitionAsync(int pageNumber,
        CancellationToken ct = default)
    {
        if (_documentHash == null) return null;
        foreach (var language in new[] { _ocrLanguage, "auto", "es", "en" }.Distinct())
        {
            var cached = await _ocrCache.ReadAsync(_documentHash, pageNumber, language, ct);
            if (cached != null) return cached;
        }
        return null;
    }

    private void RenderPage()
    {
        if (_pageData == null) return;
        _ready = false;
        _web.BackgroundColor = _preferences.TextNightMode ? Color.FromArgb("#121018") : Colors.White;
        _web.Source = new HtmlWebViewSource { Html = PdfAdaptiveHtmlBuilder.Build(_pageData, _preferences) };
    }

    private async void OnNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success) return;
        await Task.Delay(150);
        await RestorePositionAsync(_pendingOffset, _pendingFraction);
        await Task.Delay(150);
        await RestorePositionAsync(_pendingOffset, _pendingFraction);
        _ready = true;
        await RefreshPageAnnotationsAsync();
        if (_pendingSearchHit is { } hit && hit.UnitIndex + 1 == _pageNumber)
        {
            await TextWebInteraction.HighlightAsync(_web, hit.TextOffset, hit.Length);
            _pendingSearchHit = null;
        }
    }

    private async Task SearchDocumentAsync(string term, IProgress<DocumentSearchProgress> progress,
        CancellationToken cancellationToken)
    {
        if (_book == null) return;
        using var source = await Task.Run(() => PdfTextExtractor.OpenAsync(_book.FilePath, cancellationToken),
            cancellationToken);
        await DocumentTextSearch.SearchAsync(source.PageCount,
            async (index, token) =>
            {
                token.ThrowIfCancellationRequested();
                var page = source.ExtractPage(index + 1, includeImages: false);
                if (PdfOcrPageComposer.NeedsOcr(page))
                {
                    var cached = await LoadCachedRecognitionAsync(index + 1, token);
                    if (cached != null)
                        return string.Concat(PdfOcrPageComposer.OrderReadingLines(cached.Lines, page.Width)
                            .Select(line => line.Text));
                }
                return string.Concat(page.Text.Select(block => block.Text));
            }, term, progress, cancellationToken);
    }

    private Task NavigateToSearchHitAsync(DocumentSearchHit hit)
    {
        _searchNavigation = NavigateToSearchHitCoreAsync(hit);
        return _searchNavigation;
    }

    private async Task NavigateToSearchHitCoreAsync(DocumentSearchHit hit)
    {
        if (_extractor == null || hit.UnitIndex < 0 || hit.UnitIndex >= _extractor.PageCount) return;
        CancelPageJump();
        var generation = _pageJumpGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _pageJumpGeneration || !_loaded) return;
        _pendingSearchHit = hit;
        _activeSearchHit = hit;
        await OpenPageAsync(hit.UnitIndex + 1, hit.TextOffset);
        if (generation == _pageJumpGeneration && _loaded && _pageNumber == hit.UnitIndex + 1)
            await PersistStartAsync(hit.TextOffset);
    }

    private async Task ChangePageAsync(int step)
    {
        if (_extractor == null || _pageNumber + step < 1 || _pageNumber + step > _extractor.PageCount) return;
        var target = _pageNumber + step;
        CancelPageJump();
        var generation = _pageJumpGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _pageJumpGeneration || !_loaded) return;
        await OpenPageAsync(target);
        if (generation == _pageJumpGeneration && _loaded && _pageNumber == target)
            await PersistStartAsync();
    }

    private async Task<IReadOnlyList<ReaderNoteBookmark>> LoadBookmarksAsync()
    {
        if (_book == null) return [];
        return (await _database.GetBookmarkedPagesAsync(_book.Id))
            .Select(page => new ReaderNoteBookmark($"Página {page}", null, page, 0, 0)).ToArray();
    }

    private async Task OpenBookmarkAsync(ReaderNoteBookmark bookmark)
    {
        CancelPageJump();
        var generation = _pageJumpGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _pageJumpGeneration || !_loaded) return;
        await OpenPageAsync(bookmark.PageNumber);
        if (generation == _pageJumpGeneration && _loaded && _pageNumber == bookmark.PageNumber)
            await PersistStartAsync();
    }

    private async Task AddCommentAsync(TextWebInteraction.SelectionAnchor anchor)
    {
        if (_book == null || _pageData == null) return;
        if (anchor.AnchorText.Length > 20000 || anchor.Quote.Length > 20000)
        {
            await NebulaDialog.ShowAlertAsync(this, "Fragmento extenso", "Selecciona un fragmento más corto para comentarlo.", "Cerrar");
            return;
        }
        var comment = await NebulaDialog.ShowPromptAsync(this, "Comentar fragmento",
            $"«{anchor.Quote[..Math.Min(120, anchor.Quote.Length)]}»",
            "Guardar", "Cancelar", placeholder: "Escribe tu nota o comentario…", maxLength: 4000,
            multiline: true, eyebrow: "COMENTARIO", icon: "nebula_comment.png",
            validate: value => string.IsNullOrWhiteSpace(value) ? "Escribe un comentario antes de guardar." : null);
        if (string.IsNullOrWhiteSpace(comment)) return;
        var first = -1;
        var last = -1;
        var sum = 0;
        for (var index = 0; index < _pageData.Text.Count; index++)
        {
            var end = sum + _pageData.Text[index].Text.Length;
            if (first < 0 && anchor.Start < end) first = index;
            if (anchor.Start + anchor.Length <= end) { last = index; break; }
            sum = end;
        }
        if (first < 0) return;
        if (last < 0) last = _pageData.Text.Count - 1;
        var blocks = _pageData.Text.Skip(first).Take(last - first + 1).ToArray();
        var precise = _ocrResult == null ? null : PdfOcrPageComposer.BoundsForRange(_ocrResult,
            anchor.Start, anchor.Length);
        await _database.SaveFragmentCommentAsync(new FragmentComment
        {
            BookId = _book.Id, Format = BookFormat.Pdf, PageNumber = _pageNumber,
            TextOffset = anchor.Start, Quote = anchor.Quote, AnchorText = anchor.AnchorText,
            Prefix = anchor.Prefix, Suffix = anchor.Suffix, Comment = comment.Trim(),
            PdfLeft = precise?.Left ?? blocks.Min(block => block.Left),
            PdfBottom = precise?.Bottom ?? blocks.Min(block => block.Bottom),
            PdfRight = precise?.Right ?? blocks.Max(block => block.Right),
            PdfTop = precise?.Top ?? blocks.Max(block => block.Top)
        });
        await _selectionBar.ClearAsync();
        await RefreshPageAnnotationsAsync();
    }

    private async Task<TextHighlight?> FindOverlappingHighlightAsync(TextWebInteraction.SelectionAnchor anchor)
    {
        if (_book == null) return null;
        var highlights = (await _database.GetTextHighlightsAsync(_book.Id))
            .Where(h => h.Format == BookFormat.Pdf && h.PageNumber == _pageNumber).ToList();
        if (highlights.Count == 0) return null;
        var direct = PdfSelectionGeometry.FindOverlappingHighlight(highlights, _pageNumber, anchor.Start, anchor.Length);
        if (direct != null) return direct;
        var bodyText = await TextWebInteraction.ReadBodyTextAsync(_web);
        if (string.IsNullOrEmpty(bodyText)) return null;
        var selEnd = anchor.Start + anchor.Length;
        foreach (var hl in highlights)
        {
            var located = FragmentCommentAnchor.LocateRange(bodyText, hl);
            if (located is { Length: > 0 } && located.Value.Offset < selEnd &&
                located.Value.Offset + located.Value.Length > anchor.Start)
                return hl;
        }
        return null;
    }

    private async Task HighlightSelectionAsync(TextWebInteraction.SelectionAnchor anchor, string colorKey)
    {
        if (_book == null || _pageData == null) return;
        if (anchor.AnchorText.Length > 20000 || anchor.Quote.Length > 20000)
        {
            await NebulaDialog.ShowAlertAsync(this, "Fragmento extenso", "Selecciona un fragmento más corto para resaltarlo.", "Cerrar");
            return;
        }
        var existing = await FindOverlappingHighlightAsync(anchor);
        if (existing != null)
        {
            existing.ColorKey = HighlightColors.Normalize(colorKey);
            existing.UpdatedAtUtc = DateTime.UtcNow;
            await _database.SaveTextHighlightAsync(existing);
            await RefreshPageAnnotationsAsync();
            return;
        }

        IReadOnlyList<PdfRectBox> boxes = [];
        try
        {
            PdfPageTextMap? map = null;
            if (_ocrResult != null)
                map = PdfPageTextMap.FromOcr(_pageData.Width, _pageData.Height, _ocrResult);
            else if (_extractor != null)
                map = await Task.Run(() => _extractor.ExtractTextMap(_pageNumber));
            if (map is { Words.Count: > 0 })
            {
                var located = FragmentCommentAnchor.LocateRange(map.Text, anchor.Start,
                    anchor.AnchorText, anchor.Prefix, anchor.Suffix);
                if (located is { Length: > 0 })
                    boxes = PdfSelectionGeometry.MergeLineBoxes(map.InRange(located.Value.Offset, located.Value.Length));
            }
        }
        catch { /* Fallback to block bounds below. */ }

        double left = 0, bottom = 0, right = 0, top = 0;
        if (boxes.Count > 0)
        {
            left = boxes.Min(b => b.Left);
            bottom = boxes.Min(b => b.Bottom);
            right = boxes.Max(b => b.Right);
            top = boxes.Max(b => b.Top);
        }
        else
        {
            var first = -1;
            var last = -1;
            var sum = 0;
            for (var index = 0; index < _pageData.Text.Count; index++)
            {
                var end = sum + _pageData.Text[index].Text.Length;
                if (first < 0 && anchor.Start < end) first = index;
                if (anchor.Start + anchor.Length <= end) { last = index; break; }
                sum = end;
            }
            if (first >= 0)
            {
                if (last < 0) last = _pageData.Text.Count - 1;
                var blocks = _pageData.Text.Skip(first).Take(last - first + 1).ToArray();
                var precise = _ocrResult == null ? null : PdfOcrPageComposer.BoundsForRange(_ocrResult,
                    anchor.Start, anchor.Length);
                left = precise?.Left ?? blocks.Min(b => b.Left);
                bottom = precise?.Bottom ?? blocks.Min(b => b.Bottom);
                right = precise?.Right ?? blocks.Max(b => b.Right);
                top = precise?.Top ?? blocks.Max(b => b.Top);
            }
        }

        await _database.SaveTextHighlightAsync(new TextHighlight
        {
            BookId = _book.Id,
            Format = BookFormat.Pdf,
            PageNumber = _pageNumber,
            TextOffset = anchor.Start,
            Quote = anchor.Quote,
            AnchorText = anchor.AnchorText,
            Prefix = anchor.Prefix,
            Suffix = anchor.Suffix,
            ColorKey = HighlightColors.Normalize(colorKey),
            PdfRectsJson = HighlightColors.SerializePdfRects(boxes),
            PdfLeft = left,
            PdfBottom = bottom,
            PdfRight = right,
            PdfTop = top
        });
        await RefreshPageAnnotationsAsync();
    }

    private async Task DeleteHighlightAsync(TextHighlight highlight)
    {
        if (_book == null) return;
        await _database.DeleteTextHighlightAsync(_book.Id, highlight.Id);
        await RefreshPageAnnotationsAsync();
    }

    private async Task RefreshPageAnnotationsAsync()
    {
        if (!_ready || _book == null) return;
        var bodyText = await TextWebInteraction.ReadBodyTextAsync(_web);
        if (string.IsNullOrEmpty(bodyText)) return;

        var spans = new List<TextWebInteraction.WebHighlightSpan>();
        var highlights = (await _database.GetTextHighlightsAsync(_book.Id))
            .Where(h => h.Format == BookFormat.Pdf && h.PageNumber == _pageNumber);
        foreach (var hl in highlights)
        {
            var range = FragmentCommentAnchor.LocateRange(bodyText, hl);
            if (range is { Length: > 0 })
            {
                spans.Add(new TextWebInteraction.WebHighlightSpan(
                    hl.Id, range.Value.Offset, range.Value.Length,
                    HighlightColors.GetWebCss(hl.ColorKey, _preferences.TextNightMode)));
            }
        }
        var comments = (await _database.GetFragmentCommentsAsync(_book.Id))
            .Where(c => c.Format == BookFormat.Pdf && c.PageNumber == _pageNumber);
        foreach (var note in comments)
        {
            var range = FragmentCommentAnchor.LocateRange(bodyText, note.TextOffset,
                note.AnchorText, note.Prefix, note.Suffix);
            if (range is { Length: > 0 })
            {
                spans.Add(new TextWebInteraction.WebHighlightSpan(
                    note.Id, range.Value.Offset, range.Value.Length, "", IsComment: true));
            }
        }
        await TextWebInteraction.RenderAnnotationsAsync(_web, spans);
        var pageDrawing = await _database.GetPdfPageDrawingAsync(_book.Id, _pageNumber);
        if (pageDrawing is { StrokeCount: > 0 })
        {
            _drawingNoticeLabel.Text = pageDrawing.StrokeCount == 1
                ? "Esta página tiene 1 trazo guardado en la vista original."
                : $"Esta página tiene {pageDrawing.StrokeCount} trazos guardados en la vista original.";
            _drawingNoticeBanner.IsVisible = true;
        }
        else
        {
            _drawingNoticeBanner.IsVisible = false;
        }
    }

    private async Task OpenDrawingOnOriginalPageAsync(PdfPageDrawing drawing)
    {
        if (_book == null || drawing.PageNumber < 1) return;
        _pageNumber = drawing.PageNumber;
        await ReturnToOriginalAsync(waitForSearch: false);
    }

    private async Task OpenHighlightAsync(TextHighlight highlight)
    {
        if (_extractor == null || highlight.PageNumber < 1 || highlight.PageNumber > _extractor.PageCount) return;
        int? offset;
        try
        {
            var page = highlight.PageNumber == _pageNumber && _pageData != null ? _pageData :
                await Task.Run(() => _extractor.ExtractPage(highlight.PageNumber, includeImages: false));
            if (PdfOcrPageComposer.NeedsOcr(page))
            {
                var cached = await LoadCachedRecognitionAsync(highlight.PageNumber);
                if (cached != null) page = PdfOcrPageComposer.WithRecognizedText(page, cached);
            }
            var text = string.Concat(page.Text.Select(block => block.Text));
            offset = FragmentCommentAnchor.LocateRange(text, highlight)?.Offset;
        }
        catch { offset = null; }
        CancelPageJump();
        var generation = _pageJumpGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _pageJumpGeneration || !_loaded) return;
        await OpenPageAsync(highlight.PageNumber, offset ?? 0);
        if (generation == _pageJumpGeneration && _loaded && _pageNumber == highlight.PageNumber)
            await PersistStartAsync(offset ?? 0);
    }

    private async Task OpenCommentAsync(FragmentComment note)
    {
        if (_extractor == null || note.PageNumber < 1 || note.PageNumber > _extractor.PageCount) return;
        int? offset;
        try
        {
            var page = note.PageNumber == _pageNumber && _pageData != null ? _pageData :
                await Task.Run(() => _extractor.ExtractPage(note.PageNumber, includeImages: false));
            if (PdfOcrPageComposer.NeedsOcr(page))
            {
                var cached = await LoadCachedRecognitionAsync(note.PageNumber);
                if (cached != null) page = PdfOcrPageComposer.WithRecognizedText(page, cached);
            }
            var text = string.Concat(page.Text.Select(block => block.Text));
            offset = FragmentCommentAnchor.Locate(text, note);
        }
        catch { offset = null; }
        CancelPageJump();
        var generation = _pageJumpGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _pageJumpGeneration || !_loaded) return;
        if (offset == null)
        {
            await OpenPageAsync(note.PageNumber);
            await NebulaDialog.ShowAlertAsync(this, "Cita conservada",
                $"El texto del PDF cambió y no se pudo ubicar el fragmento.\n\n«{note.Quote}»", "Cerrar");
            return;
        }
        _pendingSearchHit = new DocumentSearchHit(note.PageNumber - 1, offset.Value, note.AnchorText.Length, "");
        _activeSearchHit = _pendingSearchHit;
        await OpenPageAsync(note.PageNumber, offset.Value);
        if (generation == _pageJumpGeneration && _loaded && _pageNumber == note.PageNumber)
            await PersistStartAsync(offset.Value);
    }

    private async Task ChangeStyleAsync(Action<BookReaderPreferences> change)
    {
        if (_book == null || _pageData == null) return;
        var (offset, fraction) = await ReadPositionAsync();
        change(_preferences);
        TextReaderChrome.SetSelected(_night, _preferences.TextNightMode,
            "Desactivar modo nocturno", "Activar modo nocturno");
        SyncFontButtonLabel();
        await _database.SaveReaderPreferencesAsync(_preferences);
        _pendingOffset = offset;
        _pendingFraction = fraction;
        var css = ReadingTextStyle.BuildCss(_preferences);
        var script = "(() => {let style=document.getElementById('nebula-reader-style');" +
            "if(!style){style=document.createElement('style');style.id='nebula-reader-style';document.head.appendChild(style);}" +
            $"style.textContent={JsonSerializer.Serialize(css)};return true;}})()";
        try { await _web.EvaluateJavaScriptAsync(script); }
        catch { RenderPage(); }
        _web.BackgroundColor = _preferences.TextNightMode ? Color.FromArgb("#121018") : Colors.White;
        await Task.Delay(80);
        await RefreshPageAnnotationsAsync();
        if (offset > 0 || fraction > .001) await RestorePositionAsync(offset, fraction);
        var updated = await ReadPositionAsync();
        await PersistStartAsync(updated.Offset, updated.Fraction);
    }

    private async Task ReturnToOriginalAsync(bool waitForSearch = true)
    {
        if (waitForSearch) await _searchNavigation;
        CancelPageJump();
        await PersistPositionAsync(force: true);
        var original = _originalReader ?? FindOriginalReader();
        var pageNumber = _pageNumber;
        var result = _ocrResult;
        var page = _pageData;
        var hit = _activeSearchHit;
        _returningToOriginal = true;
        await Shell.Current.GoToAsync("..");
        if (_book != null && original != null)
        {
            await original.GoToPdfPageAsync(pageNumber, _book.PdfTextOffset,
                _book.PdfScrollFraction);
            if (result != null && page != null && hit is { } searchHit &&
                searchHit.UnitIndex + 1 == pageNumber)
                original.ShowOcrHighlight(result, searchHit.TextOffset, searchHit.Length,
                    page.Width, page.Height);
        }
    }

    private static ReaderPage? FindOriginalReader() =>
        Shell.Current.Navigation.NavigationStack.OfType<ReaderPage>().LastOrDefault();

    private async Task PersistStartAsync(int offset = 0, double fraction = 0)
    {
        if (_book == null || _extractor == null) return;
        _book.CurrentPage = _pageNumber;
        _book.PdfTextOffset = offset;
        _book.PdfScrollFraction = fraction;
        await _database.UpdateProgressAsync(new ReadingProgress { BookId = _book.Id,
            CurrentPage = _pageNumber, TotalPages = _extractor.PageCount,
            PdfTextOffset = offset, PdfScrollFraction = fraction });
        _lastSavedPage = _pageNumber;
        _lastSavedOffset = offset;
        _lastSavedFraction = fraction;
    }

    private async Task PersistPositionAsync(bool force = false)
    {
        if (!force && !_saveLock.Wait(0)) return;
        if (force) await _saveLock.WaitAsync();
        try
        {
            if (_book == null || _extractor == null || _pageData is not { } page ||
                (!page.HasText && page.Images.Count == 0)) return;
            var (offset, fraction) = await ReadPositionAsync();
            if (!force && _lastSavedPage == _pageNumber && _lastSavedOffset == offset &&
                Math.Abs(_lastSavedFraction - fraction) < .002) return;
            await PersistStartAsync(offset, fraction);
        }
        finally { _saveLock.Release(); }
    }

    private async Task<(int Offset, double Fraction)> ReadPositionAsync()
    {
        if (!_ready) return (_pendingOffset, _pendingFraction);
        const string script = "(() => {const h=Math.max(0,Math.max(document.documentElement.scrollHeight,document.body.scrollHeight)-innerHeight);" +
            "const y=window.scrollY||document.documentElement.scrollTop||document.body.scrollTop||0;" +
            "const fraction=h>0?Math.min(1,Math.max(0,y/h)):0;" +
            "const caret=document.caretRangeFromPoint?.(innerWidth/2,24)||document.caretPositionFromPoint?.(innerWidth/2,24);" +
            "let offset=0;if(caret){const target=caret.startContainer||caret.offsetNode;const inner=caret.startOffset??caret.offset??0;" +
            "const walk=document.createTreeWalker(document.body,NodeFilter.SHOW_TEXT);while(walk.nextNode()){if(walk.currentNode===target){return (offset+inner)+':'+fraction;}offset+=walk.currentNode.length;}}" +
            "return '0:'+fraction;})()";
        try
        {
            var parts = (await _web.EvaluateJavaScriptAsync(script))?.Trim('"', ' ').Split(':');
            if (parts?.Length == 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var fraction))
                return (Math.Max(0, offset), Math.Clamp(fraction, 0, 1));
        }
        catch { }
        return (_book?.PdfTextOffset ?? _pendingOffset, _book?.PdfScrollFraction ?? _pendingFraction);
    }

    private async Task RestorePositionAsync(int offset, double fraction)
    {
        var script = $"(() => {{const targetOffset={Math.Max(0, offset)};const fraction={fraction.ToString(CultureInfo.InvariantCulture)};" +
            "if(targetOffset>0){let sum=0;const walk=document.createTreeWalker(document.body,NodeFilter.SHOW_TEXT);" +
            "while(walk.nextNode()){const node=walk.currentNode;if(sum+node.length>=targetOffset){" +
            "const range=document.createRange();range.setStart(node,Math.min(node.length,targetOffset-sum));" +
            "range.collapse(true);const rect=range.getBoundingClientRect();window.scrollTo(0,rect.top+window.scrollY-24);return true;}sum+=node.length;}}" +
            "window.scrollTo(0,fraction*Math.max(0,document.documentElement.scrollHeight-innerHeight));return true;})()";
        try { await _web.EvaluateJavaScriptAsync(script); }
        catch { /* The page remains readable if the WebView cannot restore its exact position. */ }
    }
}
