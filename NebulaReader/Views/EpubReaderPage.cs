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
        MinimumTrackColor = Color.FromArgb("#A443EE"), ThumbColor = Color.FromArgb("#D582FF") };
    private readonly Slider _fractionSlider = new() { Minimum = 0, Maximum = 100,
        MinimumTrackColor = Color.FromArgb("#A443EE"), ThumbColor = Color.FromArgb("#D582FF") };
    private readonly Label _unitSliderLabel = new() { Text = "Capítulo", FontSize = 12,
        TextColor = Colors.White, VerticalOptions = LayoutOptions.Center };
    private readonly Grid _fractionRow = new() { ColumnDefinitions =
        { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
        ColumnSpacing = 8 };
    private readonly DocumentSearchPanel _searchPanel;
    private readonly TextSelectionBar _selectionBar;
    private readonly ReaderNotesPanel _notesPanel;
    private IDispatcherTimer? _progressTimer;
    private readonly SemaphoreSlim _progressLock = new(1, 1);
    private readonly Button _zoomIn = TextReaderChrome.Icon("nebula_zoom_in.png", "Ampliar página fija");
    private readonly Button _zoomOut = TextReaderChrome.Icon("nebula_zoom_out.png", "Reducir página fija");
    private readonly Button _smaller = TextReaderChrome.Icon("nebula_text_smaller.png", "Reducir tamaño de letra");
    private readonly Button _larger = TextReaderChrome.Icon("nebula_text_larger.png", "Aumentar tamaño de letra");
    private readonly Button _family = new() { Text = "Fuente" };
    private readonly Button _night = TextReaderChrome.Icon("nebula_filter_night.png", "Activar modo nocturno");
    private readonly Button _fullScreen = TextReaderChrome.Icon("nebula_fullscreen_enter.png", "Activar pantalla completa");
    private readonly Button _optionsButton = TextReaderChrome.Icon("nebula_reading_options.png", "Abrir opciones de lectura");
    private Border? _optionsPanel;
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
    private bool _fractionSliderDragging;
    private bool _settingNavigationSliders;
    private int _navigationGeneration;
    private CancellationTokenSource? _unitJumpDelay;
    private CancellationTokenSource? _fractionJumpDelay;

    public EpubReaderPage(IBookSourceFactory sources, ILibraryDatabase database, IReaderSettingsService settings,
        IFullScreenService fullScreenService)
    {
        _sources = sources;
        _database = database;
        _settings = settings;
        _fullScreenService = fullScreenService;
        Title = "EPUB";
        BackgroundColor = Color.FromArgb("#08070E");
        Shell.SetNavBarIsVisible(this, false);
#if ANDROID
        SafeAreaEdges = new Microsoft.Maui.SafeAreaEdges(Microsoft.Maui.SafeAreaRegions.Container);
#endif
        _web.Navigating += (_, e) =>
        {
            if (e.Url is { } url && !url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                !url.Equals("file:///android_asset/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        _web.Navigated += OnNavigated;
        _searchPanel = new DocumentSearchPanel(SearchDocumentAsync, NavigateToSearchHitAsync,
            index => _source?.Chapters.ElementAtOrDefault(index)?.Title ?? $"Capítulo {index + 1}");
        _selectionBar = new TextSelectionBar(_web, this, AddCommentAsync);
        _notesPanel = new ReaderNotesPanel(_database, this, () => _book?.Id,
            LoadBookmarksAsync, OpenBookmarkAsync, OpenCommentAsync,
            note => _source?.Chapters.FirstOrDefault(chapter => chapter.Path == note.SpinePath)?.Title ??
                "Capítulo no disponible");

        var back = TextReaderChrome.Icon("nebula_back.png", "Volver a la biblioteca");
        back.Clicked += async (_, _) => await Shell.Current.GoToAsync("..");
        var contents = TextReaderChrome.Icon("nebula_contents.png", "Abrir índice del EPUB");
        contents.Clicked += OnContentsClicked;
        var marks = TextReaderChrome.Icon("nebula_notes.png", "Abrir marcadores y notas");
        marks.Clicked += OnBookmarksClicked;
        var addMark = TextReaderChrome.Icon("nebula_bookmark_add.png", "Añadir marcador en este pasaje");
        addMark.Clicked += OnAddBookmarkClicked;
        _optionsButton.Clicked += async (_, _) => await ToggleOptionsAsync();
        var header = TextReaderChrome.Header(_title, back, contents, _optionsButton);

        var previous = TextReaderChrome.Icon("nebula_previous.png", "Anterior capítulo o página del EPUB");
        previous.Clicked += async (_, _) => await ChangeChapterAsync(-1);
        var next = TextReaderChrome.Icon("nebula_next.png", "Siguiente capítulo o página del EPUB");
        next.Clicked += async (_, _) => await ChangeChapterAsync(1);
        SemanticProperties.SetDescription(_unitSlider, "Ir a capítulo o página del EPUB");
        SemanticProperties.SetDescription(_fractionSlider, "Avance dentro del capítulo");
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
        _fractionSlider.DragStarted += (_, _) =>
        {
            _fractionSliderDragging = true;
            CancelNavigationJump();
            PreviewFraction();
        };
        _fractionSlider.ValueChanged += (_, _) =>
        {
            if (_settingNavigationSliders || _source == null) return;
            PreviewFraction();
            if (!_fractionSliderDragging) ScheduleFractionJump();
        };
        _fractionSlider.DragCompleted += (_, _) =>
        {
            _fractionSliderDragging = false;
            _ = JumpToFractionAsync(_fractionSlider.Value / 100);
        };
        var unitRow = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto),
            new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 8 };
        unitRow.Add(_unitSliderLabel, 0, 0); unitRow.Add(_unitSlider, 1, 0);
        _fractionRow.Add(new Label { Text = "Avance", FontSize = 12, TextColor = Colors.White,
            VerticalOptions = LayoutOptions.Center }, 0, 0);
        _fractionRow.Add(_fractionSlider, 1, 0);
        var footer = TextReaderChrome.Navigation(_position, previous, next, unitRow, _fractionRow);
        _night.Clicked += async (_, _) => await ChangeTextStyleAsync(p => p.TextNightMode = !p.TextNightMode);
        _smaller.Clicked += async (_, _) => await ChangeTextStyleAsync(p => p.TextFontPercent = Math.Max(70, p.TextFontPercent - 10));
        _larger.Clicked += async (_, _) => await ChangeTextStyleAsync(p => p.TextFontPercent = Math.Min(200, p.TextFontPercent + 10));
        _family.Clicked += async (_, _) =>
        {
            var chosen = await TextFontPicker.ChooseAsync(this, _preferences.TextFontFamily);
            if (chosen is { } family) await ChangeTextStyleAsync(p => p.TextFontFamily = family);
        };
        var reset = TextReaderChrome.Icon("nebula_reset_book.png", "Restablecer fuente y tamaño de este libro");
        reset.Clicked += async (_, _) => await ChangeTextStyleAsync(p =>
        { p.TextNightMode = false; p.TextFontPercent = _settings.DefaultTextFontPercent; p.TextFontFamily = _settings.DefaultTextFontFamily; });
        _fullScreen.Clicked += (_, _) =>
        {
            _fullScreenService.ToggleFullScreen();
            SyncFullScreenButton();
        };
        _zoomIn.Clicked += async (_, _) => await SetFixedZoomAsync(Math.Min(300, _fixedZoomPercent + 25));
        _zoomOut.Clicked += async (_, _) => await SetFixedZoomAsync(Math.Max(75, _fixedZoomPercent - 25));
        var search = TextReaderChrome.Icon("nebula_search.png", "Buscar en el documento");
        search.Clicked += (_, _) => { HideOptions(); _searchPanel.Show(); };
        _optionsPanel = TextReaderChrome.Options(search, marks, addMark, _night, _smaller,
            _larger, _family, reset, _zoomOut, _zoomIn, _fullScreen);
        var toolbar = new Grid();
        toolbar.Add(_optionsPanel);
        toolbar.Add(_selectionBar);
        _selectionBar.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsVisible) && _selectionBar.IsVisible) HideOptions();
        };
        var root = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto),
            new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star),
            new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) } };
        root.Add(header, 0, 0); root.Add(_searchPanel, 0, 1); root.Add(_web, 0, 2);
        root.Add(_notesPanel, 0, 2);
        root.Add(toolbar, 0, 3); root.Add(footer, 0, 4);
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
        TextReaderChrome.SetSelected(_optionsButton, show,
            "Cerrar opciones de lectura", "Abrir opciones de lectura");
    }

    private void HideOptions()
    {
        if (_optionsPanel != null) _optionsPanel.IsVisible = false;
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
        SyncFullScreenButton();
        if (_loaded) { _progressTimer?.Start(); _selectionBar.Start(); return; }
        _loaded = true;
        try
        {
            if (_book == null) throw new InvalidOperationException("No se recibió el libro EPUB.");
            _book = await _database.GetBookByIdAsync(_book.Id) ?? _book;
            _preferences = await _database.GetReaderPreferencesAsync(_book.Id) ??
                new BookReaderPreferences { BookId = _book.Id, LayoutMode = _settings.LayoutMode,
                    PageFitMode = _settings.PageFitMode, RightToLeftManga = _settings.RightToLeftMangaMode,
                    VisualFilter = _settings.VisualFilter,
                    TextNightMode = _settings.VisualFilter == ReaderVisualFilter.NightInvert,
                    TextFontPercent = _settings.DefaultTextFontPercent, TextFontFamily = _settings.DefaultTextFontFamily };
            _source = await _sources.CreateAsync(_book.FilePath) as EpubBookSource
                ?? throw new InvalidDataException("El archivo no es un EPUB válido.");
            _chapterIndex = Math.Max(0, _source.Chapters.ToList().FindIndex(c => c.Path == _book.EpubSpinePath));
            if (_book.EpubSpinePath == null) _chapterIndex = Math.Clamp(_book.CurrentPage - 1, 0, _source.PageCount - 1);
            _progressTimer = Dispatcher.CreateTimer();
            _progressTimer.Interval = TimeSpan.FromSeconds(2);
            _progressTimer.Tick += async (_, _) => await PersistPositionAsync();
            await OpenChapterAsync(_chapterIndex, _book.EpubTextOffset, _book.EpubScrollFraction);
            _progressTimer.Start();
            _selectionBar.Start();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("No se pudo abrir el EPUB", ex.Message, "Cerrar");
            await Shell.Current.GoToAsync("..");
        }
    }

    protected override async void OnDisappearing()
    {
        _loaded = false;
        CancelNavigationJump();
        _progressTimer?.Stop();
        _selectionBar.Stop();
        HideOptions();
        _searchPanel.Hide();
        _notesPanel.Hide();
        await PersistPositionAsync(force: true);
        _source?.Dispose();
        _source = null;
        base.OnDisappearing();
    }

    public async Task CloseAsync() => await PersistPositionAsync(force: true);

    private async Task OpenChapterAsync(int index, int offset = 0, double fraction = 0, string? fragment = null, bool reload = false)
    {
        if (_source == null || (uint)index >= _source.PageCount) return;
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
        TextReaderChrome.SetSelected(_night, _preferences.TextNightMode,
            "Desactivar modo nocturno", "Activar modo nocturno");
        _title.Text = _source.Title;
        SyncNavigationUi(fraction);
        if (sameChapter && !reload)
        {
            _ready = false;
            _fractionSlider.IsEnabled = false;
            await RestorePositionAsync(offset, fraction, fragment);
            await Task.Delay(150);
            await RestorePositionAsync(offset, fraction, fragment);
            _ready = true;
            var position = await ReadPositionAsync();
            SyncNavigationUi(position.Fraction);
            return;
        }
        _ready = false;
        _fractionSlider.IsEnabled = false;
        _web.BackgroundColor = _preferences.TextNightMode ? Color.FromArgb("#121018") : Colors.White;
        _web.Source = new HtmlWebViewSource { Html = _source.BuildChapterHtml(index, _preferences) };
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
            if (!_fractionSliderDragging) _fractionSlider.Value = percent;
            _unitSliderLabel.Text = chapter.FixedLayout ? "Página" : "Capítulo";
            _fractionRow.IsVisible = !chapter.FixedLayout;
            _fractionSlider.IsEnabled = !chapter.FixedLayout && _ready;
        }
        finally { _settingNavigationSliders = false; }
        if (!_unitSliderDragging && !_fractionSliderDragging)
            _position.Text = $"{chapter.Title} · {_chapterIndex + 1}/{_source.PageCount}" +
                (chapter.FixedLayout ? " · diseño fijo" : $" · {percent}%");
    }

    private void PreviewUnit()
    {
        if (_source == null) return;
        var target = Math.Clamp((int)Math.Round(_unitSlider.Value), 1, _source.PageCount);
        var chapter = _source.Chapters[target - 1];
        _position.Text = $"{chapter.Title} · {target}/{_source.PageCount}";
    }

    private void PreviewFraction()
    {
        if (_source == null) return;
        _position.Text = $"{_source.Chapters[_chapterIndex].Title} · " +
            $"{(int)Math.Round(_fractionSlider.Value)}% del capítulo";
    }

    private void CancelNavigationJump()
    {
        _navigationGeneration++;
        try { _unitJumpDelay?.Cancel(); }
        catch (ObjectDisposedException) { }
        try { _fractionJumpDelay?.Cancel(); }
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

    private void ScheduleFractionJump()
    {
        try { _fractionJumpDelay?.Cancel(); }
        catch (ObjectDisposedException) { }
        var cancellation = new CancellationTokenSource();
        _fractionJumpDelay = cancellation;
        _ = DebouncedFractionJumpAsync(cancellation);
    }

    private async Task DebouncedFractionJumpAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(400, cancellation.Token);
            if (!_fractionSliderDragging && !cancellation.IsCancellationRequested)
                await JumpToFractionAsync(_fractionSlider.Value / 100);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_fractionJumpDelay, cancellation)) _fractionJumpDelay = null;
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
            await DisplayAlertAsync("No se pudo abrir el capítulo", ex.Message, "Cerrar");
            SyncNavigationUi(_book?.EpubScrollFraction ?? 0);
        }
    }

    private async Task JumpToFractionAsync(double fraction)
    {
        if (_source == null || !_loaded || !_ready || _source.Chapters[_chapterIndex].FixedLayout) return;
        CancelNavigationJump();
        var generation = _navigationGeneration;
        var target = Math.Clamp(fraction, 0, 1).ToString(CultureInfo.InvariantCulture);
        try
        {
            await _web.EvaluateJavaScriptAsync("(() => {const max=Math.max(0," +
                "document.documentElement.scrollHeight-innerHeight,document.body.scrollHeight-innerHeight);" +
                $"window.scrollTo(0,{target}*max);return true;}})()");
            await Task.Delay(100);
            if (generation != _navigationGeneration || !_loaded) return;
            var position = await ReadPositionAsync();
            if (generation != _navigationGeneration || !_loaded) return;
            await PersistChapterStartAsync(position.Offset, position.Fraction);
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("No se pudo ir al pasaje", ex.Message, "Cerrar");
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
        var position = await ReadPositionAsync();
        SyncNavigationUi(position.Fraction);
        if (_pendingSearchHit is { } hit && hit.UnitIndex == _chapterIndex)
        {
            await TextWebInteraction.HighlightAsync(_web, hit.TextOffset, hit.Length);
            _pendingSearchHit = null;
        }
    }

    private async Task SearchDocumentAsync(string term, IProgress<DocumentSearchProgress> progress,
        CancellationToken cancellationToken)
    {
        if (_book == null) return;
        var opened = await Task.Run(() => _sources.CreateAsync(_book.FilePath, cancellationToken), cancellationToken);
        if (opened is not EpubBookSource source)
        {
            opened.Dispose();
            throw new InvalidDataException("El archivo no es un EPUB válido.");
        }
        using (source)
            await DocumentTextSearch.SearchAsync(source.PageCount,
                (index, token) => { token.ThrowIfCancellationRequested(); return source.ReadChapterText(index); },
                term, progress, cancellationToken);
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
        var (offset, fraction) = await ReadPositionAsync();
        change(_preferences);
        TextReaderChrome.SetSelected(_night, _preferences.TextNightMode,
            "Desactivar modo nocturno", "Activar modo nocturno");
        await _database.SaveReaderPreferencesAsync(_preferences);
        _pendingOffset = offset;
        _pendingFraction = fraction;
        var css = ReadingTextStyle.BuildCss(_preferences, _source.Chapters[_chapterIndex].FixedLayout);
        var script = "(() => {let style=document.getElementById('nebula-reader-style');" +
            "if(!style){style=document.createElement('style');style.id='nebula-reader-style';document.head.appendChild(style);}" +
            $"style.textContent={JsonSerializer.Serialize(css)};return true;}})()";
        try { await _web.EvaluateJavaScriptAsync(script); }
        catch { await OpenChapterAsync(_chapterIndex, offset, fraction, reload: true); }
        _web.BackgroundColor = _preferences.TextNightMode ? Color.FromArgb("#121018") : Colors.White;
        await Task.Delay(80);
        if (offset > 0 || fraction > .001) await RestorePositionAsync(offset, fraction, null);
        var updated = await ReadPositionAsync();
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
        var script = $"(() => {{const fragment={JsonSerializer.Serialize(fragment)};" +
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
            var (offset, fraction) = await ReadPositionAsync();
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

    private async void OnContentsClicked(object? sender, EventArgs e)
    {
        HideOptions();
        if (_source == null) return;
        var items = _source.Navigation.Take(100).ToArray();
        var labels = items.Select((item, index) => $"{index + 1}. {item.Title}").ToArray();
        var selected = await DisplayActionSheetAsync("Índice", "Cancelar", null, labels);
        var position = Array.IndexOf(labels, selected);
        if (position < 0) return;
        var nav = items[position];
        var chapter = _source.Chapters.ToList().FindIndex(item => item.Path == nav.Path);
        if (chapter < 0) return;
        CancelNavigationJump();
        var generation = _navigationGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _navigationGeneration || !_loaded) return;
        await OpenChapterAsync(chapter, fragment: nav.Fragment);
        if (generation == _navigationGeneration && _loaded && _chapterIndex == chapter)
            await PersistChapterStartAsync();
    }

    private async void OnAddBookmarkClicked(object? sender, EventArgs e)
    {
        if (_source == null || _book == null) return;
        var (offset, fraction) = await ReadPositionAsync();
        var path = _source.Chapters[_chapterIndex].Path;
        await _database.SetEpubBookmarkAsync(new EpubBookmark
        {
            Id = EpubBookmark.CreateId(_book.Id, path, offset), BookId = _book.Id,
            SpinePath = path, TextOffset = offset, ScrollFraction = fraction
        }, true);
    }

    private async void OnBookmarksClicked(object? sender, EventArgs e)
    {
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
            return new ReaderNoteBookmark(
                $"{(_source.Chapters.ElementAtOrDefault(chapter)?.Title ?? "Capítulo")} · {mark.TextOffset}",
                mark.SpinePath, chapter + 1, mark.TextOffset, mark.ScrollFraction);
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
            await DisplayAlertAsync("Fragmento extenso", "Selecciona un fragmento más corto para comentarlo.", "Cerrar");
            return;
        }
        var comment = await DisplayPromptAsync("Comentar fragmento", $"«{anchor.Quote[..Math.Min(120, anchor.Quote.Length)]}»",
            "Guardar", "Cancelar", maxLength: 4000);
        if (string.IsNullOrWhiteSpace(comment)) return;
        await _database.SaveFragmentCommentAsync(new FragmentComment
        {
            BookId = _book.Id, Format = BookFormat.Epub,
            SpinePath = _source.Chapters[_chapterIndex].Path, PageNumber = _chapterIndex + 1,
            TextOffset = anchor.Start, Quote = anchor.Quote, AnchorText = anchor.AnchorText,
            Prefix = anchor.Prefix, Suffix = anchor.Suffix, Comment = comment.Trim()
        });
        await _selectionBar.ClearAsync();
    }

    private async Task OpenCommentAsync(FragmentComment note)
    {
        if (_source == null) return;
        var chapter = _source.Chapters.ToList().FindIndex(item => item.Path == note.SpinePath);
        if (chapter < 0)
        {
            await DisplayAlertAsync("Cita conservada", $"No se encontró el capítulo original.\n\n«{note.Quote}»", "Cerrar");
            return;
        }
        int? offset;
        try { offset = FragmentCommentAnchor.Locate(_source.ReadChapterText(chapter), note); }
        catch { offset = null; }
        CancelNavigationJump();
        var generation = _navigationGeneration;
        await PersistPositionAsync(force: true);
        if (generation != _navigationGeneration || !_loaded) return;
        if (offset == null)
        {
            await OpenChapterAsync(chapter);
            await DisplayAlertAsync("Cita conservada", $"El texto del libro cambió y no se pudo ubicar el fragmento.\n\n«{note.Quote}»", "Cerrar");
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
}
