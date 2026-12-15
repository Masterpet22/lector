using System.Collections.Concurrent;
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
        MinimumTrackColor = NebulaTheme.SliderTrack, ThumbColor = NebulaTheme.SliderThumb };
    private readonly DocumentSearchPanel _searchPanel;
    private readonly TextSelectionBar _selectionBar;
    private readonly ReaderNotesPanel _notesPanel;
    private readonly OfflineTtsBar _ttsBar;
    private readonly Button _ttsButton = TextReaderChrome.Labeled("Escuchar", "nebula_notes.png", "Leer página en voz alta (offline)");
    private ReadingSessionTracker? _sessionTracker;
    private IReadOnlyList<ReadingSession> _readingSessions = Array.Empty<ReadingSession>();
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly Button _recognizeCurrent = TextReaderChrome.Labeled("Reconocer texto", "nebula_ocr.png", "Reconocer texto de esta página con OCR");
    private readonly Button _recognizeDocument = TextReaderChrome.Labeled("OCR documento", "nebula_ocr.png", "Reconocer texto de todo el documento con OCR");
    private readonly Button _cancelRecognition = TextReaderChrome.Labeled("Cancelar OCR", "nebula_stop.png", "Cancelar reconocimiento OCR");
    private readonly Button _family = TextReaderChrome.Labeled("Fuente", "nebula_font.png", "Elegir fuente de lectura");
    private readonly Button _layoutMode = TextReaderChrome.Labeled("Vista: Continua ↓", "nebula_layout_continuous.png", "Alternar entre lectura continua y por páginas");
    private readonly Button _theme = TextReaderChrome.Labeled("Tema: Claro", "nebula_filter_night.png", "Cambiar tema de lectura (Claro, Oscuro, Sepia)");
    private readonly Button _lineSpacing = TextReaderChrome.Labeled("Interlineado: Cómodo", "nebula_reading_options.png", "Cambiar interlineado del texto");
    private readonly Button _margins = TextReaderChrome.Labeled("Márgenes: Normal", "nebula_fit.png", "Cambiar márgenes horizontales");
    private readonly Button _bookmarkButton = TextReaderChrome.Icon("nebula_bookmark_add.png", "Guardar marcador en esta página");
    private readonly Button _tocButton = TextReaderChrome.Icon("nebula_go_page.png", "Índice del documento");
    private readonly Button _fullScreen = TextReaderChrome.Icon("nebula_fullscreen_enter.png", "Activar pantalla completa");
    private readonly Button _optionsButton = TextReaderChrome.Icon("nebula_reading_options.png", "Abrir opciones de lectura");
    private readonly View _header;
    private readonly View _footer;
    private readonly Label _toastLabel = new() { TextColor = NebulaTheme.TextPrimary, FontSize = 13, HorizontalTextAlignment = TextAlignment.Center };
    private readonly Border _toastBanner;
    private int _toastVersion;
    private bool _chromeVisible = true;
    private Border? _optionsPanel;
    private ContentView? _optionsBackdrop;
    private readonly Label _ocrStatus = new() { TextColor = Colors.White, FontSize = 12,
        VerticalOptions = LayoutOptions.Center, IsVisible = false };
    private readonly Label _drawingNoticeLabel = new() { TextColor = NebulaTheme.AccentBannerText, FontSize = 12,
        VerticalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Border _drawingNoticeBanner;
    private IDispatcherTimer? _timer;
    private PdfTextExtractor? _extractor;
    private IReadOnlyList<PdfOutlineItem> _outline = Array.Empty<PdfOutlineItem>();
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
    private readonly ConcurrentDictionary<int, string> _pageTextCache = new();
    private const int MaxContinuousDomPages = 12;
    private readonly SortedDictionary<int, (PdfTextPage Page, PdfOcrResult? Ocr)> _continuousPages = new();
    private int _continuousFirstPage;
    private int _continuousLastPage;
    private int _streamGeneration;
    private bool _continuousAppending;
    private bool _continuousPrepending;
    private bool IsContinuousMode => _preferences.LayoutMode == ReaderLayoutMode.ContinuousVertical;
#if WINDOWS
    private Microsoft.UI.Xaml.UIElement? _keyboardWindowRoot;
    private bool _webView2KeyHooked;
#endif

    public PdfAdaptiveReaderPage(ILibraryDatabase database, IReaderSettingsService settings,
        PdfOcrService ocr, IFullScreenService fullScreenService)
    {
        _database = database;
        _settings = settings;
        _fullScreenService = fullScreenService;
        _ocr = ocr;
        Title = "Texto PDF";
        BackgroundColor = NebulaTheme.BgCanvas;
        Shell.SetNavBarIsVisible(this, false);
#if ANDROID
        SafeAreaEdges = new Microsoft.Maui.SafeAreaEdges(Microsoft.Maui.SafeAreaRegions.Container);
#endif
        _web.Navigating += (_, e) =>
        {
            if (e.Url is not { } url) return;
            if (url.Equals(TextWebInteraction.ImmersiveToggleUrl, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                Dispatcher.Dispatch(ToggleImmersiveChrome);
                return;
            }
            if (url.Equals(TextWebInteraction.ContinuousNeedNextUrl, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                Dispatcher.Dispatch(async () => await AppendNextContinuousPageAsync());
                return;
            }
            if (url.Equals(TextWebInteraction.ContinuousNeedPrevUrl, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                Dispatcher.Dispatch(async () => await PrependPrevContinuousPageAsync());
                return;
            }
            if (url.StartsWith(TextWebInteraction.ContinuousActivePagePrefix, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                var rawPage = url[TextWebInteraction.ContinuousActivePagePrefix.Length..];
                if (int.TryParse(rawPage, NumberStyles.Integer, CultureInfo.InvariantCulture, out var activePage))
                {
                    Dispatcher.Dispatch(async () => await OnContinuousActivePageChangedAsync(activePage));
                }
                return;
            }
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
        _ttsBar = new OfflineTtsBar(this);
        _notesPanel = new ReaderNotesPanel(_database, this, () => _book?.Id,
            LoadBookmarksAsync, OpenBookmarkAsync, OpenCommentAsync,
            note => $"Página {note.PageNumber}",
            OpenHighlightAsync, hl => $"Página {hl.PageNumber}",
            RefreshPageAnnotationsAsync,
            OpenDrawingOnOriginalPageAsync,
            showDrawingsTab: true,
            deleteBookmark: DeleteBookmarkAsync);

        var openOriginalDrawingBtn = new Button
        {
            Text = "Ver o editar en original",
            FontSize = 12,
            Padding = new Thickness(9, 4),
            HeightRequest = 34,
            MinimumHeightRequest = 34,
            CornerRadius = 10,
            BackgroundColor = NebulaTheme.NeonPurpleDeep,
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
            BackgroundColor = NebulaTheme.ControlSurface,
            Stroke = NebulaTheme.AccentBannerBorder,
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
        search.Clicked += async (_, _) => { SetChromeVisible(true); HideOptions(); _notesPanel.Hide(); await _selectionBar.ClearAsync(); _searchPanel.Show(); };
        _tocButton.IsVisible = false;
        _tocButton.Clicked += async (_, _) => await ChooseOutlineAsync();
        _optionsButton.Clicked += async (_, _) => await ToggleOptionsAsync();
        var header = new VerticalStackLayout { Spacing = 0 };
        header.Children.Add(TextReaderChrome.Header(_title, originalBack, _tocButton, search, _optionsButton));
        header.Children.Add(_ocrStatus);
        header.Children.Add(_drawingNoticeBanner);
        _header = header;

        _bookmarkButton.Clicked += async (_, _) => await TogglePageBookmarkAsync();
        _layoutMode.Clicked += async (_, _) => await ToggleReadingLayoutModeAsync();
        _theme.Clicked += async (_, _) => await ChangeStyleAsync(p =>
        {
            var nextTheme = p.GetEffectiveTextTheme() switch
            {
                TextReaderTheme.Light => TextReaderTheme.Dark,
                TextReaderTheme.Dark => TextReaderTheme.Sepia,
                _ => TextReaderTheme.Light
            };
            p.SetTextTheme(nextTheme);
        });
        _lineSpacing.Clicked += async (_, _) => await ChangeStyleAsync(p =>
            p.TextLineSpacing = p.TextLineSpacing switch
            {
                TextLineSpacing.Compact => TextLineSpacing.Comfortable,
                TextLineSpacing.Comfortable => TextLineSpacing.Spacious,
                _ => TextLineSpacing.Compact
            });
        _margins.Clicked += async (_, _) => await ChangeStyleAsync(p =>
            p.TextHorizontalMargins = p.TextHorizontalMargins switch
            {
                TextHorizontalMargins.Narrow => TextHorizontalMargins.Normal,
                TextHorizontalMargins.Normal => TextHorizontalMargins.Wide,
                _ => TextHorizontalMargins.Narrow
            });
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
        var reset = TextReaderChrome.Icon("nebula_reset_book.png", "Restablecer estilo tipográfico de este libro");
        reset.Clicked += async (_, _) => await ChangeStyleAsync(p =>
        {
            p.SetTextTheme(_settings.DefaultTextTheme);
            p.TextFontPercent = _settings.DefaultTextFontPercent;
            p.TextFontFamily = _settings.DefaultTextFontFamily;
            p.TextLineSpacing = _settings.DefaultTextLineSpacing;
            p.TextHorizontalMargins = _settings.DefaultTextHorizontalMargins;
        });
        _fullScreen.Clicked += (_, _) =>
        {
            _fullScreenService.ToggleFullScreen();
            SyncFullScreenButton();
        };
        _recognizeCurrent.Clicked += async (_, _) => await StartRecognitionAsync(document: false);
        _recognizeDocument.Clicked += async (_, _) => await StartRecognitionAsync(document: true);
        _cancelRecognition.Clicked += (_, _) => _ocrCancellation?.Cancel();
        _ttsButton.Clicked += async (_, _) => await StartTtsForCurrentPageAsync();
        _optionsPanel = TextReaderChrome.Options(original, notes, _bookmarkButton, _ttsButton, _layoutMode, _recognizeCurrent,
            _recognizeDocument, _cancelRecognition, _theme, smaller, larger, _family, _lineSpacing, _margins, reset, _fullScreen);
        var toolbar = new Grid();
        toolbar.Add(_optionsPanel);
        toolbar.Add(_selectionBar);
        toolbar.Add(_ttsBar);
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

        _toastBanner = new Border
        {
            IsVisible = false,
            InputTransparent = true,
            ZIndex = 30,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(16, 0, 16, 18),
            Padding = new Thickness(16, 9),
            BackgroundColor = NebulaTheme.Surface3,
            Stroke = NebulaTheme.NeonBorder,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Content = _toastLabel
        };

        _footer = TextReaderChrome.Navigation(_position, previous, next, _pageSlider);
        var root = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto),
            new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star),
            new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) } };
        root.Add(_header, 0, 0); root.Add(_searchPanel, 0, 1); root.Add(_web, 0, 2);
        root.Add(_optionsBackdrop, 0, 2);
        root.Add(_notesPanel, 0, 2);
        root.Add(_toastBanner, 0, 2);
        root.Add(toolbar, 0, 3); root.Add(_footer, 0, 4);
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
        if (_ttsBar.IsVisible) { _ttsBar.StopAndHide(); return true; }
        if (_notesPanel.IsVisible) { _notesPanel.Hide(); return true; }
        if (_searchPanel.IsVisible) { _searchPanel.Hide(); return true; }
        if (_selectionBar.IsVisible) { _ = _selectionBar.ClearAsync(); return true; }
        if (!_chromeVisible) { SetChromeVisible(true); return true; }
        return base.OnBackButtonPressed();
    }

    private void ToggleImmersiveChrome()
    {
        if (_optionsPanel?.IsVisible == true || _notesPanel.IsVisible || _searchPanel.IsExpanded || _selectionBar.IsVisible)
        {
            HideOptions();
            return;
        }
        SetChromeVisible(!_chromeVisible);
    }

    private void SetChromeVisible(bool visible)
    {
        _chromeVisible = visible;
        _header.IsVisible = visible;
        _footer.IsVisible = visible;
        if (!visible) HideOptions();
    }

    private void ShowToast(string message)
    {
        if (AppLifetime.IsShuttingDown || string.IsNullOrWhiteSpace(message)) return;
        var version = ++_toastVersion;
        _toastLabel.Text = message;
        _toastBanner.IsVisible = true;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(2200), () =>
        {
            if (!AppLifetime.IsShuttingDown && version == _toastVersion)
                _toastBanner.IsVisible = false;
        });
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

        var theme = _preferences.GetEffectiveTextTheme();
        var themeLabel = ReadingTextStyle.GetThemeLabel(theme);
        _theme.Text = $"Tema: {themeLabel}";
        _theme.ImageSource = theme == TextReaderTheme.Dark ? "nebula_filter_light.png" : "nebula_filter_night.png";
        TextReaderChrome.SetSelected(_theme, theme != TextReaderTheme.Light,
            $"Tema activo: {themeLabel}. Pulsa para cambiar",
            "Tema activo: Claro. Pulsa para cambiar a Oscuro o Sepia");

        var spacingLabel = ReadingTextStyle.GetLineSpacingLabel(_preferences.TextLineSpacing);
        _lineSpacing.Text = $"Interlineado: {spacingLabel}";
        SemanticProperties.SetDescription(_lineSpacing, $"Cambiar interlineado, activo: {spacingLabel}");
        ToolTipProperties.SetText(_lineSpacing, $"Interlineado: {spacingLabel}");

        var marginsLabel = ReadingTextStyle.GetMarginsLabel(_preferences.TextHorizontalMargins);
        _margins.Text = $"Márgenes: {marginsLabel}";
        SemanticProperties.SetDescription(_margins, $"Cambiar márgenes horizontales, activos: {marginsLabel}");
        ToolTipProperties.SetText(_margins, $"Márgenes: {marginsLabel}");

        var continuous = IsContinuousMode;
        _layoutMode.Text = continuous ? "Vista: Continua ↓" : "Vista: Por páginas";
        _layoutMode.ImageSource = continuous ? "nebula_layout_continuous.png" : "nebula_layout_single.png";
        TextReaderChrome.SetSelected(_layoutMode, continuous,
            "Lectura continua activa. Pulsa para cambiar a vista por páginas",
            "Vista por páginas activa. Pulsa para cambiar a lectura continua");
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        SetChromeVisible(true);
        SyncFullScreenButton();
#if WINDOWS
        AttachKeyboardShortcuts();
#endif
        if (_loaded) { _timer?.Start(); _selectionBar.Start(); return; }
        _loaded = true;
        try
        {
            if (_book == null) throw new InvalidOperationException("No se recibió el PDF.");
            _book = await _database.GetBookByIdAsync(_book.Id) ?? _book;
            _preferences = await _database.GetReaderPreferencesAsync(_book.Id) ??
                new BookReaderPreferences { BookId = _book.Id, LayoutMode = _settings.LayoutMode,
                    PageFitMode = _settings.PageFitMode, RightToLeftManga = _settings.RightToLeftMangaMode,
                    VisualFilter = _settings.VisualFilter, PreserveImagesInFilter = _settings.PreserveImagesInFilter,
                    TextNightMode = _settings.DefaultTextTheme == TextReaderTheme.Dark,
                    TextTheme = _settings.DefaultTextTheme,
                    TextLineSpacing = _settings.DefaultTextLineSpacing,
                    TextHorizontalMargins = _settings.DefaultTextHorizontalMargins,
                    TextFontPercent = _settings.DefaultTextFontPercent, TextFontFamily = _settings.DefaultTextFontFamily };
            _preferences.SetTextTheme(_preferences.GetEffectiveTextTheme());
            SyncFontButtonLabel();
            _extractor = await PdfTextExtractor.OpenAsync(_book.FilePath);
            _outline = await Task.Run(_extractor.ExtractOutline);
            _tocButton.IsVisible = _outline.Count > 0;
            try
            {
                using var document = OpenPdfStream(_book.FilePath);
                _documentHash = await PdfOcrCache.FingerprintAsync(document);
            }
            catch { _documentHash = null; }
            if (_pageNumber <= 0) _pageNumber = Math.Clamp(_book.CurrentPage, 1, _extractor.PageCount);
            _readingSessions = await _database.GetReadingSessionsAsync();
            _sessionTracker = new ReadingSessionTracker(_book.Id, _pageNumber, LibraryBrowseService.GetProgress(_book));
            _timer = Dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(2);
            _timer.Tick += async (_, _) =>
            {
                if (_book != null)
                    _sessionTracker?.RecordActivity(_pageNumber, LibraryBrowseService.GetProgress(_book));
                await PersistPositionAsync();
            };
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
#if WINDOWS
        DetachKeyboardShortcuts();
#endif
        CancelPageJump();
        _pageLoadCancellation?.Cancel();
        if (!_returningToOriginal) await _searchNavigation;
        _ocrCancellation?.Cancel();
        _timer?.Stop();
        _selectionBar.Stop();
        _ttsBar.StopAndHide();
        HideOptions();
        _searchPanel.Hide();
        _notesPanel.Hide();
        await _pageLoadGate.WaitAsync();
        _pageLoadGate.Release();
        await PersistPositionAsync(force: true);
        if (_sessionTracker?.BuildSession() is { } completedSession)
        {
            try { await _database.SaveReadingSessionAsync(completedSession); } catch { }
        }
        _sessionTracker = null;
        if (!_returningToOriginal && _book != null) await ((_originalReader ?? FindOriginalReader())?.GoToPdfPageAsync(_pageNumber,
            _book.PdfTextOffset, _book.PdfScrollFraction) ?? Task.CompletedTask);
        _extractor?.Dispose();
        _extractor = null;
        _imagePageSource?.Dispose();
        _imagePageSource = null;
        _continuousPages.Clear();
        _continuousFirstPage = 0;
        _continuousLastPage = 0;
        _pageTextCache.Clear();
        base.OnDisappearing();
    }

    private async Task<(PdfTextPage Page, PdfOcrResult? Ocr)> LoadAdaptivePageDataAsync(
        PdfTextExtractor extractor, int pageNumber, CancellationToken ct)
    {
        var page = await Task.Run(() => extractor.ExtractPage(pageNumber), ct);
        ct.ThrowIfCancellationRequested();
        PdfOcrResult? ocrResult = null;
        if (PdfOcrPageComposer.NeedsOcr(page))
        {
            ocrResult = await LoadCachedRecognitionAsync(pageNumber, ct);
            if (ocrResult != null) page = PdfOcrPageComposer.WithRecognizedText(page, ocrResult);
        }
        if (!page.HasText)
        {
            try
            {
                if (_book == null) throw new InvalidOperationException("No se recibió el PDF.");
                _imagePageSource ??= await PdfBookSource.OpenAsync(_book.FilePath, _book.Title, ct);
                using var bitmap = await _imagePageSource.GetPageBitmapAsync(pageNumber - 1, 1600, ct);
                var imageData = await Task.Run(() =>
                {
                    using var encoded = bitmap?.Encode(SKEncodedImageFormat.Jpeg, 88);
                    return encoded?.ToArray();
                }, ct);
                if (imageData != null)
                    page = page with { Images = [new PdfImageElement(imageData, 0, 0,
                        page.Width, page.Height, "image/jpeg")] };
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // Embedded images may still provide a readable page; otherwise use the original.
            }
        }
        if (page.HasText)
            _pageTextCache[pageNumber] = string.Concat(page.Text.Select(block => block.Text));
        return (page, ocrResult);
    }

    private async Task OpenPageAsync(int pageNumber, int offset = 0, double fraction = 0)
    {
        var extractor = _extractor;
        if (extractor == null || pageNumber < 1 || pageNumber > extractor.PageCount) return;
        await _selectionBar.ClearAsync();
        if (pageNumber != _pageNumber) _ttsBar.StopAndHide();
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
                _streamGeneration++;
                var (page, ocrResult) = await LoadAdaptivePageDataAsync(extractor, pageNumber, cancellation.Token);
                returnToOriginal = !page.HasText && page.Images.Count == 0;
                cancellation.Token.ThrowIfCancellationRequested();
                if (!_loaded) return;

                _continuousPages.Clear();
                _continuousFirstPage = pageNumber;
                _continuousLastPage = pageNumber;
                _continuousAppending = false;
                _continuousPrepending = false;

                if (!returnToOriginal && IsContinuousMode)
                {
                    _continuousPages[pageNumber] = (page, ocrResult);
                    if (pageNumber < extractor.PageCount)
                    {
                        try
                        {
                            var nextData = await LoadAdaptivePageDataAsync(extractor, pageNumber + 1, cancellation.Token);
                            if (nextData.Page.HasText || nextData.Page.Images.Count > 0)
                            {
                                _continuousPages[pageNumber + 1] = nextData;
                                _continuousLastPage = pageNumber + 1;
                            }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { /* La siguiente página se cargará al desplazar. */ }
                    }
                }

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
                if (!returnToOriginal) await RenderPageAsync(cancellation.Token);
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
        var eta = _book != null
            ? ReadingStatsService.FormatRemainingTime(ReadingStatsService.EstimateRemainingTime(_book, _readingSessions))
            : null;
        _position.Text = string.IsNullOrWhiteSpace(eta)
            ? $"Página {_pageNumber}/{_extractor.PageCount}"
            : $"Página {_pageNumber}/{_extractor.PageCount} · {eta}";
    }

    private async Task StartTtsForCurrentPageAsync()
    {
        HideOptions();
        string? text = null;
        if (_pageData is { HasText: true })
        {
            text = string.Join("\n\n", _pageData.Text.Select(b => b.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
        }
        else if (_ocrResult is { Lines.Count: > 0 })
        {
            text = string.Join("\n", _ocrResult.Lines.Select(l => l.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
        }
        await _ttsBar.StartReadingAsync(text);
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
            if (IsContinuousMode && _ready && _continuousPages.ContainsKey(target))
            {
                await ScrollToLoadedContinuousPageAsync(target, offset: 0);
                if (generation == _pageJumpGeneration && _loaded && _pageNumber == target)
                    await PersistStartAsync();
                return;
            }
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
                _pageTextCache.TryRemove(pageNumber, out _);
                if (!document && _pageData?.Number == pageNumber)
                {
                    _ocrResult = result;
                    _pageData = PdfOcrPageComposer.WithRecognizedText(_pageData, result);
                    _pageTextCache[pageNumber] = string.Concat(_pageData.Text.Select(block => block.Text));
                    _recognizeCurrent.IsVisible = false;
                    _pendingOffset = 0;
                    _pendingFraction = 0;
                    await RenderPageAsync(cancellation.Token);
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

    private async Task RenderPageAsync(CancellationToken ct = default)
    {
        var pageData = _pageData;
        if (pageData == null) return;
        _ready = false;
        _web.BackgroundColor = Color.FromArgb(ReadingTextStyle.GetCanvasColorHex(_preferences));
        var prefsSnapshot = new BookReaderPreferences
        {
            BookId = _preferences.BookId,
            TextNightMode = _preferences.TextNightMode,
            TextTheme = _preferences.GetEffectiveTextTheme(),
            TextLineSpacing = _preferences.TextLineSpacing,
            TextHorizontalMargins = _preferences.TextHorizontalMargins,
            TextFontPercent = _preferences.TextFontPercent,
            TextFontFamily = _preferences.TextFontFamily
        };
        var continuousSnapshot = IsContinuousMode && _continuousPages.Count > 0
            ? _continuousPages.Values.Select(entry => entry.Page).ToArray()
            : null;
        var html = await Task.Run(() => continuousSnapshot != null
            ? PdfAdaptiveHtmlBuilder.BuildContinuousDocument(continuousSnapshot, prefsSnapshot)
            : PdfAdaptiveHtmlBuilder.Build(pageData, prefsSnapshot), ct);
        if (!_loaded || !ReferenceEquals(_pageData, pageData)) return;
        _web.Source = new HtmlWebViewSource { Html = html };
    }

    private async void OnNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success) return;
        await Task.Delay(150);
        await RestorePositionAsync(_pendingOffset, _pendingFraction);
        await Task.Delay(150);
        await RestorePositionAsync(_pendingOffset, _pendingFraction);
        _ready = true;
        await TextWebInteraction.InstallImmersiveTapHandlerAsync(_web);
        if (IsContinuousMode)
        {
            await InstallContinuousScrollBridgeAsync();
        }
        await SyncPageBookmarkButtonAsync();
        await RefreshPageAnnotationsAsync();
        if (_pendingSearchHit is { } hit)
        {
            var hitPage = hit.UnitIndex + 1;
            if (hitPage == _pageNumber || (IsContinuousMode && _continuousPages.ContainsKey(hitPage)))
            {
                await TextWebInteraction.HighlightAsync(_web, hit.TextOffset, hit.Length,
                    IsContinuousMode ? hitPage : null);
                _pendingSearchHit = null;
            }
        }
        if (IsContinuousMode)
        {
            try { await _web.EvaluateJavaScriptAsync("window.__nebulaContinuousCheck?.();true"); }
            catch { }
        }
    }

    private async Task InstallContinuousScrollBridgeAsync()
    {
        var activePage = _pageNumber;
        var script = "(() => {" +
            "if(window.__nebulaContinuousInstalled){window.__nebulaContinuousResetFlags?.();return true;}" +
            "window.__nebulaContinuousInstalled=true;" +
            $"let lastReportedPage={activePage};let nextPending=false;let prevPending=false;let raf=0;" +
            "window.__nebulaContinuousResetFlags=()=>{nextPending=false;prevPending=false;};" +
            "window.__nebulaContinuousSetReported=(p)=>{lastReportedPage=p;};" +
            "window.__nebulaContinuousCheck=()=>{" +
            "const sections=document.querySelectorAll('section.nebula-pdf-page[data-page]');if(!sections.length)return;" +
            "let active=parseInt(sections[0].dataset.page,10);" +
            "for(let i=0;i<sections.length;i++){const r=sections[i].getBoundingClientRect();" +
            "if(r.top<=110&&r.bottom>48){active=parseInt(sections[i].dataset.page,10);break;}" +
            "if(r.top<=110)active=parseInt(sections[i].dataset.page,10);}" +
            "if(Number.isFinite(active)&&active!==lastReportedPage){lastReportedPage=active;" +
            $"window.location.href='{TextWebInteraction.ContinuousActivePagePrefix}'+active;return;}}" +
            "const scrollTop=window.scrollY||document.documentElement.scrollTop||document.body.scrollTop||0;" +
            "const docHeight=Math.max(document.documentElement.scrollHeight,document.body.scrollHeight);" +
            "const distBottom=docHeight-(scrollTop+window.innerHeight);" +
            "if(!nextPending&&distBottom<Math.max(600,window.innerHeight*1.5)){nextPending=true;" +
            $"window.location.href='{TextWebInteraction.ContinuousNeedNextUrl}';return;}}" +
            "if(!prevPending&&scrollTop<Math.max(220,window.innerHeight*0.4)){prevPending=true;" +
            $"window.location.href='{TextWebInteraction.ContinuousNeedPrevUrl}';}};" +
            "};" +
            "window.addEventListener('scroll',()=>{if(raf)return;raf=requestAnimationFrame(()=>{raf=0;window.__nebulaContinuousCheck();});},{passive:true});" +
            "return true;})()";
        try { await _web.EvaluateJavaScriptAsync(script); }
        catch { }
    }

    private async Task AppendNextContinuousPageAsync()
    {
        if (!IsContinuousMode || !_loaded || !_ready || _extractor == null || _continuousAppending) return;
        var nextPage = _continuousLastPage + 1;
        if (nextPage > _extractor.PageCount)
        {
            try { await _web.EvaluateJavaScriptAsync("window.__nebulaContinuousResetFlags?.();true"); } catch { }
            return;
        }

        _continuousAppending = true;
        var gen = _streamGeneration;
        try
        {
            (PdfTextPage Page, PdfOcrResult? Ocr) loaded;
            await _pageLoadGate.WaitAsync();
            try
            {
                if (!_loaded || !IsContinuousMode || gen != _streamGeneration || _extractor == null) return;
                loaded = await LoadAdaptivePageDataAsync(_extractor, nextPage, CancellationToken.None);
            }
            finally { _pageLoadGate.Release(); }

            if (!_loaded || !IsContinuousMode || gen != _streamGeneration) return;
            var fragment = await Task.Run(() => PdfAdaptiveHtmlBuilder.BuildContinuousPageFragment(loaded.Page));
            if (!_loaded || !IsContinuousMode || gen != _streamGeneration) return;

            var pageToTrim = _continuousPages.Count >= MaxContinuousDomPages && _continuousFirstPage < _pageNumber - 1
                ? _continuousFirstPage : 0;

            var script = "(() => {" +
                "const stream=document.getElementById('nebula-stream');if(!stream)return false;" +
                $"if(!stream.querySelector('section.nebula-pdf-page[data-page=\"{nextPage}\"]')){{stream.insertAdjacentHTML('beforeend',{JsonSerializer.Serialize(fragment)});}}" +
                (pageToTrim > 0
                    ? $"const oldSec=stream.querySelector('section.nebula-pdf-page[data-page=\"{pageToTrim}\"]');" +
                      $"const oldDiv=stream.querySelector('.nebula-page-divider[data-divider-page=\"{pageToTrim}\"]');" +
                      "if(oldSec){const before=document.documentElement.scrollHeight;if(oldDiv)oldDiv.remove();oldSec.remove();" +
                      "const delta=before-document.documentElement.scrollHeight;if(delta>0)window.scrollBy(0,-delta);}"
                    : "") +
                "window.__nebulaContinuousResetFlags?.();return true;})()";

            await _web.EvaluateJavaScriptAsync(script);
            _continuousPages[nextPage] = loaded;
            _continuousLastPage = Math.Max(_continuousLastPage, nextPage);
            if (pageToTrim > 0)
            {
                _continuousPages.Remove(pageToTrim);
                _continuousFirstPage = _continuousPages.Keys.First();
            }

            await RefreshPageAnnotationsForSinglePageAsync(nextPage);
            try { await _web.EvaluateJavaScriptAsync("window.__nebulaContinuousCheck?.();true"); } catch { }
        }
        catch { }
        finally
        {
            _continuousAppending = false;
        }
    }

    private async Task PrependPrevContinuousPageAsync()
    {
        if (!IsContinuousMode || !_loaded || !_ready || _extractor == null || _continuousPrepending) return;
        var prevPage = _continuousFirstPage - 1;
        if (prevPage < 1)
        {
            try { await _web.EvaluateJavaScriptAsync("window.__nebulaContinuousResetFlags?.();true"); } catch { }
            return;
        }

        _continuousPrepending = true;
        var gen = _streamGeneration;
        try
        {
            (PdfTextPage Page, PdfOcrResult? Ocr) loaded;
            await _pageLoadGate.WaitAsync();
            try
            {
                if (!_loaded || !IsContinuousMode || gen != _streamGeneration || _extractor == null) return;
                loaded = await LoadAdaptivePageDataAsync(_extractor, prevPage, CancellationToken.None);
            }
            finally { _pageLoadGate.Release(); }

            if (!_loaded || !IsContinuousMode || gen != _streamGeneration) return;
            var fragment = await Task.Run(() => PdfAdaptiveHtmlBuilder.BuildContinuousPageFragment(loaded.Page));
            if (!_loaded || !IsContinuousMode || gen != _streamGeneration) return;

            var pageToTrim = _continuousPages.Count >= MaxContinuousDomPages && _continuousLastPage > _pageNumber + 1
                ? _continuousLastPage : 0;

            var script = "(() => {" +
                "const stream=document.getElementById('nebula-stream');if(!stream)return false;" +
                $"if(!stream.querySelector('section.nebula-pdf-page[data-page=\"{prevPage}\"]')){{const before=document.documentElement.scrollHeight;" +
                $"stream.insertAdjacentHTML('afterbegin',{JsonSerializer.Serialize(fragment)});" +
                "const delta=document.documentElement.scrollHeight-before;if(delta>0)window.scrollBy(0,delta);}" +
                (pageToTrim > 0
                    ? $"const oldSec=stream.querySelector('section.nebula-pdf-page[data-page=\"{pageToTrim}\"]');" +
                      $"const oldDiv=stream.querySelector('.nebula-page-divider[data-divider-page=\"{pageToTrim}\"]');" +
                      "if(oldDiv)oldDiv.remove();if(oldSec)oldSec.remove();"
                    : "") +
                "window.__nebulaContinuousResetFlags?.();return true;})()";

            await _web.EvaluateJavaScriptAsync(script);
            _continuousPages[prevPage] = loaded;
            _continuousFirstPage = Math.Min(_continuousFirstPage, prevPage);
            if (pageToTrim > 0)
            {
                _continuousPages.Remove(pageToTrim);
                _continuousLastPage = _continuousPages.Keys.Last();
            }

            await RefreshPageAnnotationsForSinglePageAsync(prevPage);
        }
        catch { }
        finally
        {
            _continuousPrepending = false;
        }
    }

    private async Task OnContinuousActivePageChangedAsync(int activePage)
    {
        if (!IsContinuousMode || !_loaded || activePage == _pageNumber ||
            !_continuousPages.TryGetValue(activePage, out var entry))
        {
            return;
        }

        _pageNumber = activePage;
        _pageData = entry.Page;
        _ocrResult = entry.Ocr;
        if (_ocrCancellation == null) _ocrStatus.IsVisible = entry.Ocr != null;
        if (entry.Ocr != null)
            _ocrStatus.Text = $"Texto reconocido ({entry.Ocr.Language}); revísalo, puede contener errores.";
        _recognizeCurrent.IsVisible = entry.Ocr == null && PdfOcrPageComposer.NeedsOcr(entry.Page);
        SyncPageSlider();
        await SyncPageBookmarkButtonAsync();
        await UpdateDrawingNoticeBannerAsync();
        if (_book != null)
            _sessionTracker?.RecordActivity(_pageNumber, LibraryBrowseService.GetProgress(_book));
    }

    private async Task ScrollToLoadedContinuousPageAsync(int targetPage, int offset = 0)
    {
        if (!_continuousPages.TryGetValue(targetPage, out var entry)) return;
        _pageNumber = targetPage;
        _pageData = entry.Page;
        _ocrResult = entry.Ocr;
        if (_ocrCancellation == null) _ocrStatus.IsVisible = entry.Ocr != null;
        if (entry.Ocr != null)
            _ocrStatus.Text = $"Texto reconocido ({entry.Ocr.Language}); revísalo, puede contener errores.";
        _recognizeCurrent.IsVisible = entry.Ocr == null && PdfOcrPageComposer.NeedsOcr(entry.Page);
        SyncPageSlider();
        try { await _web.EvaluateJavaScriptAsync($"window.__nebulaContinuousSetReported?.({targetPage});true"); } catch { }
        await RestorePositionAsync(offset, 0);
        await SyncPageBookmarkButtonAsync();
        await UpdateDrawingNoticeBannerAsync();
    }

    private async Task ToggleReadingLayoutModeAsync()
    {
        if (_book == null) return;
        var (offset, fraction) = await ReadPositionAsync(force: true);
        _preferences.LayoutMode = IsContinuousMode
            ? ReaderLayoutMode.SinglePage
            : ReaderLayoutMode.ContinuousVertical;
        SyncFontButtonLabel();
        await _database.SaveReaderPreferencesAsync(_preferences);
        ShowToast(IsContinuousMode ? "Lectura continua activada" : "Vista por páginas activada");
        await OpenPageAsync(_pageNumber, offset, fraction);
    }

    private async Task SearchDocumentAsync(string term, IProgress<DocumentSearchProgress> progress,
        CancellationToken cancellationToken)
    {
        if (_book == null || _extractor == null) return;
        var pageCount = _extractor.PageCount;
        var filePath = _book.FilePath;
        PdfTextExtractor? lazySource = null;
        try
        {
            await DocumentTextSearch.SearchAsync(pageCount,
                async (index, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    var pageNum = index + 1;
                    if (_pageTextCache.TryGetValue(pageNum, out var cachedText))
                        return cachedText;

                    lazySource ??= await Task.Run(() => PdfTextExtractor.OpenAsync(filePath, token), token);
                    var page = lazySource.ExtractPage(pageNum, includeImages: false);
                    string text;
                    if (PdfOcrPageComposer.NeedsOcr(page))
                    {
                        var cached = await LoadCachedRecognitionAsync(pageNum, token);
                        text = cached != null
                            ? string.Concat(PdfOcrPageComposer.OrderReadingLines(cached.Lines, page.Width)
                                .Select(line => line.Text))
                            : string.Concat(page.Text.Select(block => block.Text));
                    }
                    else
                    {
                        text = string.Concat(page.Text.Select(block => block.Text));
                    }

                    _pageTextCache[pageNum] = text;
                    return text;
                }, term, progress, cancellationToken);
        }
        finally
        {
            lazySource?.Dispose();
        }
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
        var hitPage = hit.UnitIndex + 1;
        if (IsContinuousMode && _ready && _continuousPages.ContainsKey(hitPage))
        {
            await ScrollToLoadedContinuousPageAsync(hitPage, hit.TextOffset);
            await TextWebInteraction.HighlightAsync(_web, hit.TextOffset, hit.Length, hitPage);
            _pendingSearchHit = null;
            if (generation == _pageJumpGeneration && _loaded && _pageNumber == hitPage)
                await PersistStartAsync(hit.TextOffset);
            return;
        }
        await OpenPageAsync(hitPage, hit.TextOffset);
        if (generation == _pageJumpGeneration && _loaded && _pageNumber == hitPage)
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
        if (IsContinuousMode && _ready && _continuousPages.ContainsKey(target))
        {
            await ScrollToLoadedContinuousPageAsync(target, offset: 0);
            if (generation == _pageJumpGeneration && _loaded && _pageNumber == target)
                await PersistStartAsync();
            return;
        }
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

    private async Task DeleteBookmarkAsync(ReaderNoteBookmark bookmark)
    {
        if (_book == null) return;
        await _database.SetBookmarkAsync(_book.Id, bookmark.PageNumber, false);
        await SyncPageBookmarkButtonAsync();
    }

    private async Task SyncPageBookmarkButtonAsync()
    {
        if (_book == null || _pageNumber <= 0) return;
        var marks = await _database.GetBookmarkedPagesAsync(_book.Id);
        var active = marks.Contains(_pageNumber);
        _bookmarkButton.ImageSource = active ? "nebula_bookmark_remove.png" : "nebula_bookmark_add.png";
        TextReaderChrome.SetSelected(_bookmarkButton, active,
            "Quitar marcador de esta página",
            "Guardar marcador en esta página");
    }

    private async Task TogglePageBookmarkAsync()
    {
        if (_book == null || _pageNumber <= 0) return;
        var marks = await _database.GetBookmarkedPagesAsync(_book.Id);
        var add = !marks.Contains(_pageNumber);
        await _database.SetBookmarkAsync(_book.Id, _pageNumber, add);
        await SyncPageBookmarkButtonAsync();
        ShowToast(add ? $"Marcador guardado (Página {_pageNumber})" : $"Marcador quitado (Página {_pageNumber})");
    }

    private async Task OpenBookmarkAsync(ReaderNoteBookmark bookmark)
    {
        CancelPageJump();
        var generation = _pageJumpGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _pageJumpGeneration || !_loaded) return;
        if (IsContinuousMode && _ready && _continuousPages.ContainsKey(bookmark.PageNumber))
        {
            await ScrollToLoadedContinuousPageAsync(bookmark.PageNumber, offset: 0);
            if (generation == _pageJumpGeneration && _loaded && _pageNumber == bookmark.PageNumber)
                await PersistStartAsync();
            return;
        }
        await OpenPageAsync(bookmark.PageNumber);
        if (generation == _pageJumpGeneration && _loaded && _pageNumber == bookmark.PageNumber)
            await PersistStartAsync();
    }

    private (int PageNumber, PdfTextPage? Page, PdfOcrResult? Ocr) ResolvePageContext(int? preferredPage)
    {
        var pageNum = preferredPage is > 0 ? preferredPage.Value : _pageNumber;
        if (IsContinuousMode && _continuousPages.TryGetValue(pageNum, out var entry))
            return (pageNum, entry.Page, entry.Ocr);
        return (pageNum, _pageData, _ocrResult);
    }

    private async Task AddCommentAsync(TextWebInteraction.SelectionAnchor anchor)
    {
        var (targetPage, pageData, ocrResult) = ResolvePageContext(anchor.PageNumber);
        if (_book == null || pageData == null) return;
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
        for (var index = 0; index < pageData.Text.Count; index++)
        {
            var end = sum + pageData.Text[index].Text.Length;
            if (first < 0 && anchor.Start < end) first = index;
            if (anchor.Start + anchor.Length <= end) { last = index; break; }
            sum = end;
        }
        if (first < 0) return;
        if (last < 0) last = pageData.Text.Count - 1;
        var blocks = pageData.Text.Skip(first).Take(last - first + 1).ToArray();
        var precise = ocrResult == null ? null : PdfOcrPageComposer.BoundsForRange(ocrResult,
            anchor.Start, anchor.Length);
        await _database.SaveFragmentCommentAsync(new FragmentComment
        {
            BookId = _book.Id, Format = BookFormat.Pdf, PageNumber = targetPage,
            TextOffset = anchor.Start, Quote = anchor.Quote, AnchorText = anchor.AnchorText,
            Prefix = anchor.Prefix, Suffix = anchor.Suffix, Comment = comment.Trim(),
            PdfLeft = precise?.Left ?? blocks.Min(block => block.Left),
            PdfBottom = precise?.Bottom ?? blocks.Min(block => block.Bottom),
            PdfRight = precise?.Right ?? blocks.Max(block => block.Right),
            PdfTop = precise?.Top ?? blocks.Max(block => block.Top)
        });
        await _selectionBar.ClearAsync();
        await RefreshPageAnnotationsForSinglePageAsync(targetPage);
    }

    private async Task<TextHighlight?> FindOverlappingHighlightAsync(TextWebInteraction.SelectionAnchor anchor)
    {
        if (_book == null) return null;
        var targetPage = anchor.PageNumber ?? _pageNumber;
        var highlights = (await _database.GetTextHighlightsAsync(_book.Id))
            .Where(h => h.Format == BookFormat.Pdf && h.PageNumber == targetPage).ToList();
        if (highlights.Count == 0) return null;
        var direct = PdfSelectionGeometry.FindOverlappingHighlight(highlights, targetPage, anchor.Start, anchor.Length);
        if (direct != null) return direct;
        var bodyText = await TextWebInteraction.ReadBodyTextAsync(_web, IsContinuousMode ? targetPage : null);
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
        var (targetPage, pageData, ocrResult) = ResolvePageContext(anchor.PageNumber);
        if (_book == null || pageData == null) return;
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
            await RefreshPageAnnotationsForSinglePageAsync(existing.PageNumber);
            return;
        }

        IReadOnlyList<PdfRectBox> boxes = [];
        try
        {
            PdfPageTextMap? map = null;
            if (ocrResult != null)
                map = PdfPageTextMap.FromOcr(pageData.Width, pageData.Height, ocrResult);
            else if (_extractor != null)
                map = await Task.Run(() => _extractor.ExtractTextMap(targetPage));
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
            for (var index = 0; index < pageData.Text.Count; index++)
            {
                var end = sum + pageData.Text[index].Text.Length;
                if (first < 0 && anchor.Start < end) first = index;
                if (anchor.Start + anchor.Length <= end) { last = index; break; }
                sum = end;
            }
            if (first >= 0)
            {
                if (last < 0) last = pageData.Text.Count - 1;
                var blocks = pageData.Text.Skip(first).Take(last - first + 1).ToArray();
                var precise = ocrResult == null ? null : PdfOcrPageComposer.BoundsForRange(ocrResult,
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
            PageNumber = targetPage,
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
        await RefreshPageAnnotationsForSinglePageAsync(targetPage);
    }

    private async Task DeleteHighlightAsync(TextHighlight highlight)
    {
        if (_book == null) return;
        await _database.DeleteTextHighlightAsync(_book.Id, highlight.Id);
        await RefreshPageAnnotationsForSinglePageAsync(highlight.PageNumber);
    }

    private async Task RefreshPageAnnotationsAsync()
    {
        if (!_ready || _book == null) return;
        if (IsContinuousMode && _continuousPages.Count > 0)
        {
            foreach (var pageNum in _continuousPages.Keys.ToArray())
            {
                await RefreshPageAnnotationsForSinglePageAsync(pageNum);
            }
        }
        else
        {
            await RefreshPageAnnotationsForSinglePageAsync(_pageNumber);
        }
        await UpdateDrawingNoticeBannerAsync();
    }

    private async Task RefreshPageAnnotationsForSinglePageAsync(int pageNumber)
    {
        if (!_ready || _book == null) return;
        int? scopePage = IsContinuousMode ? pageNumber : null;
        var bodyText = await TextWebInteraction.ReadBodyTextAsync(_web, scopePage);
        if (string.IsNullOrEmpty(bodyText)) return;

        var spans = new List<TextWebInteraction.WebHighlightSpan>();
        var highlights = (await _database.GetTextHighlightsAsync(_book.Id))
            .Where(h => h.Format == BookFormat.Pdf && h.PageNumber == pageNumber);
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
            .Where(c => c.Format == BookFormat.Pdf && c.PageNumber == pageNumber);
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
        await TextWebInteraction.RenderAnnotationsAsync(_web, spans, scopePage);
    }

    private async Task UpdateDrawingNoticeBannerAsync()
    {
        if (_book == null || _pageNumber < 1)
        {
            _drawingNoticeBanner.IsVisible = false;
            return;
        }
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
        var (offset, fraction) = await ReadPositionAsync(force: true);
        var previousFont = _preferences.TextFontFamily;
        change(_preferences);
        _preferences.SetTextTheme(_preferences.GetEffectiveTextTheme());
        SyncFontButtonLabel();
        await _database.SaveReaderPreferencesAsync(_preferences);
        _pendingOffset = offset;
        _pendingFraction = fraction;
        var fontChanged = _preferences.TextFontFamily != previousFont;
        var themeCss = ReadingTextStyle.BuildThemeAndTypeCss(_preferences);
        var fontUpdateJs = fontChanged
            ? "let ff=document.getElementById('nebula-font-face');" +
              "if(!ff){ff=document.createElement('style');ff.id='nebula-font-face';document.head.appendChild(ff);}" +
              $"ff.textContent={JsonSerializer.Serialize(ReadingTextStyle.BuildFontFaceCss(_preferences))};"
            : "";
        var script = "(() => {" + fontUpdateJs +
            "let style=document.getElementById('nebula-reader-style');" +
            "if(!style){style=document.createElement('style');style.id='nebula-reader-style';document.head.appendChild(style);}" +
            $"style.textContent={JsonSerializer.Serialize(themeCss)};" +
            "window.__nebulaLastPosY=null;window.__nebulaLastPosVal=null;return true;})()";
        try { await _web.EvaluateJavaScriptAsync(script); }
        catch { await RenderPageAsync(); }
        _web.BackgroundColor = Color.FromArgb(ReadingTextStyle.GetCanvasColorHex(_preferences));
        await Task.Delay(80);
        await RefreshPageAnnotationsAsync();
        if (offset > 0 || fraction > .001) await RestorePositionAsync(offset, fraction);
        var updated = await ReadPositionAsync(force: true);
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
            var (offset, fraction) = await ReadPositionAsync(force);
            if (!force && _lastSavedPage == _pageNumber && _lastSavedOffset == offset &&
                Math.Abs(_lastSavedFraction - fraction) < .002) return;
            await PersistStartAsync(offset, fraction);
        }
        finally { _saveLock.Release(); }
    }

    private async Task<(int Offset, double Fraction)> ReadPositionAsync(bool force = false)
    {
        if (!_ready) return (_pendingOffset, _pendingFraction);
        var rootExpr = IsContinuousMode
            ? $"document.querySelector('section.nebula-pdf-page[data-page=\"{_pageNumber}\"]')||document.body"
            : "document.body";
        var script = "(() => {const y=window.scrollY||document.documentElement.scrollTop||document.body.scrollTop||0;" +
            "const yKey=Math.round(y);" +
            $"const root={rootExpr};" +
            (force ? "" : "if(window.__nebulaLastPosY===yKey&&window.__nebulaLastPosRoot===root&&window.__nebulaLastPosVal){return window.__nebulaLastPosVal;}") +
            "let fraction=0;if(root===document.body){const h=Math.max(0,Math.max(document.documentElement.scrollHeight,document.body.scrollHeight)-innerHeight);fraction=h>0?Math.min(1,Math.max(0,y/h)):0;}" +
            "else{const r=root.getBoundingClientRect();const h=Math.max(1,r.height);fraction=Math.min(1,Math.max(0,(-r.top)/h));}" +
            "const caret=document.caretRangeFromPoint?.(innerWidth/2,24)||document.caretPositionFromPoint?.(innerWidth/2,24);" +
            "let offset=0;if(caret){const target=caret.startContainer||caret.offsetNode;const inner=caret.startOffset??caret.offset??0;" +
            "if(root.contains(target)){let sum=0;const walk=document.createTreeWalker(root,NodeFilter.SHOW_TEXT);while(walk.nextNode()){if(walk.currentNode===target){offset=sum+inner;break;}sum+=walk.currentNode.length;}}}" +
            "const res=offset+':'+fraction;window.__nebulaLastPosY=yKey;window.__nebulaLastPosRoot=root;window.__nebulaLastPosVal=res;return res;})()";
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
        var rootExpr = IsContinuousMode
            ? $"document.querySelector('section.nebula-pdf-page[data-page=\"{_pageNumber}\"]')||document.body"
            : "document.body";
        var script = $"(() => {{window.__nebulaLastPosY=null;window.__nebulaLastPosVal=null;const root={rootExpr};" +
            $"const targetOffset={Math.Max(0, offset)};const fraction={fraction.ToString(CultureInfo.InvariantCulture)};" +
            "if(targetOffset>0){let sum=0;const walk=document.createTreeWalker(root,NodeFilter.SHOW_TEXT);" +
            "while(walk.nextNode()){const node=walk.currentNode;if(sum+node.length>=targetOffset){" +
            "const range=document.createRange();range.setStart(node,Math.min(node.length,targetOffset-sum));" +
            "range.collapse(true);const rect=range.getBoundingClientRect();window.scrollTo(0,rect.top+window.scrollY-24);return true;}sum+=node.length;}}" +
            "if(root===document.body){window.scrollTo(0,fraction*Math.max(0,document.documentElement.scrollHeight-innerHeight));return true;}" +
            "const rect=root.getBoundingClientRect();const top=rect.top+window.scrollY-16;" +
            "window.scrollTo(0,Math.max(0,top+fraction*Math.max(0,rect.height-innerHeight*0.3)));return true;})()";
        try { await _web.EvaluateJavaScriptAsync(script); }
        catch { /* The page remains readable if the WebView cannot restore its exact position. */ }
    }

    private async Task ChooseOutlineAsync()
    {
        if (_outline.Count == 0) return;
        HideOptions();
        _notesPanel.Hide();
        await _selectionBar.ClearAsync();

        var allItems = _outline;
        var chosen = await NebulaDialog.ShowCustomAsync<PdfOutlineItem?>(
            this,
            "ÍNDICE PDF",
            $"Índice ({allItems.Count})",
            allItems.Count > 15 ? "Filtra por título o número de página." : null,
            buildBody: close =>
            {
                var visible = new System.Collections.ObjectModel.ObservableCollection<PdfOutlineItem>(allItems);
                var searchEntry = new Entry
                {
                    Placeholder = "Filtrar secciones…",
                    PlaceholderColor = NebulaTheme.TextMuted,
                    TextColor = NebulaTheme.TextPrimary,
                    BackgroundColor = NebulaTheme.Surface2,
                    HeightRequest = 42,
                    ClearButtonVisibility = ClearButtonVisibility.WhileEditing
                };
                SemanticProperties.SetDescription(searchEntry, "Filtrar secciones del índice PDF");
                searchEntry.TextChanged += (_, args) =>
                {
                    var q = args.NewTextValue?.Trim() ?? string.Empty;
                    visible.Clear();
                    foreach (var item in allItems)
                    {
                        if (q.Length == 0 ||
                            item.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            item.PageNumber.ToString().Contains(q, StringComparison.Ordinal))
                        {
                            visible.Add(item);
                        }
                    }
                };

                var list = new CollectionView
                {
                    ItemsSource = visible,
                    SelectionMode = SelectionMode.Single,
                    HeightRequest = 340,
                    ItemSizingStrategy = ItemSizingStrategy.MeasureFirstItem,
                    ItemTemplate = new DataTemplate(() =>
                    {
                        var titleLabel = new Label
                        {
                            TextColor = NebulaTheme.TextPrimary,
                            FontSize = 14,
                            LineBreakMode = LineBreakMode.TailTruncation,
                            VerticalTextAlignment = TextAlignment.Center
                        };
                        titleLabel.SetBinding(Label.TextProperty, nameof(PdfOutlineItem.IndentedTitle));

                        var pageLabel = new Label
                        {
                            TextColor = NebulaTheme.NeonPurpleBright,
                            FontSize = 12,
                            VerticalTextAlignment = TextAlignment.Center
                        };
                        pageLabel.SetBinding(Label.TextProperty, nameof(PdfOutlineItem.PageLabel));

                        var row = new Grid
                        {
                            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
                            ColumnSpacing = 8
                        };
                        row.Add(titleLabel, 0, 0);
                        row.Add(pageLabel, 1, 0);

                        return new Border
                        {
                            BackgroundColor = NebulaTheme.Surface3,
                            Stroke = NebulaTheme.SubtleBorder,
                            StrokeThickness = 1,
                            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
                            Padding = new Thickness(12, 10),
                            Margin = new Thickness(0, 0, 0, 6),
                            Content = row
                        };
                    })
                };
                list.SelectionChanged += (_, args) =>
                {
                    if (args.CurrentSelection.FirstOrDefault() is PdfOutlineItem picked)
                    {
                        list.SelectedItem = null;
                        close(picked);
                    }
                };

                var stack = new VerticalStackLayout { Spacing = 10 };
                stack.Add(searchEntry);
                stack.Add(list);
                return stack;
            },
            acceptText: null,
            cancelText: "Cerrar");

        if (chosen != null)
        {
            await JumpToPageAsync(chosen.PageNumber);
        }
    }

#if WINDOWS
    private void AttachKeyboardShortcuts()
    {
        if ((Window?.Handler?.PlatformView ?? Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView)
            is Microsoft.UI.Xaml.Window nativeWindow && nativeWindow.Content is Microsoft.UI.Xaml.UIElement root
            && !ReferenceEquals(_keyboardWindowRoot, root))
        {
            DetachKeyboardShortcuts();
            _keyboardWindowRoot = root;
            root.PreviewKeyDown += OnWindowsPreviewKeyDown;
        }
        HookWebView2Accelerators();
    }

    private void HookWebView2Accelerators()
    {
        if (_webView2KeyHooked) return;
        if (_web.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.WebView2 webView2)
        {
            void AttachCore(Microsoft.Web.WebView2.Core.CoreWebView2? core)
            {
                if (core == null || _webView2KeyHooked) return;
                _webView2KeyHooked = true;
                core.Settings.AreBrowserAcceleratorKeysEnabled = true;
            }
            if (webView2.CoreWebView2 != null) AttachCore(webView2.CoreWebView2);
            else webView2.CoreWebView2Initialized += (_, _) => AttachCore(webView2.CoreWebView2);
        }
    }

    private void DetachKeyboardShortcuts()
    {
        if (_keyboardWindowRoot == null) return;
        _keyboardWindowRoot.PreviewKeyDown -= OnWindowsPreviewKeyDown;
        _keyboardWindowRoot = null;
    }

    private void OnWindowsPreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (!_loaded) return;
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            Dispatcher.Dispatch(async () =>
            {
                if (!OnBackButtonPressed())
                    await ReturnToOriginalAsync();
            });
            return;
        }

        if (NebulaDialog.HasActive) return;

        if (e.Key == Windows.System.VirtualKey.F11)
        {
            e.Handled = true;
            _fullScreenService.ToggleFullScreen();
            SyncFullScreenButton();
            return;
        }

        if (ctrl && e.Key == Windows.System.VirtualKey.F)
        {
            e.Handled = true;
            Dispatcher.Dispatch(async () =>
            {
                SetChromeVisible(true);
                HideOptions();
                _notesPanel.Hide();
                await _selectionBar.ClearAsync();
                _searchPanel.Show();
            });
            return;
        }

        if (_searchPanel.IsExpanded || _notesPanel.IsVisible) return;

        if (ctrl && e.Key == Windows.System.VirtualKey.B)
        {
            e.Handled = true;
            Dispatcher.Dispatch(async () => await TogglePageBookmarkAsync());
            return;
        }

        if (!ctrl && e.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.PageUp)
        {
            e.Handled = true;
            Dispatcher.Dispatch(async () => await ChangePageAsync(-1));
        }
        else if (!ctrl && e.Key is Windows.System.VirtualKey.Right or Windows.System.VirtualKey.PageDown)
        {
            e.Handled = true;
            Dispatcher.Dispatch(async () => await ChangePageAsync(1));
        }
    }
#endif
}
