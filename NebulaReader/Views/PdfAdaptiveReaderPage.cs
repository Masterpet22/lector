using System.Globalization;
using System.Text.Json;
using Microsoft.Maui.Dispatching;
using NebulaReader.Models;
using NebulaReader.Services;

namespace NebulaReader.Views;

/// <summary>Page-based, local PDF text view with the original page always available.</summary>
public sealed class PdfAdaptiveReaderPage : ContentPage, IQueryAttributable
{
    private readonly ILibraryDatabase _database;
    private readonly IReaderSettingsService _settings;
    private readonly WebView _web = new();
    private readonly Label _title = new() { FontSize = 16, FontAttributes = FontAttributes.Bold,
        TextColor = Colors.White, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Label _position = new() { FontSize = 13, TextColor = Colors.White,
        HorizontalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center };
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private IDispatcherTimer? _timer;
    private PdfTextExtractor? _extractor;
    private PdfTextPage? _pageData;
    private BookReaderPreferences _preferences = new();
    private BookItem? _book;
    private int _pageNumber;
    private int _pendingOffset;
    private double _pendingFraction;
    private bool _ready;
    private bool _loaded;
    private int _lastSavedPage = -1;
    private int _lastSavedOffset = -1;
    private double _lastSavedFraction = -1;

    public PdfAdaptiveReaderPage(ILibraryDatabase database, IReaderSettingsService settings)
    {
        _database = database;
        _settings = settings;
        Title = "Texto PDF";
        BackgroundColor = Color.FromArgb("#08070E");
        Shell.SetNavBarIsVisible(this, false);
        _web.Navigating += (_, e) =>
        {
            if (e.Url is { } url && !url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                !url.Equals("file:///android_asset/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        _web.Navigated += OnNavigated;

        var original = new Button { Text = "Página original" };
        original.Clicked += async (_, _) => await ReturnToOriginalAsync();
        var header = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star),
            new ColumnDefinition(GridLength.Auto) }, Padding = new Thickness(8, 6), ColumnSpacing = 6 };
        header.Add(_title, 0, 0); header.Add(original, 1, 0);

        var night = new Button { Text = "Noche" };
        night.Clicked += async (_, _) => await ChangeStyleAsync(p => p.TextNightMode = !p.TextNightMode);
        var smaller = new Button { Text = "A−" };
        smaller.Clicked += async (_, _) => await ChangeStyleAsync(p => p.TextFontPercent = Math.Max(70, p.TextFontPercent - 10));
        var larger = new Button { Text = "A+" };
        larger.Clicked += async (_, _) => await ChangeStyleAsync(p => p.TextFontPercent = Math.Min(200, p.TextFontPercent + 10));
        var family = new Button { Text = "Fuente" };
        family.Clicked += async (_, _) => await ChangeStyleAsync(p => p.TextFontFamily =
            (TextFontFamily)(((int)p.TextFontFamily + 1) % 3));
        var reset = new Button { Text = "Restablecer" };
        reset.Clicked += async (_, _) => await ChangeStyleAsync(p =>
        { p.TextNightMode = false; p.TextFontPercent = 100; p.TextFontFamily = TextFontFamily.Serif; });
        var controls = new HorizontalStackLayout { Spacing = 6, Padding = new Thickness(8, 2) };
        foreach (var button in new[] { night, smaller, larger, family, reset }) controls.Children.Add(button);
        var options = new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = controls };

        var previous = new Button { Text = "‹ Anterior" };
        previous.Clicked += async (_, _) => await ChangePageAsync(-1);
        var next = new Button { Text = "Siguiente ›" };
        next.Clicked += async (_, _) => await ChangePageAsync(1);
        var footer = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto),
            new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            Padding = new Thickness(8, 6), ColumnSpacing = 8 };
        footer.Add(previous, 0, 0); footer.Add(_position, 1, 0); footer.Add(next, 2, 0);
        var root = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto),
            new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) } };
        root.Add(header, 0, 0); root.Add(_web, 0, 1); root.Add(options, 0, 2); root.Add(footer, 0, 3);
        Content = root;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("Book", out var value) && value is BookItem book) _book = book;
        if (query.TryGetValue("Page", out var page) && page is int number) _pageNumber = number;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) { _timer?.Start(); return; }
        _loaded = true;
        try
        {
            if (_book == null) throw new InvalidOperationException("No se recibió el PDF.");
            _book = await _database.GetBookByIdAsync(_book.Id) ?? _book;
            _preferences = await _database.GetReaderPreferencesAsync(_book.Id) ??
                new BookReaderPreferences { BookId = _book.Id, LayoutMode = _settings.LayoutMode,
                    PageFitMode = _settings.PageFitMode, RightToLeftManga = _settings.RightToLeftMangaMode,
                    VisualFilter = _settings.VisualFilter,
                    TextNightMode = _settings.VisualFilter == ReaderVisualFilter.NightInvert };
            _extractor = await PdfTextExtractor.OpenAsync(_book.FilePath);
            if (_pageNumber <= 0) _pageNumber = Math.Clamp(_book.CurrentPage, 1, _extractor.PageCount);
            _timer = Dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(2);
            _timer.Tick += async (_, _) => await PersistPositionAsync();
            await OpenPageAsync(_pageNumber,
                _pageNumber == _book.CurrentPage ? _book.PdfTextOffset : 0,
                _pageNumber == _book.CurrentPage ? _book.PdfScrollFraction : 0);
            _timer.Start();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("No se pudo abrir el texto PDF", ex.Message, "Cerrar");
            await Shell.Current.GoToAsync("..");
        }
    }

    protected override async void OnDisappearing()
    {
        _timer?.Stop();
        await PersistPositionAsync(force: true);
        if (_book != null) await (FindOriginalReader()?.GoToPdfPageAsync(_pageNumber,
            _book.PdfTextOffset, _book.PdfScrollFraction) ?? Task.CompletedTask);
        _extractor?.Dispose();
        _extractor = null;
        _loaded = false;
        base.OnDisappearing();
    }

    private async Task OpenPageAsync(int pageNumber, int offset = 0, double fraction = 0)
    {
        if (_extractor == null || pageNumber < 1 || pageNumber > _extractor.PageCount) return;
        _ready = false;
        _pageNumber = pageNumber;
        _pendingOffset = Math.Max(0, offset);
        _pendingFraction = Math.Clamp(fraction, 0, 1);
        _pageData = await Task.Run(() => _extractor.ExtractPage(pageNumber));
        if (!_pageData.HasText)
        {
            await PersistStartAsync();
            await DisplayAlertAsync("Página sin texto", "Esta página no tiene una capa de texto. Se mostrará la página original.", "Entendido");
            await ReturnToOriginalAsync();
            return;
        }
        _title.Text = _book?.Title ?? "PDF";
        _position.Text = $"Página {pageNumber}/{_extractor.PageCount}";
        RenderPage();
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
    }

    private async Task ChangePageAsync(int step)
    {
        if (_extractor == null || _pageNumber + step < 1 || _pageNumber + step > _extractor.PageCount) return;
        await PersistPositionAsync(force: true);
        await OpenPageAsync(_pageNumber + step);
        await PersistStartAsync();
    }

    private async Task ChangeStyleAsync(Action<BookReaderPreferences> change)
    {
        if (_book == null || _pageData == null) return;
        var (offset, fraction) = await ReadPositionAsync();
        change(_preferences);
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
        if (offset > 0 || fraction > .001) await RestorePositionAsync(offset, fraction);
        var updated = await ReadPositionAsync();
        await PersistStartAsync(updated.Offset, updated.Fraction);
    }

    private async Task ReturnToOriginalAsync()
    {
        await PersistPositionAsync(force: true);
        if (_book != null) await (FindOriginalReader()?.GoToPdfPageAsync(_pageNumber,
            _book.PdfTextOffset, _book.PdfScrollFraction) ?? Task.CompletedTask);
        await Shell.Current.GoToAsync("..");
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
            if (_book == null || _extractor == null || _pageData?.HasText != true) return;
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
