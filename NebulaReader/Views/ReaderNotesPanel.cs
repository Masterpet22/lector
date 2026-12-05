using NebulaReader.Models;
using NebulaReader.Services;

namespace NebulaReader.Views;

internal enum ReaderNotesTab
{
    Bookmarks = 0,
    Highlights = 1,
    Comments = 2,
    Drawings = 3
}

internal sealed record ReaderNoteBookmark(string Label, string? SpinePath, int PageNumber,
    int TextOffset, double ScrollFraction);

/// <summary>Shared navigation panel for page/chapter bookmarks, persistent highlights, comments, and PDF drawings.</summary>
internal sealed class ReaderNotesPanel : ContentView
{
    private readonly ILibraryDatabase _database;
    private readonly ContentPage _owner;
    private readonly Func<string?> _bookId;
    private readonly Func<Task<IReadOnlyList<ReaderNoteBookmark>>> _loadBookmarks;
    private readonly Func<ReaderNoteBookmark, Task> _openBookmark;
    private readonly Func<FragmentComment, Task> _openComment;
    private readonly Func<FragmentComment, string> _location;
    private readonly Func<TextHighlight, Task>? _openHighlight;
    private readonly Func<TextHighlight, string>? _highlightLocation;
    private readonly Func<PdfPageDrawing, Task>? _openDrawing;
    private readonly Func<Task>? _onAnnotationsChanged;
    private readonly VerticalStackLayout _items = new() { Spacing = 8, Padding = new Thickness(10, 8) };
    private readonly Button _bookmarksTab;
    private readonly Button _highlightsTab;
    private readonly Button _commentsTab;
    private readonly Button _drawingsTab;
    private ReaderNotesTab _activeTab = ReaderNotesTab.Comments;

    public ReaderNotesPanel(ILibraryDatabase database, ContentPage owner, Func<string?> bookId,
        Func<Task<IReadOnlyList<ReaderNoteBookmark>>> loadBookmarks,
        Func<ReaderNoteBookmark, Task> openBookmark,
        Func<FragmentComment, Task> openComment,
        Func<FragmentComment, string> location,
        Func<TextHighlight, Task>? openHighlight = null,
        Func<TextHighlight, string>? highlightLocation = null,
        Func<Task>? onAnnotationsChanged = null,
        Func<PdfPageDrawing, Task>? openDrawing = null,
        bool showDrawingsTab = false)
    {
        _database = database;
        _owner = owner;
        _bookId = bookId;
        _loadBookmarks = loadBookmarks;
        _openBookmark = openBookmark;
        _openComment = openComment;
        _location = location;
        _openHighlight = openHighlight;
        _highlightLocation = highlightLocation;
        _openDrawing = openDrawing;
        _onAnnotationsChanged = onAnnotationsChanged;
        IsVisible = false;

        _bookmarksTab = CreateTabButton("Marcadores", "Ver marcadores");
        _bookmarksTab.Clicked += async (_, _) => await ShowAsync(ReaderNotesTab.Bookmarks);
        _highlightsTab = CreateTabButton("Resaltados", "Ver textos resaltados");
        _highlightsTab.Clicked += async (_, _) => await ShowAsync(ReaderNotesTab.Highlights);
        _commentsTab = CreateTabButton("Comentarios", "Ver comentarios guardados");
        _commentsTab.Clicked += async (_, _) => await ShowAsync(ReaderNotesTab.Comments);
        _drawingsTab = CreateTabButton("Dibujos", "Ver páginas con dibujos");
        _drawingsTab.IsVisible = showDrawingsTab;
        _drawingsTab.Clicked += async (_, _) => await ShowAsync(ReaderNotesTab.Drawings);

        var close = new Button
        {
            ImageSource = "nebula_close.png",
            WidthRequest = 40,
            HeightRequest = 40,
            MinimumWidthRequest = 40,
            MinimumHeightRequest = 40,
            CornerRadius = 12,
            Padding = 8,
            BackgroundColor = Color.FromArgb("#211C35"),
            BorderColor = Color.FromArgb("#3A2F5E"),
            BorderWidth = 1
        };
        SemanticProperties.SetDescription(close, "Cerrar panel de anotaciones");
        ToolTipProperties.SetText(close, "Cerrar");
        close.Clicked += (_, _) => Hide();

        var tabs = new HorizontalStackLayout
        {
            Spacing = 6,
            VerticalOptions = LayoutOptions.Center,
            Children = { _bookmarksTab, _highlightsTab, _commentsTab, _drawingsTab }
        };
        var header = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 8,
            Padding = new Thickness(10, 8, 10, 6)
        };
        header.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = tabs }, 0, 0);
        header.Add(close, 1, 0);

        var root = new Grid
        {
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) }
        };
        root.Add(header, 0, 0);
        root.Add(new ScrollView { Content = _items }, 0, 1);

        Content = new Border
        {
            BackgroundColor = Color.FromArgb("#F2120F1F"),
            Stroke = Color.FromArgb("#3A2F5E"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
            Content = root
        };
    }

    private static Button CreateTabButton(string text, string description)
    {
        var btn = new Button
        {
            Text = text,
            FontSize = 12,
            Padding = new Thickness(11, 4),
            HeightRequest = 38,
            MinimumHeightRequest = 38,
            CornerRadius = 12,
            BackgroundColor = Color.FromArgb("#211C35"),
            BorderColor = Color.FromArgb("#3A2F5E"),
            BorderWidth = 1,
            TextColor = Colors.White
        };
        SemanticProperties.SetDescription(btn, description);
        return btn;
    }

    private static Button CreateCardAction(string text, string? icon = null, bool destructive = false)
    {
        var btn = new Button
        {
            Text = text,
            FontSize = 12,
            Padding = new Thickness(10, 4),
            HeightRequest = 36,
            MinimumHeightRequest = 36,
            CornerRadius = 10,
            BackgroundColor = Color.FromArgb(destructive ? "#3A1D2E" : "#282240"),
            BorderColor = Color.FromArgb(destructive ? "#7A3458" : "#3E3466"),
            BorderWidth = 1,
            TextColor = Colors.White
        };
        if (!string.IsNullOrEmpty(icon))
        {
            btn.ImageSource = icon;
            btn.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 5);
        }
        SemanticProperties.SetDescription(btn, text);
        return btn;
    }

    private static Border WrapCard(View content) => new()
    {
        BackgroundColor = Color.FromArgb("#1C1830"),
        Stroke = Color.FromArgb("#2F274D"),
        StrokeThickness = 1,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
        Padding = new Thickness(10, 8),
        Content = content
    };

    private void SyncTabVisuals()
    {
        static void StyleTab(Button tab, string name, bool active)
        {
            tab.BackgroundColor = Color.FromArgb(active ? "#7C3AED" : "#211C35");
            tab.BorderColor = Color.FromArgb(active ? "#C084FC" : "#3A2F5E");
            SemanticProperties.SetDescription(tab, active ? $"{name}, pestaña activa" : $"Ver {name.ToLowerInvariant()}");
        }
        StyleTab(_bookmarksTab, "Marcadores", _activeTab == ReaderNotesTab.Bookmarks);
        StyleTab(_highlightsTab, "Resaltados", _activeTab == ReaderNotesTab.Highlights);
        StyleTab(_commentsTab, "Comentarios", _activeTab == ReaderNotesTab.Comments);
        StyleTab(_drawingsTab, "Dibujos", _activeTab == ReaderNotesTab.Drawings);
    }

    public Task ShowAsync(bool comments) =>
        ShowAsync(comments ? ReaderNotesTab.Comments : ReaderNotesTab.Bookmarks);

    public async Task ShowAsync(ReaderNotesTab tab)
    {
        _activeTab = tab;
        SyncTabVisuals();
        IsVisible = true;
        _items.Children.Clear();
        var bookId = _bookId();
        if (bookId == null) return;

        if (_activeTab == ReaderNotesTab.Bookmarks)
        {
            var marks = await _loadBookmarks();
            foreach (var mark in marks)
            {
                var item = mark;
                var open = CreateCardAction(item.Label);
                open.HorizontalOptions = LayoutOptions.Fill;
                open.Clicked += async (_, _) => { Hide(); await _openBookmark(item); };
                _items.Children.Add(open);
            }
            if (marks.Count == 0) AddEmpty("No hay marcadores.");
            return;
        }

        if (_activeTab == ReaderNotesTab.Highlights)
        {
            var highlights = (await _database.GetTextHighlightsAsync(bookId))
                .OrderBy(hl => hl.Format == BookFormat.Epub ? hl.SpinePath : "")
                .ThenBy(hl => hl.PageNumber).ThenBy(hl => hl.TextOffset).ToArray();
            foreach (var hl in highlights)
            {
                var item = hl;
                var colorOption = HighlightColors.Get(item.ColorKey);
                var dot = new BoxView
                {
                    WidthRequest = 12,
                    HeightRequest = 12,
                    CornerRadius = 6,
                    VerticalOptions = LayoutOptions.Center,
                    Color = Color.FromArgb(colorOption.SwatchHex)
                };
                var locationText = _highlightLocation?.Invoke(item) ?? $"Página {item.PageNumber}";
                var location = new Label
                {
                    Text = $"{locationText} · {colorOption.Label}",
                    TextColor = Color.FromArgb("#D685FF"),
                    FontSize = 12,
                    VerticalTextAlignment = TextAlignment.Center
                };
                var header = new HorizontalStackLayout { Spacing = 6, Children = { dot, location } };
                var quote = new Label
                {
                    Text = $"«{item.Quote}»",
                    TextColor = Colors.White,
                    FontAttributes = FontAttributes.Bold,
                    MaxLines = 3
                };

                var swatches = new HorizontalStackLayout { Spacing = 6 };
                foreach (var option in HighlightColors.Palette)
                {
                    var opt = option;
                    var isCurrent = string.Equals(opt.Key, colorOption.Key, StringComparison.Ordinal);
                    var swatch = new Button
                    {
                        WidthRequest = 28,
                        HeightRequest = 28,
                        MinimumWidthRequest = 28,
                        MinimumHeightRequest = 28,
                        CornerRadius = 14,
                        Padding = 0,
                        BackgroundColor = Color.FromArgb(opt.SwatchHex),
                        BorderColor = isCurrent ? Colors.White : Color.FromArgb("#3A2F5E"),
                        BorderWidth = isCurrent ? 2.5 : 1
                    };
                    SemanticProperties.SetDescription(swatch, isCurrent
                        ? $"Color actual: {opt.Label}"
                        : $"Cambiar color a {opt.Label}");
                    ToolTipProperties.SetText(swatch, opt.Label);
                    swatch.Clicked += async (_, _) =>
                    {
                        item.ColorKey = opt.Key;
                        item.UpdatedAtUtc = DateTime.UtcNow;
                        await _database.SaveTextHighlightAsync(item);
                        if (_onAnnotationsChanged != null) await _onAnnotationsChanged();
                        await ShowAsync(ReaderNotesTab.Highlights);
                    };
                    swatches.Children.Add(swatch);
                }

                var open = CreateCardAction("Abrir");
                open.Clicked += async (_, _) =>
                {
                    Hide();
                    if (_openHighlight != null) await _openHighlight(item);
                };
                var delete = CreateCardAction("Eliminar", "nebula_trash.png", destructive: true);
                delete.Clicked += async (_, _) =>
                {
                    if (!await NebulaDialog.ShowConfirmAsync(_owner, "Eliminar resaltado", "¿Eliminar este resaltado?",
                        "Eliminar", "Cancelar", isDestructive: true, icon: "nebula_trash.png")) return;
                    await _database.DeleteTextHighlightAsync(bookId, item.Id);
                    if (_onAnnotationsChanged != null) await _onAnnotationsChanged();
                    await ShowAsync(ReaderNotesTab.Highlights);
                };
                var actions = new HorizontalStackLayout { Spacing = 6, Children = { open, delete } };
                _items.Children.Add(WrapCard(new VerticalStackLayout
                {
                    Spacing = 6,
                    Children = { header, quote, swatches, actions }
                }));
            }
            if (highlights.Length == 0) AddEmpty("No hay resaltados.");
            return;
        }

        if (_activeTab == ReaderNotesTab.Drawings)
        {
            var drawings = (await _database.GetPdfDrawingsAsync(bookId))
                .Where(d => d.StrokeCount > 0)
                .OrderBy(d => d.PageNumber).ToArray();
            foreach (var drawing in drawings)
            {
                var item = drawing;
                var location = new Label
                {
                    Text = $"Página {item.PageNumber}",
                    TextColor = Color.FromArgb("#D685FF"),
                    FontSize = 13,
                    FontAttributes = FontAttributes.Bold
                };
                var info = new Label
                {
                    Text = item.StrokeCount == 1 ? "1 trazo guardado" : $"{item.StrokeCount} trazos guardados",
                    TextColor = Color.FromArgb("#DDD6E9"),
                    FontSize = 12
                };
                var open = CreateCardAction("Abrir", "nebula_pencil.png");
                open.Clicked += async (_, _) =>
                {
                    Hide();
                    if (_openDrawing != null) await _openDrawing(item);
                };
                var delete = CreateCardAction("Eliminar", "nebula_trash.png", destructive: true);
                delete.Clicked += async (_, _) =>
                {
                    if (!await NebulaDialog.ShowConfirmAsync(_owner, "Eliminar dibujos",
                        $"¿Eliminar todos los trazos de la página {item.PageNumber}?",
                        "Eliminar", "Cancelar", isDestructive: true, icon: "nebula_trash.png")) return;
                    await _database.DeletePdfPageDrawingAsync(bookId, item.PageNumber);
                    if (_onAnnotationsChanged != null) await _onAnnotationsChanged();
                    await ShowAsync(ReaderNotesTab.Drawings);
                };
                var actions = new HorizontalStackLayout { Spacing = 6, Children = { open, delete } };
                _items.Children.Add(WrapCard(new VerticalStackLayout
                {
                    Spacing = 5,
                    Children = { location, info, actions }
                }));
            }
            if (drawings.Length == 0) AddEmpty("No hay dibujos guardados.");
            return;
        }

        var notes = (await _database.GetFragmentCommentsAsync(bookId))
            .OrderBy(note => note.Format == BookFormat.Epub ? note.SpinePath : "")
            .ThenBy(note => note.PageNumber).ThenBy(note => note.TextOffset).ToArray();
        foreach (var note in notes)
        {
            var item = note;
            var location = new Label { Text = _location(item), TextColor = Color.FromArgb("#D685FF"), FontSize = 12 };
            var quote = new Label { Text = $"«{item.Quote}»", TextColor = Color.FromArgb("#E9B5FF"),
                FontAttributes = FontAttributes.Bold, MaxLines = 3 };
            var comment = new Label { Text = item.Comment, TextColor = Color.FromArgb("#DDD6E9"), MaxLines = 4 };
            var open = CreateCardAction("Abrir");
            open.Clicked += async (_, _) => { Hide(); await _openComment(item); };
            var edit = CreateCardAction("Editar");
            edit.Clicked += async (_, _) =>
            {
                var updated = await NebulaDialog.ShowPromptAsync(_owner, "Editar comentario",
                    $"«{item.Quote[..Math.Min(120, item.Quote.Length)]}»",
                    "Guardar", "Cancelar", placeholder: "Escribe tu nota o comentario…",
                    maxLength: 4000, initialValue: item.Comment, multiline: true,
                    eyebrow: "COMENTARIO", icon: "nebula_comment.png",
                    validate: value => string.IsNullOrWhiteSpace(value)
                        ? "Escribe un comentario o usa Eliminar." : null);
                if (updated == null) return;
                item.Comment = updated.Trim();
                item.UpdatedAtUtc = DateTime.UtcNow;
                await _database.SaveFragmentCommentAsync(item);
                if (_onAnnotationsChanged != null) await _onAnnotationsChanged();
                await ShowAsync(ReaderNotesTab.Comments);
            };
            var delete = CreateCardAction("Eliminar", "nebula_trash.png", destructive: true);
            delete.Clicked += async (_, _) =>
            {
                if (!await NebulaDialog.ShowConfirmAsync(_owner, "Eliminar comentario", "¿Eliminar este comentario?",
                    "Eliminar", "Cancelar", isDestructive: true, icon: "nebula_trash.png")) return;
                await _database.DeleteFragmentCommentAsync(bookId, item.Id);
                if (_onAnnotationsChanged != null) await _onAnnotationsChanged();
                await ShowAsync(ReaderNotesTab.Comments);
            };
            var actions = new HorizontalStackLayout { Spacing = 6, Children = { open, edit, delete } };
            _items.Children.Add(WrapCard(new VerticalStackLayout
            {
                Spacing = 4,
                Children = { location, quote, comment, actions }
            }));
        }
        if (notes.Length == 0) AddEmpty("No hay comentarios.");
    }

    public void Hide() => IsVisible = false;

    private void AddEmpty(string message) => _items.Children.Add(new Label
    {
        Text = message,
        TextColor = Color.FromArgb("#C9BFE0"),
        Padding = new Thickness(12, 16),
        HorizontalTextAlignment = TextAlignment.Center
    });
}
