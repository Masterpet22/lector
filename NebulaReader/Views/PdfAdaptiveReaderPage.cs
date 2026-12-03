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
    private readonly WebView _web = new();
    private readonly Label _title = new() { FontSize = 16, FontAttributes = FontAttributes.Bold,
        TextColor = Colors.White, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Label _position = new() { FontSize = 13, TextColor = Colors.White,
        HorizontalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center };
    private readonly DocumentSearchPanel _searchPanel;
    private readonly TextSelectionBar _selectionBar;
    private readonly ReaderNotesPanel _notesPanel;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private IDispatcherTimer? _timer;
    private PdfTextExtractor? _extractor;
    private PdfBookSource? _imagePageSource;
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
    private DocumentSearchHit? _pendingSearchHit;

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
        _searchPanel = new DocumentSearchPanel(SearchDocumentAsync, NavigateToSearchHitAsync,
            index => $"Página {index + 1}");
        _selectionBar = new TextSelectionBar(_web, this, AddCommentAsync);
        _notesPanel = new ReaderNotesPanel(_database, this, () => _book?.Id,
            LoadBookmarksAsync, OpenBookmarkAsync, OpenCommentAsync,
            note => $"Página {note.PageNumber}");

        var original = new Button { Text = "Página original" };
        original.Clicked += async (_, _) => await ReturnToOriginalAsync();
        var notes = new Button { Text = "Notas" };
        notes.Clicked += async (_, _) =>
        {
            await _selectionBar.ClearAsync();
            await _notesPanel.ShowAsync(true);
        };
        var header = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star),
            new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) },
            Padding = new Thickness(8, 6), ColumnSpacing = 6 };
        header.Add(_title, 0, 0); header.Add(notes, 1, 0); header.Add(original, 2, 0);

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
        var search = new Button { Text = "Buscar en el documento" };
        search.Clicked += (_, _) => _searchPanel.Show();
        foreach (var button in new[] { search, night, smaller, larger, family, reset }) controls.Children.Add(button);
        var options = new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = controls };
        var toolbar = new Grid();
        toolbar.Add(options);
        toolbar.Add(_selectionBar);

        var previous = new Button { Text = "‹ Anterior" };
        previous.Clicked += async (_, _) => await ChangePageAsync(-1);
        var next = new Button { Text = "Siguiente ›" };
        next.Clicked += async (_, _) => await ChangePageAsync(1);
        var footer = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto),
            new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            Padding = new Thickness(8, 6), ColumnSpacing = 8 };
        footer.Add(previous, 0, 0); footer.Add(_position, 1, 0); footer.Add(next, 2, 0);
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
        if (query.TryGetValue("Page", out var page) && page is int number) _pageNumber = number;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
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
            _selectionBar.Start();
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
        _selectionBar.Stop();
        _searchPanel.Hide();
        _notesPanel.Hide();
        await PersistPositionAsync(force: true);
        if (_book != null) await (FindOriginalReader()?.GoToPdfPageAsync(_pageNumber,
            _book.PdfTextOffset, _book.PdfScrollFraction) ?? Task.CompletedTask);
        _extractor?.Dispose();
        _extractor = null;
        _imagePageSource?.Dispose();
        _imagePageSource = null;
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
            try
            {
                if (_book == null) throw new InvalidOperationException("No se recibió el PDF.");
                _imagePageSource ??= await PdfBookSource.OpenAsync(_book.FilePath, _book.Title);
                using var bitmap = await _imagePageSource.GetPageBitmapAsync(pageNumber - 1, 1600);
                var imageData = await Task.Run(() =>
                {
                    using var encoded = bitmap?.Encode(SKEncodedImageFormat.Jpeg, 88);
                    return encoded?.ToArray();
                });
                if (imageData != null)
                    _pageData = _pageData with { Images =
                        [new PdfImageElement(imageData, 0, 0, _pageData.Width,
                            _pageData.Height, "image/jpeg")] };
            }
            catch
            {
                // Embedded images may still provide a readable page; otherwise use the original.
            }
            if (_pageData.Images.Count == 0)
            {
                await PersistStartAsync();
                await DisplayAlertAsync("Página sin contenido adaptable",
                    "No se pudieron mostrar sus imágenes. Se abrirá la página original.", "Entendido");
                await ReturnToOriginalAsync();
                return;
            }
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
            (index, token) =>
            {
                token.ThrowIfCancellationRequested();
                return string.Concat(source.ExtractPage(index + 1, includeImages: false).Text.Select(block => block.Text));
            }, term, progress, cancellationToken);
    }

    private async Task NavigateToSearchHitAsync(DocumentSearchHit hit)
    {
        if (_extractor == null || hit.UnitIndex < 0 || hit.UnitIndex >= _extractor.PageCount) return;
        await PersistPositionAsync(force: true);
        _pendingSearchHit = hit;
        await OpenPageAsync(hit.UnitIndex + 1, hit.TextOffset);
        await PersistStartAsync(hit.TextOffset);
    }

    private async Task ChangePageAsync(int step)
    {
        if (_extractor == null || _pageNumber + step < 1 || _pageNumber + step > _extractor.PageCount) return;
        await PersistPositionAsync(force: true);
        await OpenPageAsync(_pageNumber + step);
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
        await PersistPositionAsync(force: true);
        await OpenPageAsync(bookmark.PageNumber);
        await PersistStartAsync();
    }

    private async Task AddCommentAsync(TextWebInteraction.SelectionAnchor anchor)
    {
        if (_book == null || _pageData == null) return;
        if (anchor.AnchorText.Length > 20000 || anchor.Quote.Length > 20000)
        {
            await DisplayAlertAsync("Fragmento extenso", "Selecciona un fragmento más corto para comentarlo.", "Cerrar");
            return;
        }
        var comment = await DisplayPromptAsync("Comentar fragmento", $"«{anchor.Quote[..Math.Min(120, anchor.Quote.Length)]}»",
            "Guardar", "Cancelar", maxLength: 4000);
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
        await _database.SaveFragmentCommentAsync(new FragmentComment
        {
            BookId = _book.Id, Format = BookFormat.Pdf, PageNumber = _pageNumber,
            TextOffset = anchor.Start, Quote = anchor.Quote, AnchorText = anchor.AnchorText,
            Prefix = anchor.Prefix, Suffix = anchor.Suffix, Comment = comment.Trim(),
            PdfLeft = blocks.Min(block => block.Left), PdfBottom = blocks.Min(block => block.Bottom),
            PdfRight = blocks.Max(block => block.Right), PdfTop = blocks.Max(block => block.Top)
        });
        await _selectionBar.ClearAsync();
    }

    private async Task OpenCommentAsync(FragmentComment note)
    {
        if (_extractor == null || note.PageNumber < 1 || note.PageNumber > _extractor.PageCount) return;
        int? offset;
        try
        {
            var page = note.PageNumber == _pageNumber && _pageData != null ? _pageData :
                await Task.Run(() => _extractor.ExtractPage(note.PageNumber, includeImages: false));
            var text = string.Concat(page.Text.Select(block => block.Text));
            offset = FragmentCommentAnchor.Locate(text, note);
        }
        catch { offset = null; }
        await PersistPositionAsync(force: true);
        if (offset == null)
        {
            await OpenPageAsync(note.PageNumber);
            await DisplayAlertAsync("Cita conservada", $"El texto del PDF cambió y no se pudo ubicar el fragmento.\n\n«{note.Quote}»", "Cerrar");
            return;
        }
        _pendingSearchHit = new DocumentSearchHit(note.PageNumber - 1, offset.Value, note.AnchorText.Length, "");
        await OpenPageAsync(note.PageNumber, offset.Value);
        await PersistStartAsync(offset.Value);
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
