using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Microsoft.Maui.Dispatching;
using NebulaReader.Models;
using NebulaReader.Services;

namespace NebulaReader.Views;

/// <summary>Local HTML reader for EPUB chapters and fixed-layout pages.</summary>
public sealed class EpubReaderPage : ContentPage, IQueryAttributable
{
    private readonly IBookSourceFactory _sources;
    private readonly ILibraryDatabase _database;
    private readonly IReaderSettingsService _settings;
    private readonly IFullScreenService _fullScreenService;
    private readonly WebView _web = new() { BackgroundColor = Colors.White };
    private readonly Label _title = new() { FontSize = 16, FontAttributes = FontAttributes.Bold,
        TextColor = Colors.White, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Label _position = new() { FontSize = 13, TextColor = Colors.White,
        HorizontalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center,
        LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 };
    private readonly Slider _unitSlider = new() { Minimum = 1, Maximum = 2,
        MinimumTrackColor = NebulaTheme.SliderTrack, ThumbColor = NebulaTheme.SliderThumb };
    private readonly Label _unitSliderLabel = new() { Text = "Capítulo", FontSize = 12,
        TextColor = Colors.White, VerticalOptions = LayoutOptions.Center };
    private readonly DocumentSearchPanel _searchPanel;
    private readonly TextSelectionBar _selectionBar;
    private readonly ReaderNotesPanel _notesPanel;
    private readonly OfflineTtsBar _ttsBar;
    private readonly Button _ttsButton = TextReaderChrome.Labeled("Escuchar", "nebula_notes.png", "Leer capítulo en voz alta (offline)");
    private ReadingSessionTracker? _sessionTracker;
    private IReadOnlyList<ReadingSession> _readingSessions = Array.Empty<ReadingSession>();
    private IDispatcherTimer? _progressTimer;
    private readonly SemaphoreSlim _progressLock = new(1, 1);
    private readonly Button _zoomIn = TextReaderChrome.Icon("nebula_zoom_in.png", "Ampliar página fija");
    private readonly Button _zoomOut = TextReaderChrome.Icon("nebula_zoom_out.png", "Reducir página fija");
    private readonly Button _smaller = TextReaderChrome.Icon("nebula_text_smaller.png", "Reducir tamaño de letra");
    private readonly Button _larger = TextReaderChrome.Icon("nebula_text_larger.png", "Aumentar tamaño de letra");
    private readonly Button _family = TextReaderChrome.Labeled("Fuente", "nebula_font.png", "Elegir fuente de lectura");
    private readonly Button _theme = TextReaderChrome.Labeled("Tema: Claro", "nebula_filter_night.png", "Cambiar tema de lectura (Claro, Oscuro, Sepia)");
    private readonly Button _lineSpacing = TextReaderChrome.Labeled("Interlineado: Cómodo", "nebula_reading_options.png", "Cambiar interlineado del texto");
    private readonly Button _margins = TextReaderChrome.Labeled("Márgenes: Normal", "nebula_fit.png", "Cambiar márgenes horizontales");
    private readonly Button _addMark = TextReaderChrome.Icon("nebula_bookmark_add.png", "Guardar marcador en este pasaje");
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
    private BookReaderPreferences _preferences = new();
    private int _fixedZoomPercent = 100;
    private EpubBookSource? _source;
    private BookItem? _book;
    private int _chapterIndex;
    private int _pendingOffset;
    private double _pendingFraction;
    private string? _pendingFragment;
    private bool _ready;
    private bool _loaded;
    private int _lastSavedOffset = -1;
    private double _lastSavedFraction = -1;
    private int _lastSavedChapter = -1;
    private DocumentSearchHit? _pendingSearchHit;
    private bool _unitSliderDragging;
    private bool _settingNavigationSliders;
    private int _navigationGeneration;
    private CancellationTokenSource? _unitJumpDelay;
    private readonly ConcurrentDictionary<int, string> _chapterTextCache = new();
#if WINDOWS
    private Microsoft.UI.Xaml.UIElement? _keyboardWindowRoot;
    private bool _webView2KeyHooked;
#endif

    public EpubReaderPage(IBookSourceFactory sources, ILibraryDatabase database, IReaderSettingsService settings,
        IFullScreenService fullScreenService)
    {
        _sources = sources;
        _database = database;
        _settings = settings;
        _fullScreenService = fullScreenService;
        Title = "EPUB";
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
            if (DocumentLinkHelper.TryParseEpubChapterHref(url, out var targetChapter, out var fragment))
            {
                e.Cancel = true;
                Dispatcher.Dispatch(async () => await NavigateToInternalEpubLinkAsync(targetChapter, fragment));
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
                !url.Equals("file:///android_asset/", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("file:///android_asset/#", StringComparison.OrdinalIgnoreCase))
                e.Cancel = true;
        };
        _web.Navigated += OnNavigated;
        TextWebInteraction.SuppressNativeSelectionMenu(_web);
        _searchPanel = new DocumentSearchPanel(SearchDocumentAsync, NavigateToSearchHitAsync,
            index => _source?.Chapters.ElementAtOrDefault(index)?.Title ?? $"Capítulo {index + 1}");
        _selectionBar = new TextSelectionBar(_web, this, AddCommentAsync,
            HighlightSelectionAsync, FindOverlappingHighlightAsync, DeleteHighlightAsync);
        _ttsBar = new OfflineTtsBar(this);
        _notesPanel = new ReaderNotesPanel(_database, this, () => _book?.Id,
            LoadBookmarksAsync, OpenBookmarkAsync, OpenCommentAsync,
            note => _source?.Chapters.FirstOrDefault(chapter => chapter.Path == note.SpinePath)?.Title ??
                "Capítulo no disponible",
            OpenHighlightAsync,
            hl => _source?.Chapters.FirstOrDefault(chapter => chapter.Path == hl.SpinePath)?.Title ??
                "Capítulo no disponible",
            RefreshChapterAnnotationsAsync,
            deleteBookmark: DeleteBookmarkAsync);

        var back = TextReaderChrome.Icon("nebula_back.png", "Volver a la biblioteca");
        back.Clicked += async (_, _) => await Shell.Current.GoToAsync("..");
        var contents = TextReaderChrome.Icon("nebula_contents.png", "Abrir índice del EPUB");
        contents.Clicked += OnContentsClicked;
        var marks = TextReaderChrome.Icon("nebula_notes.png", "Abrir marcadores y notas");
        marks.Clicked += OnBookmarksClicked;
        _addMark.Clicked += OnAddBookmarkClicked;
        _optionsButton.Clicked += async (_, _) => await ToggleOptionsAsync();
        _header = TextReaderChrome.Header(_title, back, contents, _optionsButton);

        var previous = TextReaderChrome.Icon("nebula_previous.png", "Anterior capítulo o página del EPUB");
        previous.Clicked += async (_, _) => await ChangeChapterAsync(-1);
        var next = TextReaderChrome.Icon("nebula_next.png", "Siguiente capítulo o página del EPUB");
        next.Clicked += async (_, _) => await ChangeChapterAsync(1);
        SemanticProperties.SetDescription(_unitSlider, "Ir a capítulo o página del EPUB");
        _unitSlider.DragStarted += (_, _) => { _unitSliderDragging = true; CancelNavigationJump(); PreviewUnit(); };
        _unitSlider.ValueChanged += (_, _) =>
        {
            if (_settingNavigationSliders || _source == null) return;
            PreviewUnit();
            if (!_unitSliderDragging) ScheduleUnitJump();
        };
        _unitSlider.DragCompleted += (_, _) =>
        {
            _unitSliderDragging = false;
            _ = JumpToUnitAsync((int)Math.Round(_unitSlider.Value));
        };
        var unitRow = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto),
            new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 8 };
        unitRow.Add(_unitSliderLabel, 0, 0); unitRow.Add(_unitSlider, 1, 0);
        _footer = TextReaderChrome.Navigation(_position, previous, next, unitRow);
        _theme.Clicked += async (_, _) => await ChangeTextStyleAsync(p =>
        {
            var nextTheme = p.GetEffectiveTextTheme() switch
            {
                TextReaderTheme.Light => TextReaderTheme.Dark,
                TextReaderTheme.Dark => TextReaderTheme.Sepia,
                _ => TextReaderTheme.Light
            };
            p.SetTextTheme(nextTheme);
        });
        _lineSpacing.Clicked += async (_, _) => await ChangeTextStyleAsync(p =>
            p.TextLineSpacing = p.TextLineSpacing switch
            {
                TextLineSpacing.Compact => TextLineSpacing.Comfortable,
                TextLineSpacing.Comfortable => TextLineSpacing.Spacious,
                _ => TextLineSpacing.Compact
            });
        _margins.Clicked += async (_, _) => await ChangeTextStyleAsync(p =>
            p.TextHorizontalMargins = p.TextHorizontalMargins switch
            {
                TextHorizontalMargins.Narrow => TextHorizontalMargins.Normal,
                TextHorizontalMargins.Normal => TextHorizontalMargins.Wide,
                _ => TextHorizontalMargins.Narrow
            });
        _smaller.Clicked += async (_, _) => await ChangeTextStyleAsync(p => p.TextFontPercent = Math.Max(70, p.TextFontPercent - 10));
        _larger.Clicked += async (_, _) => await ChangeTextStyleAsync(p => p.TextFontPercent = Math.Min(200, p.TextFontPercent + 10));
        _family.Clicked += async (_, _) =>
        {
            var chosen = await TextFontPicker.ChooseAsync(this, _preferences.TextFontFamily);
            if (chosen is { } family && family != _preferences.TextFontFamily)
                await ChangeTextStyleAsync(p => p.TextFontFamily = family);
        };
        var reset = TextReaderChrome.Icon("nebula_reset_book.png", "Restablecer estilo tipográfico de este libro");
        reset.Clicked += async (_, _) => await ChangeTextStyleAsync(p =>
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
        _zoomIn.Clicked += async (_, _) => await SetFixedZoomAsync(Math.Min(300, _fixedZoomPercent + 25));
        _zoomOut.Clicked += async (_, _) => await SetFixedZoomAsync(Math.Max(75, _fixedZoomPercent - 25));
        var search = TextReaderChrome.Icon("nebula_search.png", "Buscar en el documento");
        search.Clicked += async (_, _) => { SetChromeVisible(true); HideOptions(); _notesPanel.Hide(); await _selectionBar.ClearAsync(); _searchPanel.Show(); };
        _ttsButton.Clicked += async (_, _) => await StartTtsForCurrentChapterAsync();
        _optionsPanel = TextReaderChrome.Options(search, marks, _addMark, _ttsButton, _theme, _smaller,
            _larger, _family, _lineSpacing, _margins, reset, _zoomOut, _zoomIn, _fullScreen);
        var toolbar = new Grid();
        toolbar.Add(_optionsPanel);
        toolbar.Add(_selectionBar);
        toolbar.Add(_ttsBar);
        _selectionBar.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsVisible) && _selectionBar.IsVisible) HideOptions();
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

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        SetChromeVisible(true);
        SyncFullScreenButton();
#if WINDOWS
        AttachKeyboardShortcuts();
#endif
        if (_loaded) { _progressTimer?.Start(); _selectionBar.Start(); return; }
        _loaded = true;
        try
        {
            if (_book == null) throw new InvalidOperationException("No se recibió el libro EPUB.");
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
            _source = await _sources.CreateAsync(_book.FilePath) as EpubBookSource
                ?? throw new InvalidDataException("El archivo no es un EPUB válido.");
            _chapterIndex = Math.Max(0, _source.Chapters.ToList().FindIndex(c => c.Path == _book.EpubSpinePath));
            if (_book.EpubSpinePath == null) _chapterIndex = Math.Clamp(_book.CurrentPage - 1, 0, _source.PageCount - 1);
            _readingSessions = await _database.GetReadingSessionsAsync();
            _sessionTracker = new ReadingSessionTracker(_book.Id, _chapterIndex + 1, LibraryBrowseService.GetProgress(_book));
            _progressTimer = Dispatcher.CreateTimer();
            _progressTimer.Interval = TimeSpan.FromSeconds(2);
            _progressTimer.Tick += async (_, _) =>
            {
                if (_book != null)
                    _sessionTracker?.RecordActivity(_chapterIndex + 1, LibraryBrowseService.GetProgress(_book));
                await PersistPositionAsync();
            };
            await OpenChapterAsync(_chapterIndex, _book.EpubTextOffset, _book.EpubScrollFraction);
            _progressTimer.Start();
            _selectionBar.Start();
        }
        catch (Exception ex)
        {
            await NebulaDialog.ShowAlertAsync(this, "No se pudo abrir el EPUB", ex.Message, "Cerrar");
            await Shell.Current.GoToAsync("..");
        }
    }

    protected override async void OnDisappearing()
    {
        _loaded = false;
#if WINDOWS
        DetachKeyboardShortcuts();
#endif
        CancelNavigationJump();
        _progressTimer?.Stop();
        _selectionBar.Stop();
        _ttsBar.StopAndHide();
        HideOptions();
        _searchPanel.Hide();
        _notesPanel.Hide();
        await PersistPositionAsync(force: true);
        if (_sessionTracker?.BuildSession() is { } completedSession)
        {
            try { await _database.SaveReadingSessionAsync(completedSession); } catch { }
        }
        _sessionTracker = null;
        _chapterTextCache.Clear();
        _source?.Dispose();
        _source = null;
        base.OnDisappearing();
    }

    public async Task CloseAsync() => await PersistPositionAsync(force: true);

    private async Task OpenChapterAsync(int index, int offset = 0, double fraction = 0, string? fragment = null, bool reload = false)
    {
        if (_source == null || (uint)index >= _source.PageCount) return;
        await _selectionBar.ClearAsync();
        if (index != _chapterIndex) _ttsBar.StopAndHide();
        var sameChapter = _ready && index == _chapterIndex;
        _chapterIndex = index;
        _pendingOffset = Math.Max(0, offset);
        _pendingFraction = Math.Clamp(fraction, 0, 1);
        _pendingFragment = fragment;
        var chapter = _source.Chapters[index];
        _zoomIn.IsVisible = chapter.FixedLayout;
        _zoomOut.IsVisible = chapter.FixedLayout;
        _smaller.IsVisible = !chapter.FixedLayout;
        _larger.IsVisible = !chapter.FixedLayout;
        _family.IsVisible = !chapter.FixedLayout;
        _lineSpacing.IsVisible = !chapter.FixedLayout;
        _margins.IsVisible = !chapter.FixedLayout;
        SyncTypographyButtons();
        _title.Text = _source.Title;
        SyncNavigationUi(fraction);
        if (sameChapter && !reload)
        {
            _ready = false;
            await RestorePositionAsync(offset, fraction, fragment);
            await Task.Delay(150);
            await RestorePositionAsync(offset, fraction, fragment);
            _ready = true;
            var position = await ReadPositionAsync();
            SyncNavigationUi(position.Fraction);
            await SyncBookmarkButtonStateAsync(position.Offset, position.Fraction);
            return;
        }
        _ready = false;
        _web.BackgroundColor = Color.FromArgb(ReadingTextStyle.GetCanvasColorHex(_preferences));
        var source = _source;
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
        var generation = _navigationGeneration;
        var html = await Task.Run(() => source.BuildChapterHtml(index, prefsSnapshot));
        if (!_loaded || !ReferenceEquals(_source, source) || _chapterIndex != index || generation != _navigationGeneration)
            return;
        _web.Source = new HtmlWebViewSource { Html = html };
    }

    private void SyncNavigationUi(double fraction)
    {
        if (_source == null || (uint)_chapterIndex >= _source.PageCount) return;
        var chapter = _source.Chapters[_chapterIndex];
        var percent = (int)Math.Round(Math.Clamp(fraction, 0, 1) * 100);
        _settingNavigationSliders = true;
        try
        {
            if (!_unitSliderDragging)
            {
                _unitSlider.Maximum = Math.Max(1, _source.PageCount);
                _unitSlider.IsEnabled = _source.PageCount > 1;
                _unitSlider.Value = _chapterIndex + 1;
            }
            _unitSliderLabel.Text = chapter.FixedLayout ? "Página" : "Capítulo";
        }
        finally { _settingNavigationSliders = false; }
        SyncFontButtonLabel();
        if (!_unitSliderDragging)
        {
            var eta = _book != null
                ? ReadingStatsService.FormatRemainingTime(ReadingStatsService.EstimateRemainingTime(_book, _readingSessions))
                : null;
            _position.Text = $"{chapter.Title} · {_chapterIndex + 1}/{_source.PageCount}" +
                (chapter.FixedLayout ? " · diseño fijo" : $" · {percent}%") +
                (string.IsNullOrWhiteSpace(eta) ? string.Empty : $" · {eta}");
        }
    }

    private async Task StartTtsForCurrentChapterAsync()
    {
        if (_source == null || (uint)_chapterIndex >= _source.PageCount) return;
        HideOptions();
        var source = _source;
        var index = _chapterIndex;
        var text = await Task.Run(() => _chapterTextCache.GetOrAdd(index, i => source.ReadChapterText(i)));
        await _ttsBar.StartReadingAsync(text);
    }

    private void SyncFontButtonLabel()
    {
        var activeName = TextFontCatalog.GetDisplayName(_preferences.TextFontFamily);
        _family.Text = $"Fuente: {activeName}";
        SemanticProperties.SetDescription(_family, $"Cambiar fuente, activa: {activeName}");
        SyncTypographyButtons();
    }

    private void SyncTypographyButtons()
    {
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
    }

    private void PreviewUnit()
    {
        if (_source == null) return;
        var target = Math.Clamp((int)Math.Round(_unitSlider.Value), 1, _source.PageCount);
        var chapter = _source.Chapters[target - 1];
        _position.Text = $"{chapter.Title} · {target}/{_source.PageCount}";
    }

    private void CancelNavigationJump()
    {
        _navigationGeneration++;
        try { _unitJumpDelay?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void ScheduleUnitJump()
    {
        try { _unitJumpDelay?.Cancel(); }
        catch (ObjectDisposedException) { }
        var cancellation = new CancellationTokenSource();
        _unitJumpDelay = cancellation;
        _ = DebouncedUnitJumpAsync(cancellation);
    }

    private async Task DebouncedUnitJumpAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(400, cancellation.Token);
            if (!_unitSliderDragging && !cancellation.IsCancellationRequested)
                await JumpToUnitAsync((int)Math.Round(_unitSlider.Value));
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_unitJumpDelay, cancellation)) _unitJumpDelay = null;
            cancellation.Dispose();
        }
    }

    private async Task JumpToUnitAsync(int requestedUnit)
    {
        if (_source == null || !_loaded) return;
        CancelNavigationJump();
        var generation = _navigationGeneration;
        var target = Math.Clamp(requestedUnit - 1, 0, _source.PageCount - 1);
        if (target == _chapterIndex) { SyncNavigationUi(_book?.EpubScrollFraction ?? 0); return; }
        try
        {
            await PersistPositionAsync(force: true);
            if (generation != _navigationGeneration || !_loaded) return;
            _pendingSearchHit = null;
            await OpenChapterAsync(target);
            if (generation == _navigationGeneration && _loaded && _chapterIndex == target)
                await PersistChapterStartAsync();
        }
        catch (Exception ex)
        {
            await NebulaDialog.ShowAlertAsync(this, "No se pudo abrir el capítulo", ex.Message, "Cerrar");
            SyncNavigationUi(_book?.EpubScrollFraction ?? 0);
        }
    }

    private async void OnNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success || !_loaded || _source == null) return;
        await Task.Delay(150);
        if (!_loaded || _source == null) return;
        if (_source?.Chapters[_chapterIndex].FixedLayout == true)
            await ApplyFixedZoomAsync();
        await RestorePositionAsync(_pendingOffset, _pendingFraction, _pendingFragment);
        await Task.Delay(150);
        if (!_loaded || _source == null) return;
        await RestorePositionAsync(_pendingOffset, _pendingFraction, _pendingFragment);
        _ready = true;
        await TextWebInteraction.InstallImmersiveTapHandlerAsync(_web);
        await RefreshChapterAnnotationsAsync();
        var position = await ReadPositionAsync();
        SyncNavigationUi(position.Fraction);
        await SyncBookmarkButtonStateAsync(position.Offset, position.Fraction);
        if (_pendingSearchHit is { } hit && hit.UnitIndex == _chapterIndex)
        {
            await TextWebInteraction.HighlightAsync(_web, hit.TextOffset, hit.Length);
            _pendingSearchHit = null;
        }
    }

    private async Task SearchDocumentAsync(string term, IProgress<DocumentSearchProgress> progress,
        CancellationToken cancellationToken)
    {
        if (_book == null || _source == null) return;
        var chapterCount = _source.PageCount;
        var filePath = _book.FilePath;
        EpubBookSource? lazySource = null;
        try
        {
            await DocumentTextSearch.SearchAsync(chapterCount,
                async (index, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (_chapterTextCache.TryGetValue(index, out var cachedText))
                        return cachedText;

                    if (lazySource == null)
                    {
                        var opened = await Task.Run(() => _sources.CreateAsync(filePath, token), token);
                        if (opened is not EpubBookSource epub)
                        {
                            opened.Dispose();
                            throw new InvalidDataException("El archivo no es un EPUB válido.");
                        }
                        lazySource = epub;
                    }

                    var text = lazySource.ReadChapterText(index);
                    _chapterTextCache[index] = text;
                    return text;
                },
                term, progress, cancellationToken);
        }
        finally
        {
            lazySource?.Dispose();
        }
    }

    private async Task NavigateToSearchHitAsync(DocumentSearchHit hit)
    {
        if (_source == null || (uint)hit.UnitIndex >= _source.PageCount) return;
        CancelNavigationJump();
        var generation = _navigationGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _navigationGeneration || !_loaded) return;
        _pendingSearchHit = hit;
        await OpenChapterAsync(hit.UnitIndex, hit.TextOffset);
        if (generation != _navigationGeneration || !_loaded || _chapterIndex != hit.UnitIndex) return;
        await PersistChapterStartAsync(hit.TextOffset);
        if (_ready && _pendingSearchHit == hit)
        {
            await TextWebInteraction.HighlightAsync(_web, hit.TextOffset, hit.Length);
            _pendingSearchHit = null;
        }
    }

    private async Task ChangeTextStyleAsync(Action<BookReaderPreferences> change)
    {
        if (_source == null || _book == null) return;
        var (offset, fraction) = await ReadPositionAsync(force: true);
        var previousFont = _preferences.TextFontFamily;
        change(_preferences);
        _preferences.SetTextTheme(_preferences.GetEffectiveTextTheme());
        SyncFontButtonLabel();
        await _database.SaveReaderPreferencesAsync(_preferences);
        _pendingOffset = offset;
        _pendingFraction = fraction;
        var fixedLayout = _source.Chapters[_chapterIndex].FixedLayout;
        var fontChanged = _preferences.TextFontFamily != previousFont;
        var themeCss = ReadingTextStyle.BuildThemeAndTypeCss(_preferences, fixedLayout);
        var fontUpdateJs = fontChanged
            ? "let ff=document.getElementById('nebula-font-face');" +
              "if(!ff){ff=document.createElement('style');ff.id='nebula-font-face';document.head.appendChild(ff);}" +
              $"ff.textContent={JsonSerializer.Serialize(ReadingTextStyle.BuildFontFaceCss(_preferences, fixedLayout))};"
            : "";
        var script = "(() => {" + fontUpdateJs +
            "let style=document.getElementById('nebula-reader-style');" +
            "if(!style){style=document.createElement('style');style.id='nebula-reader-style';document.head.appendChild(style);}" +
            $"style.textContent={JsonSerializer.Serialize(themeCss)};" +
            "window.__nebulaLastPosY=null;window.__nebulaLastPosVal=null;return true;})()";
        try { await _web.EvaluateJavaScriptAsync(script); }
        catch { await OpenChapterAsync(_chapterIndex, offset, fraction, reload: true); }
        _web.BackgroundColor = Color.FromArgb(ReadingTextStyle.GetCanvasColorHex(_preferences));
        await Task.Delay(80);
        await RefreshChapterAnnotationsAsync();
        if (offset > 0 || fraction > .001) await RestorePositionAsync(offset, fraction, null);
        var updated = await ReadPositionAsync(force: true);
        await PersistChapterStartAsync(updated.Offset, updated.Fraction);
    }

    private async Task SetFixedZoomAsync(int percent)
    {
        _fixedZoomPercent = percent;
        await ApplyFixedZoomAsync();
    }

    private async Task ApplyFixedZoomAsync()
    {
        try { await _web.EvaluateJavaScriptAsync($"document.body.style.zoom='{_fixedZoomPercent}%' "); }
        catch { /* The fixed page remains usable at its original scale. */ }
    }

    private async Task RestorePositionAsync(int offset, double fraction, string? fragment)
    {
        var script = $"(() => {{window.__nebulaLastPosY=null;window.__nebulaLastPosVal=null;const fragment={JsonSerializer.Serialize(fragment)};" +
            "if(fragment){const target=document.getElementById(fragment);if(target){target.scrollIntoView();return true;}}" +
            $"const targetOffset={offset};const fraction={fraction.ToString(CultureInfo.InvariantCulture)};" +
            "if(targetOffset>0){let sum=0;const walk=document.createTreeWalker(document.body,NodeFilter.SHOW_TEXT);" +
            "while(walk.nextNode()){const node=walk.currentNode;if(sum+node.length>=targetOffset){" +
            "const range=document.createRange();range.setStart(node,Math.min(node.length,targetOffset-sum));" +
            "range.collapse(true);const rect=range.getBoundingClientRect();window.scrollTo(0,rect.top+window.scrollY-24);return true;}sum+=node.length;}}" +
            "window.scrollTo(0,fraction*Math.max(0,document.documentElement.scrollHeight-innerHeight));return true;})()";
        try { await _web.EvaluateJavaScriptAsync(script); }
        catch { /* The chapter remains readable if WebView does not support position restoration. */ }
    }

    private async Task NavigateToInternalEpubLinkAsync(int chapterIndex, string? fragment)
    {
        if (_source == null || (uint)chapterIndex >= _source.PageCount) return;
        HideOptions();
        await _selectionBar.ClearAsync();
        CancelNavigationJump();
        var generation = _navigationGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _navigationGeneration || !_loaded) return;
        if (chapterIndex == _chapterIndex && !string.IsNullOrWhiteSpace(fragment))
        {
            await RestorePositionAsync(0, 0, fragment);
            return;
        }
        await OpenChapterAsync(chapterIndex, fragment: fragment);
        if (generation == _navigationGeneration && _loaded && _chapterIndex == chapterIndex)
            await PersistChapterStartAsync();
    }

    private async Task ChangeChapterAsync(int step)
    {
        if (_source == null) return;
        var target = _chapterIndex + step;
        if ((uint)target >= _source.PageCount) return;
        CancelNavigationJump();
        var generation = _navigationGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _navigationGeneration || !_loaded) return;
        await OpenChapterAsync(target);
        if (generation == _navigationGeneration && _loaded && _chapterIndex == target)
            await PersistChapterStartAsync();
    }

    private async Task PersistChapterStartAsync(int offset = 0, double fraction = 0)
    {
        if (_source == null || _book == null) return;
        _book.EpubSpinePath = _source.Chapters[_chapterIndex].Path;
        _book.EpubTextOffset = offset;
        _book.EpubScrollFraction = fraction;
        _book.CurrentPage = _chapterIndex + 1;
        await _database.UpdateProgressAsync(new ReadingProgress { BookId = _book.Id,
            CurrentPage = _chapterIndex + 1, TotalPages = _source.PageCount,
            EpubSpinePath = _book.EpubSpinePath, EpubTextOffset = offset, EpubScrollFraction = fraction });
        _lastSavedChapter = _chapterIndex;
        _lastSavedOffset = offset;
        _lastSavedFraction = fraction;
        SyncNavigationUi(fraction);
    }

    private async Task<(int Offset, double Fraction)> ReadPositionAsync(bool force = false)
    {
        if (!_ready) return (_pendingOffset, _pendingFraction);
        var script = "(() => {const y=window.scrollY||document.documentElement.scrollTop||document.body.scrollTop||0;" +
            "const yKey=Math.round(y);" +
            (force ? "" : "if(window.__nebulaLastPosY===yKey&&window.__nebulaLastPosVal){return window.__nebulaLastPosVal;}") +
            "const h=Math.max(0,Math.max(document.documentElement.scrollHeight,document.body.scrollHeight)-innerHeight);" +
            "const fraction=h>0?Math.min(1,Math.max(0,y/h)):0;" +
            "const caret=document.caretRangeFromPoint?.(innerWidth/2,24)||document.caretPositionFromPoint?.(innerWidth/2,24);" +
            "let offset=0;if(caret){const target=caret.startContainer||caret.offsetNode;const inner=caret.startOffset??caret.offset??0;" +
            "let sum=0;const walk=document.createTreeWalker(document.body,NodeFilter.SHOW_TEXT);while(walk.nextNode()){if(walk.currentNode===target){offset=sum+inner;break;}sum+=walk.currentNode.length;}}" +
            "const res=offset+':'+fraction;window.__nebulaLastPosY=yKey;window.__nebulaLastPosVal=res;return res;})()";
        try
        {
            var result = (await _web.EvaluateJavaScriptAsync(script))?.Trim('"', ' ');
            var parts = result?.Split(':');
            if (parts?.Length == 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var fraction))
                return (Math.Max(0, offset), Math.Clamp(fraction, 0, 1));
        }
        catch { }
        return (_book?.EpubTextOffset ?? _pendingOffset,
            _book?.EpubScrollFraction ?? _pendingFraction);
    }

    private async Task PersistPositionAsync(bool force = false)
    {
        if (!force && !_progressLock.Wait(0)) return;
        if (force) await _progressLock.WaitAsync();
        try
        {
            if (_source == null || _book == null) return;
            var (offset, fraction) = await ReadPositionAsync(force);
            SyncNavigationUi(fraction);
            if (!force && _lastSavedChapter == _chapterIndex && _lastSavedOffset == offset &&
                Math.Abs(_lastSavedFraction - fraction) < .002) return;
            var path = _source.Chapters[_chapterIndex].Path;
            _book.EpubSpinePath = path;
            _book.EpubTextOffset = offset;
            _book.EpubScrollFraction = fraction;
            _book.CurrentPage = _chapterIndex + 1;
            await _database.UpdateProgressAsync(new ReadingProgress
            {
                BookId = _book.Id, CurrentPage = _chapterIndex + 1, TotalPages = _source.PageCount,
                EpubSpinePath = path, EpubTextOffset = offset, EpubScrollFraction = fraction,
                IsFinished = _chapterIndex == _source.PageCount - 1 && fraction >= .98
            });
            _lastSavedChapter = _chapterIndex;
            _lastSavedOffset = offset;
            _lastSavedFraction = fraction;
        }
        finally { _progressLock.Release(); }
    }

    private sealed record TocEntryItem(int Index, EpubNavigationItem Item, string Label, bool IsActive);

    private async void OnContentsClicked(object? sender, EventArgs e)
    {
        SetChromeVisible(true);
        HideOptions();
        await _selectionBar.ClearAsync();
        if (_source == null) return;

        var allNavigation = _source.Navigation;
        var currentPath = _chapterIndex >= 0 && _chapterIndex < _source.Chapters.Count
            ? _source.Chapters[_chapterIndex].Path : null;

        var filtered = new ObservableCollection<TocEntryItem>(
            EpubBookmarkFormatter.FilterToc(allNavigation, null)
                .Select(entry => new TocEntryItem(entry.Index, entry.Item,
                    $"{entry.Index + 1}. {entry.Item.Title}",
                    currentPath != null && entry.Item.Path == currentPath)));

        var selected = await NebulaDialog.ShowCustomAsync<EpubNavigationItem?>(
            this,
            "CAPÍTULOS",
            $"Índice ({allNavigation.Count})",
            allNavigation.Count > 20 ? "Filtra por título o número de capítulo." : null,
            buildBody: complete =>
            {
                var filterInput = new SearchBar
                {
                    Placeholder = "Filtrar capítulos…",
                    TextColor = NebulaTheme.TextPrimary,
                    PlaceholderColor = NebulaTheme.TextMuted,
                    CancelButtonColor = NebulaTheme.NeonPurpleBright,
                    BackgroundColor = NebulaTheme.Surface2,
                    HeightRequest = 42,
                    IsVisible = allNavigation.Count > 12
                };
                SemanticProperties.SetDescription(filterInput, "Filtrar tabla de contenidos del EPUB");

                var list = new CollectionView
                {
                    ItemsSource = filtered,
                    SelectionMode = SelectionMode.Single,
                    HeightRequest = Math.Min(300, Math.Max(140, allNavigation.Count * 48)),
                    ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical) { ItemSpacing = 6 },
                    ItemTemplate = new DataTemplate(() =>
                    {
                        var titleLabel = new Label
                        {
                            FontFamily = "OpenSansSemibold",
                            FontSize = 13.5,
                            TextColor = NebulaTheme.TextPrimary,
                            LineBreakMode = LineBreakMode.TailTruncation,
                            MaxLines = 2,
                            VerticalTextAlignment = TextAlignment.Center
                        };
                        var badge = new Label
                        {
                            Text = "Actual",
                            FontSize = 11,
                            FontAttributes = FontAttributes.Bold,
                            TextColor = NebulaTheme.NeonPurpleBright,
                            VerticalTextAlignment = TextAlignment.Center,
                            IsVisible = false
                        };
                        var row = new Grid
                        {
                            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
                            ColumnSpacing = 8
                        };
                        row.Add(titleLabel, 0, 0);
                        row.Add(badge, 1, 0);
                        var border = new Border
                        {
                            BackgroundColor = NebulaTheme.Surface2,
                            Stroke = NebulaTheme.SubtleBorder,
                            StrokeThickness = 1,
                            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 11 },
                            Padding = new Thickness(12, 10),
                            MinimumHeightRequest = 44,
                            Content = row
                        };
                        border.BindingContextChanged += (_, _) =>
                        {
                            if (border.BindingContext is not TocEntryItem item) return;
                            titleLabel.Text = item.Label;
                            badge.IsVisible = item.IsActive;
                            border.BackgroundColor = item.IsActive ? NebulaTheme.Surface3 : NebulaTheme.Surface2;
                            border.Stroke = item.IsActive ? NebulaTheme.NeonBorder : NebulaTheme.SubtleBorder;
                        };
                        return border;
                    })
                };

                list.SelectionChanged += (_, args) =>
                {
                    if (args.CurrentSelection.FirstOrDefault() is not TocEntryItem chosen) return;
                    list.SelectedItem = null;
                    complete(chosen.Item);
                };

                filterInput.TextChanged += (_, args) =>
                {
                    var next = EpubBookmarkFormatter.FilterToc(allNavigation, args.NewTextValue);
                    filtered.Clear();
                    foreach (var entry in next)
                    {
                        filtered.Add(new TocEntryItem(entry.Index, entry.Item,
                            $"{entry.Index + 1}. {entry.Item.Title}",
                            currentPath != null && entry.Item.Path == currentPath));
                    }
                };

                var stack = new VerticalStackLayout { Spacing = 8 };
                if (filterInput.IsVisible) stack.Children.Add(filterInput);
                stack.Children.Add(list);
                return stack;
            },
            acceptText: null,
            cancelText: "Cancelar",
            icon: "nebula_contents.png",
            maxCardWidth: 540);

        if (selected == null) return;
        var chapter = _source.Chapters.ToList().FindIndex(item => item.Path == selected.Path);
        if (chapter < 0) return;
        CancelNavigationJump();
        var generation = _navigationGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _navigationGeneration || !_loaded) return;
        await OpenChapterAsync(chapter, fragment: selected.Fragment);
        if (generation == _navigationGeneration && _loaded && _chapterIndex == chapter)
            await PersistChapterStartAsync();
    }

    private async Task<EpubBookmark?> FindBookmarkNearPositionAsync(string spinePath, int offset, double fraction)
    {
        if (_book == null) return null;
        var marks = await _database.GetEpubBookmarksAsync(_book.Id);
        return marks.FirstOrDefault(m =>
            string.Equals(m.SpinePath, spinePath, StringComparison.Ordinal) &&
            (Math.Abs(m.TextOffset - offset) <= 160 || Math.Abs(m.ScrollFraction - fraction) <= 0.025));
    }

    private async Task SyncBookmarkButtonStateAsync(int offset, double fraction)
    {
        if (_source == null || _book == null || (uint)_chapterIndex >= _source.Chapters.Count) return;
        var path = _source.Chapters[_chapterIndex].Path;
        var existing = await FindBookmarkNearPositionAsync(path, offset, fraction);
        var active = existing != null;
        _addMark.ImageSource = active ? "nebula_bookmark_remove.png" : "nebula_bookmark_add.png";
        TextReaderChrome.SetSelected(_addMark, active,
            "Quitar marcador de este pasaje",
            "Guardar marcador en este pasaje");
    }

    private async void OnAddBookmarkClicked(object? sender, EventArgs e) => await ToggleBookmarkAsync();

    private async Task ToggleBookmarkAsync()
    {
        if (_source == null || _book == null) return;
        var (offset, fraction) = await ReadPositionAsync(force: true);
        var path = _source.Chapters[_chapterIndex].Path;
        var existing = await FindBookmarkNearPositionAsync(path, offset, fraction);
        if (existing != null)
        {
            await _database.SetEpubBookmarkAsync(existing, false);
            await SyncBookmarkButtonStateAsync(offset, fraction);
            ShowToast("Marcador quitado");
            return;
        }

        await _database.SetEpubBookmarkAsync(new EpubBookmark
        {
            Id = EpubBookmark.CreateId(_book.Id, path, offset), BookId = _book.Id,
            SpinePath = path, TextOffset = offset, ScrollFraction = fraction
        }, true);
        await SyncBookmarkButtonStateAsync(offset, fraction);
        ShowToast("Marcador guardado");
    }

    private async Task DeleteBookmarkAsync(ReaderNoteBookmark bookmark)
    {
        if (_book == null || string.IsNullOrWhiteSpace(bookmark.SpinePath)) return;
        var id = bookmark.BookmarkId ?? EpubBookmark.CreateId(_book.Id, bookmark.SpinePath, bookmark.TextOffset);
        await _database.SetEpubBookmarkAsync(new EpubBookmark
        {
            Id = id, BookId = _book.Id, SpinePath = bookmark.SpinePath,
            TextOffset = bookmark.TextOffset, ScrollFraction = bookmark.ScrollFraction
        }, false);
        var (offset, fraction) = await ReadPositionAsync();
        await SyncBookmarkButtonStateAsync(offset, fraction);
    }

    private async void OnBookmarksClicked(object? sender, EventArgs e)
    {
        SetChromeVisible(true);
        HideOptions();
        await _selectionBar.ClearAsync();
        await _notesPanel.ShowAsync(false);
    }

    private async Task<IReadOnlyList<ReaderNoteBookmark>> LoadBookmarksAsync()
    {
        if (_source == null || _book == null) return [];
        var marks = (await _database.GetEpubBookmarksAsync(_book.Id)).OrderBy(m =>
            _source.Chapters.ToList().FindIndex(c => c.Path == m.SpinePath)).ThenBy(m => m.TextOffset).ToArray();
        return marks.Select(mark =>
        {
            var chapter = _source.Chapters.ToList().FindIndex(c => c.Path == mark.SpinePath);
            var chapterTitle = _source.Chapters.ElementAtOrDefault(chapter)?.Title ?? "Capítulo";
            string? chapterText = null;
            if (chapter >= 0)
            {
                try { chapterText = _chapterTextCache.GetOrAdd(chapter, i => _source.ReadChapterText(i)); }
                catch { chapterText = null; }
            }
            var label = EpubBookmarkFormatter.FormatLabel(chapterTitle, mark.ScrollFraction, mark.TextOffset, chapterText);
            return new ReaderNoteBookmark(label, mark.SpinePath, chapter + 1, mark.TextOffset, mark.ScrollFraction, mark.Id);
        }).ToArray();
    }

    private async Task OpenBookmarkAsync(ReaderNoteBookmark target)
    {
        if (_source == null) return;
        var chapterIndex = _source.Chapters.ToList().FindIndex(c => c.Path == target.SpinePath);
        if (chapterIndex < 0) return;
        CancelNavigationJump();
        var generation = _navigationGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _navigationGeneration || !_loaded) return;
        await OpenChapterAsync(chapterIndex, target.TextOffset, target.ScrollFraction);
        if (generation == _navigationGeneration && _loaded && _chapterIndex == chapterIndex)
            await PersistChapterStartAsync(target.TextOffset, target.ScrollFraction);
    }

    private async Task AddCommentAsync(TextWebInteraction.SelectionAnchor anchor)
    {
        if (_book == null || _source == null) return;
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
        await _database.SaveFragmentCommentAsync(new FragmentComment
        {
            BookId = _book.Id, Format = BookFormat.Epub,
            SpinePath = _source.Chapters[_chapterIndex].Path, PageNumber = _chapterIndex + 1,
            TextOffset = anchor.Start, Quote = anchor.Quote, AnchorText = anchor.AnchorText,
            Prefix = anchor.Prefix, Suffix = anchor.Suffix, Comment = comment.Trim()
        });
        await _selectionBar.ClearAsync();
        await RefreshChapterAnnotationsAsync();
    }

    private async Task<TextHighlight?> FindOverlappingHighlightAsync(TextWebInteraction.SelectionAnchor anchor)
    {
        if (_book == null || _source == null) return null;
        var spinePath = _source.Chapters[_chapterIndex].Path;
        var highlights = (await _database.GetTextHighlightsAsync(_book.Id))
            .Where(h => h.Format == BookFormat.Epub && h.SpinePath == spinePath).ToList();
        if (highlights.Count == 0) return null;
        var direct = PdfSelectionGeometry.FindOverlappingHighlight(highlights, _chapterIndex + 1,
            anchor.Start, anchor.Length, spinePath);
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
        if (_book == null || _source == null) return;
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
            await RefreshChapterAnnotationsAsync();
            return;
        }
        await _database.SaveTextHighlightAsync(new TextHighlight
        {
            BookId = _book.Id,
            Format = BookFormat.Epub,
            SpinePath = _source.Chapters[_chapterIndex].Path,
            PageNumber = _chapterIndex + 1,
            TextOffset = anchor.Start,
            Quote = anchor.Quote,
            AnchorText = anchor.AnchorText,
            Prefix = anchor.Prefix,
            Suffix = anchor.Suffix,
            ColorKey = HighlightColors.Normalize(colorKey)
        });
        await RefreshChapterAnnotationsAsync();
    }

    private async Task DeleteHighlightAsync(TextHighlight highlight)
    {
        if (_book == null) return;
        await _database.DeleteTextHighlightAsync(_book.Id, highlight.Id);
        await RefreshChapterAnnotationsAsync();
    }

    private async Task RefreshChapterAnnotationsAsync()
    {
        if (!_ready || _book == null || _source == null) return;
        var bodyText = await TextWebInteraction.ReadBodyTextAsync(_web);
        if (string.IsNullOrEmpty(bodyText)) return;
        var spinePath = _source.Chapters[_chapterIndex].Path;

        var spans = new List<TextWebInteraction.WebHighlightSpan>();
        var highlights = (await _database.GetTextHighlightsAsync(_book.Id))
            .Where(h => h.Format == BookFormat.Epub && h.SpinePath == spinePath);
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
            .Where(c => c.Format == BookFormat.Epub && c.SpinePath == spinePath);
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
    }

    private async Task OpenHighlightAsync(TextHighlight highlight)
    {
        if (_source == null) return;
        var chapter = _source.Chapters.ToList().FindIndex(item => item.Path == highlight.SpinePath);
        if (chapter < 0)
        {
            await NebulaDialog.ShowAlertAsync(this, "Cita conservada", $"No se encontró el capítulo original.\n\n«{highlight.Quote}»", "Cerrar");
            return;
        }
        int? offset;
        try
        {
            var text = _chapterTextCache.GetOrAdd(chapter, i => _source.ReadChapterText(i));
            offset = FragmentCommentAnchor.LocateRange(text, highlight)?.Offset;
        }
        catch { offset = null; }
        CancelNavigationJump();
        var generation = _navigationGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _navigationGeneration || !_loaded) return;
        await OpenChapterAsync(chapter, offset ?? 0);
        if (generation != _navigationGeneration || !_loaded || _chapterIndex != chapter) return;
        await PersistChapterStartAsync(offset ?? 0);
    }

    private async Task OpenCommentAsync(FragmentComment note)
    {
        if (_source == null) return;
        var chapter = _source.Chapters.ToList().FindIndex(item => item.Path == note.SpinePath);
        if (chapter < 0)
        {
            await NebulaDialog.ShowAlertAsync(this, "Cita conservada", $"No se encontró el capítulo original.\n\n«{note.Quote}»", "Cerrar");
            return;
        }
        int? offset;
        try
        {
            var text = _chapterTextCache.GetOrAdd(chapter, i => _source.ReadChapterText(i));
            offset = FragmentCommentAnchor.Locate(text, note);
        }
        catch { offset = null; }
        CancelNavigationJump();
        var generation = _navigationGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _navigationGeneration || !_loaded) return;
        if (offset == null)
        {
            await OpenChapterAsync(chapter);
            await NebulaDialog.ShowAlertAsync(this, "Cita conservada", $"El texto del libro cambió y no se pudo ubicar el fragmento.\n\n«{note.Quote}»", "Cerrar");
            return;
        }
        _pendingSearchHit = new DocumentSearchHit(chapter, offset.Value, note.AnchorText.Length, "");
        await OpenChapterAsync(chapter, offset.Value);
        if (generation != _navigationGeneration || !_loaded || _chapterIndex != chapter) return;
        await PersistChapterStartAsync(offset.Value);
        if (_ready && _pendingSearchHit != null)
        {
            await TextWebInteraction.HighlightAsync(_web, offset.Value, note.AnchorText.Length);
            _pendingSearchHit = null;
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
                    await Shell.Current.GoToAsync("..");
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
            Dispatcher.Dispatch(async () => await ToggleBookmarkAsync());
            return;
        }

        if (!ctrl && e.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.PageUp)
        {
            e.Handled = true;
            Dispatcher.Dispatch(async () => await ChangeChapterAsync(-1));
        }
        else if (!ctrl && e.Key is Windows.System.VirtualKey.Right or Windows.System.VirtualKey.PageDown)
        {
            e.Handled = true;
            Dispatcher.Dispatch(async () => await ChangeChapterAsync(1));
        }
    }
#endif
}
