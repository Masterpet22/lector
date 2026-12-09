using System.Collections.ObjectModel;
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
    int TextOffset, double ScrollFraction, string? BookmarkId = null);

/// <summary>Shared virtualized navigation panel for page/chapter bookmarks, persistent highlights, comments, and PDF drawings.</summary>
internal sealed class ReaderNotesPanel : ContentView
{
    private readonly ILibraryDatabase _database;
    private readonly ContentPage _owner;
    private readonly Func<string?> _bookId;
    private readonly Func<Task<IReadOnlyList<ReaderNoteBookmark>>> _loadBookmarks;
    private readonly Func<ReaderNoteBookmark, Task> _openBookmark;
    private readonly Func<ReaderNoteBookmark, Task>? _deleteBookmark;
    private readonly Func<FragmentComment, Task> _openComment;
    private readonly Func<FragmentComment, string> _location;
    private readonly Func<TextHighlight, Task>? _openHighlight;
    private readonly Func<TextHighlight, string>? _highlightLocation;
    private readonly Func<PdfPageDrawing, Task>? _openDrawing;
    private readonly Func<Task>? _onAnnotationsChanged;
    private readonly ObservableCollection<object> _panelItems = new();
    private readonly CollectionView _itemsView;
    private readonly Label _emptyLabel;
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
        bool showDrawingsTab = false,
        Func<ReaderNoteBookmark, Task>? deleteBookmark = null)
    {
        _database = database;
        _owner = owner;
        _bookId = bookId;
        _loadBookmarks = loadBookmarks;
        _openBookmark = openBookmark;
        _deleteBookmark = deleteBookmark;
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

        var exportBtn = new Button
        {
            Text = ".md",
            ImageSource = "nebula_share.png",
            ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 4),
            HeightRequest = 40,
            MinimumWidthRequest = 56,
            MinimumHeightRequest = 40,
            CornerRadius = 12,
            Padding = new Thickness(8, 0),
            FontSize = 12,
            TextColor = NebulaTheme.TextPrimary,
            BackgroundColor = NebulaTheme.ControlSurface,
            BorderColor = NebulaTheme.ControlBorder,
            BorderWidth = 1
        };
        SemanticProperties.SetDescription(exportBtn, "Exportar notas, resaltados y marcadores a Markdown o texto plano");
        ToolTipProperties.SetText(exportBtn, "Exportar notas (.md / .txt)");
        exportBtn.Clicked += async (_, _) => await ExportNotesAsync();

        var close = new Button
        {
            ImageSource = "nebula_close.png",
            WidthRequest = 40,
            HeightRequest = 40,
            MinimumWidthRequest = 40,
            MinimumHeightRequest = 40,
            CornerRadius = 12,
            Padding = 8,
            BackgroundColor = NebulaTheme.ControlSurface,
            BorderColor = NebulaTheme.ControlBorder,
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
        var rightButtons = new HorizontalStackLayout
        {
            Spacing = 6,
            VerticalOptions = LayoutOptions.Center,
            Children = { exportBtn, close }
        };
        var header = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 8,
            Padding = new Thickness(10, 8, 10, 6)
        };
        header.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = tabs }, 0, 0);
        header.Add(rightButtons, 1, 0);

        _emptyLabel = new Label
        {
            Text = "No hay elementos.",
            TextColor = NebulaTheme.Gray200,
            Padding = new Thickness(12, 16),
            HorizontalTextAlignment = TextAlignment.Center
        };

        var templateSelector = new NotesTemplateSelector(
            CreateBookmarkTemplate(),
            CreateHighlightTemplate(),
            CreateDrawingTemplate(),
            CreateCommentTemplate());

        _itemsView = new CollectionView
        {
            ItemsSource = _panelItems,
            ItemTemplate = templateSelector,
            SelectionMode = SelectionMode.None,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical) { ItemSpacing = 8 },
            EmptyView = _emptyLabel,
            Margin = new Thickness(10, 4, 10, 10)
        };

        var root = new Grid
        {
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) }
        };
        root.Add(header, 0, 0);
        root.Add(_itemsView, 0, 1);

        Content = new Border
        {
            BackgroundColor = NebulaTheme.PanelOverlay,
            Stroke = NebulaTheme.ControlBorder,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
            Content = root
        };
    }

    private sealed class NotesTemplateSelector(
        DataTemplate bookmarkTemplate,
        DataTemplate highlightTemplate,
        DataTemplate drawingTemplate,
        DataTemplate commentTemplate) : DataTemplateSelector
    {
        protected override DataTemplate OnSelectTemplate(object item, BindableObject container) => item switch
        {
            ReaderNoteBookmark => bookmarkTemplate,
            TextHighlight => highlightTemplate,
            PdfPageDrawing => drawingTemplate,
            _ => commentTemplate
        };
    }

    private DataTemplate CreateBookmarkTemplate() => new(() =>
    {
        var label = new Label
        {
            TextColor = NebulaTheme.TextPrimary,
            FontAttributes = FontAttributes.Bold,
            FontSize = 13,
            MaxLines = 2,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        var open = CreateCardAction("Abrir");
        var delete = CreateCardAction("Eliminar", "nebula_trash.png", destructive: true);
        delete.IsVisible = _deleteBookmark != null;
        var actions = new HorizontalStackLayout { Spacing = 6, Children = { open, delete } };

        var card = WrapCard(new VerticalStackLayout
        {
            Spacing = 6,
            Children = { label, actions }
        });

        card.BindingContextChanged += (_, _) =>
        {
            if (card.BindingContext is ReaderNoteBookmark mark)
            {
                label.Text = mark.Label;
                SemanticProperties.SetDescription(open, $"Abrir marcador: {mark.Label}");
                SemanticProperties.SetDescription(delete, $"Eliminar marcador: {mark.Label}");
            }
        };
        open.Clicked += async (_, _) =>
        {
            if (card.BindingContext is not ReaderNoteBookmark mark) return;
            Hide();
            await _openBookmark(mark);
        };
        delete.Clicked += async (_, _) =>
        {
            if (card.BindingContext is not ReaderNoteBookmark mark || _deleteBookmark == null) return;
            if (!await NebulaDialog.ShowConfirmAsync(_owner, "Eliminar marcador", "¿Eliminar este marcador?",
                "Eliminar", "Cancelar", isDestructive: true, icon: "nebula_trash.png")) return;
            await _deleteBookmark(mark);
            await ShowAsync(ReaderNotesTab.Bookmarks);
        };
        return card;
    });

    private DataTemplate CreateHighlightTemplate() => new(() =>
    {
        var dot = new BoxView
        {
            WidthRequest = 12,
            HeightRequest = 12,
            CornerRadius = 6,
            VerticalOptions = LayoutOptions.Center
        };
        var location = new Label
        {
            TextColor = NebulaTheme.NeonPurpleBright,
            FontSize = 12,
            VerticalTextAlignment = TextAlignment.Center
        };
        var header = new HorizontalStackLayout { Spacing = 6, Children = { dot, location } };
        var quote = new Label
        {
            TextColor = Colors.White,
            FontAttributes = FontAttributes.Bold,
            MaxLines = 3
        };

        var swatches = new HorizontalStackLayout { Spacing = 2 };
        var swatchEntries = new List<(HighlightColorOption Option, Border Visual, Button Hit)>(HighlightColors.Palette.Count);

        var open = CreateCardAction("Abrir");
        var delete = CreateCardAction("Eliminar", "nebula_trash.png", destructive: true);
        var actions = new HorizontalStackLayout { Spacing = 6, Children = { open, delete } };

        var card = WrapCard(new VerticalStackLayout
        {
            Spacing = 6,
            Children = { header, quote, swatches, actions }
        });

        foreach (var option in HighlightColors.Palette)
        {
            var opt = option;
            var swatchVisual = new Border
            {
                WidthRequest = 26,
                HeightRequest = 26,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                BackgroundColor = Color.FromArgb(opt.SwatchHex),
                Stroke = NebulaTheme.ControlBorder,
                StrokeThickness = 1.5,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 13 },
                InputTransparent = true
            };
            var hitButton = new Button
            {
                WidthRequest = 44,
                HeightRequest = 44,
                MinimumWidthRequest = 44,
                MinimumHeightRequest = 44,
                Padding = 0,
                BackgroundColor = Colors.Transparent,
                BorderWidth = 0
            };
            ToolTipProperties.SetText(hitButton, opt.Label);
            SemanticProperties.SetDescription(hitButton, $"Cambiar color a {opt.Label}");
            hitButton.Clicked += async (_, _) =>
            {
                if (card.BindingContext is not TextHighlight item) return;
                item.ColorKey = opt.Key;
                item.UpdatedAtUtc = DateTime.UtcNow;
                await _database.SaveTextHighlightAsync(item);
                if (_onAnnotationsChanged != null) await _onAnnotationsChanged();
                await ShowAsync(ReaderNotesTab.Highlights);
            };
            var swatchHost = new Grid { WidthRequest = 44, HeightRequest = 44 };
            swatchHost.Add(swatchVisual);
            swatchHost.Add(hitButton);
            swatches.Children.Add(swatchHost);
            swatchEntries.Add((opt, swatchVisual, hitButton));
        }

        open.Clicked += async (_, _) =>
        {
            if (card.BindingContext is not TextHighlight item) return;
            Hide();
            if (_openHighlight != null) await _openHighlight(item);
        };
        delete.Clicked += async (_, _) =>
        {
            if (card.BindingContext is not TextHighlight item || _bookId() is not { } bookId) return;
            if (!await NebulaDialog.ShowConfirmAsync(_owner, "Eliminar resaltado", "¿Eliminar este resaltado?",
                "Eliminar", "Cancelar", isDestructive: true, icon: "nebula_trash.png")) return;
            await _database.DeleteTextHighlightAsync(bookId, item.Id);
            if (_onAnnotationsChanged != null) await _onAnnotationsChanged();
            await ShowAsync(ReaderNotesTab.Highlights);
        };

        card.BindingContextChanged += (_, _) =>
        {
            if (card.BindingContext is not TextHighlight item) return;
            var colorOption = HighlightColors.Get(item.ColorKey);
            dot.Color = Color.FromArgb(colorOption.SwatchHex);
            var locationText = _highlightLocation?.Invoke(item) ?? $"Página {item.PageNumber}";
            location.Text = $"{locationText} · {colorOption.Label}";
            quote.Text = $"«{item.Quote}»";
            foreach (var (opt, visual, hit) in swatchEntries)
            {
                var isCurrent = string.Equals(opt.Key, colorOption.Key, StringComparison.Ordinal);
                visual.Stroke = isCurrent ? Colors.White : NebulaTheme.ControlBorder;
                visual.StrokeThickness = isCurrent ? 2.5 : 1.5;
                SemanticProperties.SetDescription(hit, isCurrent
                    ? $"Color actual: {opt.Label}"
                    : $"Cambiar color a {opt.Label}");
            }
        };

        return card;
    });

    private DataTemplate CreateDrawingTemplate() => new(() =>
    {
        var location = new Label
        {
            TextColor = NebulaTheme.NeonPurpleBright,
            FontSize = 13,
            FontAttributes = FontAttributes.Bold
        };
        var info = new Label
        {
            TextColor = NebulaTheme.BodyMutedText,
            FontSize = 12
        };
        var open = CreateCardAction("Abrir", "nebula_pencil.png");
        var delete = CreateCardAction("Eliminar", "nebula_trash.png", destructive: true);
        var actions = new HorizontalStackLayout { Spacing = 6, Children = { open, delete } };

        var card = WrapCard(new VerticalStackLayout
        {
            Spacing = 5,
            Children = { location, info, actions }
        });

        open.Clicked += async (_, _) =>
        {
            if (card.BindingContext is not PdfPageDrawing item) return;
            Hide();
            if (_openDrawing != null) await _openDrawing(item);
        };
        delete.Clicked += async (_, _) =>
        {
            if (card.BindingContext is not PdfPageDrawing item || _bookId() is not { } bookId) return;
            if (!await NebulaDialog.ShowConfirmAsync(_owner, "Eliminar dibujos",
                $"¿Eliminar todos los trazos de la página {item.PageNumber}?",
                "Eliminar", "Cancelar", isDestructive: true, icon: "nebula_trash.png")) return;
            await _database.DeletePdfPageDrawingAsync(bookId, item.PageNumber);
            if (_onAnnotationsChanged != null) await _onAnnotationsChanged();
            await ShowAsync(ReaderNotesTab.Drawings);
        };

        card.BindingContextChanged += (_, _) =>
        {
            if (card.BindingContext is not PdfPageDrawing item) return;
            location.Text = $"Página {item.PageNumber}";
            info.Text = item.StrokeCount == 1 ? "1 trazo guardado" : $"{item.StrokeCount} trazos guardados";
        };

        return card;
    });

    private DataTemplate CreateCommentTemplate() => new(() =>
    {
        var location = new Label { TextColor = NebulaTheme.NeonPurpleBright, FontSize = 12 };
        var quote = new Label { TextColor = NebulaTheme.AccentQuoteText, FontAttributes = FontAttributes.Bold, MaxLines = 3 };
        var comment = new Label { TextColor = NebulaTheme.BodyMutedText, MaxLines = 4 };
        var open = CreateCardAction("Abrir");
        var edit = CreateCardAction("Editar");
        var delete = CreateCardAction("Eliminar", "nebula_trash.png", destructive: true);
        var actions = new HorizontalStackLayout { Spacing = 6, Children = { open, edit, delete } };

        var card = WrapCard(new VerticalStackLayout
        {
            Spacing = 4,
            Children = { location, quote, comment, actions }
        });

        open.Clicked += async (_, _) =>
        {
            if (card.BindingContext is not FragmentComment item) return;
            Hide();
            await _openComment(item);
        };
        edit.Clicked += async (_, _) =>
        {
            if (card.BindingContext is not FragmentComment item) return;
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
        delete.Clicked += async (_, _) =>
        {
            if (card.BindingContext is not FragmentComment item || _bookId() is not { } bookId) return;
            if (!await NebulaDialog.ShowConfirmAsync(_owner, "Eliminar comentario", "¿Eliminar este comentario?",
                "Eliminar", "Cancelar", isDestructive: true, icon: "nebula_trash.png")) return;
            await _database.DeleteFragmentCommentAsync(bookId, item.Id);
            if (_onAnnotationsChanged != null) await _onAnnotationsChanged();
            await ShowAsync(ReaderNotesTab.Comments);
        };

        card.BindingContextChanged += (_, _) =>
        {
            if (card.BindingContext is not FragmentComment item) return;
            location.Text = _location(item);
            quote.Text = $"«{item.Quote}»";
            comment.Text = item.Comment;
        };

        return card;
    });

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
            BackgroundColor = NebulaTheme.ControlSurface,
            BorderColor = NebulaTheme.ControlBorder,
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
            BackgroundColor = destructive ? NebulaTheme.DestructiveActionSurface : NebulaTheme.CardActionSurface,
            BorderColor = destructive ? NebulaTheme.DestructiveActionBorder : NebulaTheme.CardActionBorder,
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
        BackgroundColor = NebulaTheme.Surface2,
        Stroke = NebulaTheme.SubtleBorder,
        StrokeThickness = 1,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
        Padding = new Thickness(10, 8),
        Content = content
    };

    private void SyncTabVisuals()
    {
        static void StyleTab(Button tab, string name, bool active)
        {
            tab.BackgroundColor = active ? NebulaTheme.NeonPurpleDeep : NebulaTheme.ControlSurface;
            tab.BorderColor = active ? NebulaTheme.SelectedBorder : NebulaTheme.ControlBorder;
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
        _panelItems.Clear();
        var bookId = _bookId();
        if (bookId == null) return;

        if (_activeTab == ReaderNotesTab.Bookmarks)
        {
            _emptyLabel.Text = "No hay marcadores.";
            var marks = await _loadBookmarks();
            foreach (var mark in marks) _panelItems.Add(mark);
            return;
        }

        if (_activeTab == ReaderNotesTab.Highlights)
        {
            _emptyLabel.Text = "No hay resaltados.";
            var highlights = (await _database.GetTextHighlightsAsync(bookId))
                .OrderBy(hl => hl.Format == BookFormat.Epub ? hl.SpinePath : "")
                .ThenBy(hl => hl.PageNumber).ThenBy(hl => hl.TextOffset);
            foreach (var hl in highlights) _panelItems.Add(hl);
            return;
        }

        if (_activeTab == ReaderNotesTab.Drawings)
        {
            _emptyLabel.Text = "No hay dibujos guardados.";
            var drawings = (await _database.GetPdfDrawingsAsync(bookId))
                .Where(d => d.StrokeCount > 0)
                .OrderBy(d => d.PageNumber);
            foreach (var drawing in drawings) _panelItems.Add(drawing);
            return;
        }

        _emptyLabel.Text = "No hay comentarios.";
        var notes = (await _database.GetFragmentCommentsAsync(bookId))
            .OrderBy(note => note.Format == BookFormat.Epub ? note.SpinePath : "")
            .ThenBy(note => note.PageNumber).ThenBy(note => note.TextOffset);
        foreach (var note in notes) _panelItems.Add(note);
    }

    public void Hide() => IsVisible = false;

    private async Task ExportNotesAsync()
    {
        var bookId = _bookId();
        if (string.IsNullOrWhiteSpace(bookId)) return;

        var book = await _database.GetBookByIdAsync(bookId);
        if (book == null) return;

        var highlights = await _database.GetTextHighlightsAsync(bookId);
        var comments = await _database.GetFragmentCommentsAsync(bookId);
        var rawBookmarks = await _loadBookmarks();
        var bookmarks = rawBookmarks
            .Select(b => new ExportableBookmark(b.Label, b.PageNumber))
            .ToArray();

        if (highlights.Count == 0 && comments.Count == 0 && bookmarks.Length == 0)
        {
            await NebulaDialog.ShowAlertAsync(_owner, "Sin anotaciones para exportar",
                "Guarda al menos un resaltado, comentario o marcador antes de exportar.", "Cerrar");
            return;
        }

        var formatChoice = await NebulaDialog.ShowActionSheetAsync(
            _owner,
            "Exportar notas",
            "Cancelar",
            destruction: null,
            buttons: ["Markdown (.md)", "Texto plano (.txt)"]);
        if (string.IsNullOrWhiteSpace(formatChoice) || formatChoice == "Cancelar") return;

        var isPlainText = formatChoice.Contains(".txt", StringComparison.OrdinalIgnoreCase);
        var ext = isPlainText ? ".txt" : ".md";
        var content = isPlainText
            ? BookNotesExporter.BuildPlainText(book, highlights, comments, bookmarks, _highlightLocation, _location)
            : BookNotesExporter.BuildMarkdown(book, highlights, comments, bookmarks, _highlightLocation, _location);
        var suggestedName = BookNotesExporter.BuildSafeFileName(book.Title, ext);

        try
        {
            var picker = Handler?.MauiContext?.Services.GetService<IFilePickerService>() ?? new FilePickerService();
            var saved = await picker.SaveTextDocumentAsync(content, suggestedName, ext);
            if (saved && !OperatingSystem.IsAndroid())
            {
                await NebulaDialog.ShowAlertAsync(_owner, "Notas exportadas",
                    $"Se guardó el archivo {suggestedName}.", "Cerrar");
            }
        }
        catch (Exception ex)
        {
            await NebulaDialog.ShowAlertAsync(_owner, "No se pudieron exportar las notas", ex.Message, "Cerrar");
        }
    }
}
