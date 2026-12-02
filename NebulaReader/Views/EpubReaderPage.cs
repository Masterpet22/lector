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
    private readonly WebView _web = new() { BackgroundColor = Colors.White };
    private readonly Label _title = new() { FontSize = 16, FontAttributes = FontAttributes.Bold,
        TextColor = Colors.White, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Label _position = new() { FontSize = 13, TextColor = Colors.White,
        HorizontalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center };
    private IDispatcherTimer? _progressTimer;
    private readonly SemaphoreSlim _progressLock = new(1, 1);
    private readonly Button _zoomIn = new() { Text = "Zoom +", IsVisible = false };
    private readonly Button _zoomOut = new() { Text = "Zoom −", IsVisible = false };
    private readonly Button _smaller = new() { Text = "A−" };
    private readonly Button _larger = new() { Text = "A+" };
    private readonly Button _family = new() { Text = "Fuente" };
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

    public EpubReaderPage(IBookSourceFactory sources, ILibraryDatabase database, IReaderSettingsService settings)
    {
        _sources = sources;
        _database = database;
        _settings = settings;
        Title = "EPUB";
        BackgroundColor = Color.FromArgb("#08070E");
        Shell.SetNavBarIsVisible(this, false);
        _web.Navigating += (_, e) =>
        {
            if (e.Url is { } url && !url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                !url.Equals("file:///android_asset/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        _web.Navigated += OnNavigated;

        var back = new Button { Text = "‹", WidthRequest = 52 };
        back.Clicked += async (_, _) => await Shell.Current.GoToAsync("..");
        var contents = new Button { Text = "Índice" };
        contents.Clicked += OnContentsClicked;
        var marks = new Button { Text = "Marcadores" };
        marks.Clicked += OnBookmarksClicked;
        var addMark = new Button { Text = "☆", WidthRequest = 52 };
        addMark.Clicked += OnAddBookmarkClicked;
        var header = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto),
            new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto),
            new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) },
            Padding = new Thickness(8, 6), ColumnSpacing = 6 };
        header.Add(back, 0, 0); header.Add(_title, 1, 0); header.Add(contents, 2, 0);
        header.Add(marks, 3, 0); header.Add(addMark, 4, 0);

        var previous = new Button { Text = "‹ Anterior" };
        previous.Clicked += async (_, _) => await ChangeChapterAsync(-1);
        var next = new Button { Text = "Siguiente ›" };
        next.Clicked += async (_, _) => await ChangeChapterAsync(1);
        var footer = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto),
            new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            Padding = new Thickness(8, 6), ColumnSpacing = 8 };
        footer.Add(previous, 0, 0); footer.Add(_position, 1, 0); footer.Add(next, 2, 0);
        var night = new Button { Text = "Noche" };
        night.Clicked += async (_, _) => await ChangeTextStyleAsync(p => p.TextNightMode = !p.TextNightMode);
        _smaller.Clicked += async (_, _) => await ChangeTextStyleAsync(p => p.TextFontPercent = Math.Max(70, p.TextFontPercent - 10));
        _larger.Clicked += async (_, _) => await ChangeTextStyleAsync(p => p.TextFontPercent = Math.Min(200, p.TextFontPercent + 10));
        _family.Clicked += async (_, _) => await ChangeTextStyleAsync(p => p.TextFontFamily =
            (TextFontFamily)(((int)p.TextFontFamily + 1) % 3));
        var reset = new Button { Text = "Restablecer" };
        reset.Clicked += async (_, _) => await ChangeTextStyleAsync(p =>
        { p.TextNightMode = false; p.TextFontPercent = 100; p.TextFontFamily = TextFontFamily.Serif; });
        _zoomIn.Clicked += async (_, _) => await SetFixedZoomAsync(Math.Min(300, _fixedZoomPercent + 25));
        _zoomOut.Clicked += async (_, _) => await SetFixedZoomAsync(Math.Max(75, _fixedZoomPercent - 25));
        var controls = new HorizontalStackLayout { Spacing = 6, Padding = new Thickness(8, 2) };
        foreach (var button in new[] { night, _smaller, _larger, _family, reset, _zoomOut, _zoomIn })
            controls.Children.Add(button);
        var options = new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = controls };
        var root = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto),
            new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) } };
        root.Add(header, 0, 0); root.Add(_web, 0, 1); root.Add(options, 0, 2); root.Add(footer, 0, 3);
        Content = root;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("Book", out var value) && value is BookItem book) _book = book;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) { _progressTimer?.Start(); return; }
        _loaded = true;
        try
        {
            if (_book == null) throw new InvalidOperationException("No se recibió el libro EPUB.");
            _book = await _database.GetBookByIdAsync(_book.Id) ?? _book;
            _preferences = await _database.GetReaderPreferencesAsync(_book.Id) ??
                new BookReaderPreferences { BookId = _book.Id, LayoutMode = _settings.LayoutMode,
                    PageFitMode = _settings.PageFitMode, RightToLeftManga = _settings.RightToLeftMangaMode,
                    VisualFilter = _settings.VisualFilter,
                    TextNightMode = _settings.VisualFilter == ReaderVisualFilter.NightInvert };
            _source = await _sources.CreateAsync(_book.FilePath) as EpubBookSource
                ?? throw new InvalidDataException("El archivo no es un EPUB válido.");
            _chapterIndex = Math.Max(0, _source.Chapters.ToList().FindIndex(c => c.Path == _book.EpubSpinePath));
            if (_book.EpubSpinePath == null) _chapterIndex = Math.Clamp(_book.CurrentPage - 1, 0, _source.PageCount - 1);
            _progressTimer = Dispatcher.CreateTimer();
            _progressTimer.Interval = TimeSpan.FromSeconds(2);
            _progressTimer.Tick += async (_, _) => await PersistPositionAsync();
            await OpenChapterAsync(_chapterIndex, _book.EpubTextOffset, _book.EpubScrollFraction);
            _progressTimer.Start();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("No se pudo abrir el EPUB", ex.Message, "Cerrar");
            await Shell.Current.GoToAsync("..");
        }
    }

    protected override async void OnDisappearing()
    {
        _progressTimer?.Stop();
        await PersistPositionAsync(force: true);
        _source?.Dispose();
        _source = null;
        _loaded = false;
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
        _title.Text = _source.Title;
        _position.Text = $"{chapter.Title} · {index + 1}/{_source.PageCount}" +
            (chapter.FixedLayout ? " · diseño fijo" : "");
        if (sameChapter && !reload)
        {
            _ready = false;
            await RestorePositionAsync(offset, fraction, fragment);
            await Task.Delay(150);
            await RestorePositionAsync(offset, fraction, fragment);
            _ready = true;
            return;
        }
        _ready = false;
        _web.BackgroundColor = _preferences.TextNightMode ? Color.FromArgb("#121018") : Colors.White;
        _web.Source = new HtmlWebViewSource { Html = _source.BuildChapterHtml(index, _preferences) };
    }

    private async void OnNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success) return;
        await Task.Delay(150);
        if (_source?.Chapters[_chapterIndex].FixedLayout == true)
            await ApplyFixedZoomAsync();
        await RestorePositionAsync(_pendingOffset, _pendingFraction, _pendingFragment);
        await Task.Delay(150);
        await RestorePositionAsync(_pendingOffset, _pendingFraction, _pendingFragment);
        _ready = true;
    }

    private async Task ChangeTextStyleAsync(Action<BookReaderPreferences> change)
    {
        if (_source == null || _book == null) return;
        var (offset, fraction) = await ReadPositionAsync();
        change(_preferences);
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
        await PersistPositionAsync(force: true);
        await OpenChapterAsync(target);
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
        if (_source == null) return;
        var items = _source.Navigation.Take(100).ToArray();
        var labels = items.Select((item, index) => $"{index + 1}. {item.Title}").ToArray();
        var selected = await DisplayActionSheetAsync("Índice", "Cancelar", null, labels);
        var position = Array.IndexOf(labels, selected);
        if (position < 0) return;
        var nav = items[position];
        var chapter = _source.Chapters.ToList().FindIndex(item => item.Path == nav.Path);
        if (chapter < 0) return;
        await PersistPositionAsync(force: true);
        await OpenChapterAsync(chapter, fragment: nav.Fragment);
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
        if (_source == null || _book == null) return;
        var marks = (await _database.GetEpubBookmarksAsync(_book.Id)).OrderBy(m =>
            _source.Chapters.ToList().FindIndex(c => c.Path == m.SpinePath)).ThenBy(m => m.TextOffset).ToArray();
        if (marks.Length == 0) { await DisplayAlertAsync("Marcadores", "No hay marcadores EPUB.", "Cerrar"); return; }
        var labels = marks.Select((mark, index) =>
        {
            var chapter = _source.Chapters.ToList().FindIndex(c => c.Path == mark.SpinePath);
            return $"{index + 1}. {(_source.Chapters.ElementAtOrDefault(chapter)?.Title ?? "Capítulo")} · {mark.TextOffset}";
        }).ToArray();
        var selected = await DisplayActionSheetAsync("Marcadores", "Cancelar", null, labels);
        var position = Array.IndexOf(labels, selected);
        if (position < 0) return;
        var target = marks[position];
        var chapterIndex = _source.Chapters.ToList().FindIndex(c => c.Path == target.SpinePath);
        if (chapterIndex < 0) return;
        await PersistPositionAsync(force: true);
        await OpenChapterAsync(chapterIndex, target.TextOffset, target.ScrollFraction);
        await PersistChapterStartAsync(target.TextOffset, target.ScrollFraction);
    }
}
