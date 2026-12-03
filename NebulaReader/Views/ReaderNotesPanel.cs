using NebulaReader.Models;
using NebulaReader.Services;

namespace NebulaReader.Views;

internal sealed record ReaderNoteBookmark(string Label, string? SpinePath, int PageNumber,
    int TextOffset, double ScrollFraction);

/// <summary>Shared navigation panel for page/chapter bookmarks and fragment comments.</summary>
internal sealed class ReaderNotesPanel : ContentView
{
    private readonly ILibraryDatabase _database;
    private readonly ContentPage _owner;
    private readonly Func<string?> _bookId;
    private readonly Func<Task<IReadOnlyList<ReaderNoteBookmark>>> _loadBookmarks;
    private readonly Func<ReaderNoteBookmark, Task> _openBookmark;
    private readonly Func<FragmentComment, Task> _openComment;
    private readonly Func<FragmentComment, string> _location;
    private readonly VerticalStackLayout _items = new() { Spacing = 8, Padding = 8 };
    private bool _comments;

    public ReaderNotesPanel(ILibraryDatabase database, ContentPage owner, Func<string?> bookId,
        Func<Task<IReadOnlyList<ReaderNoteBookmark>>> loadBookmarks,
        Func<ReaderNoteBookmark, Task> openBookmark,
        Func<FragmentComment, Task> openComment,
        Func<FragmentComment, string> location)
    {
        _database = database;
        _owner = owner;
        _bookId = bookId;
        _loadBookmarks = loadBookmarks;
        _openBookmark = openBookmark;
        _openComment = openComment;
        _location = location;
        IsVisible = false;
        BackgroundColor = Color.FromArgb("#12101B");
        var bookmarks = new Button { Text = "Marcadores" };
        bookmarks.Clicked += async (_, _) => await ShowAsync(false);
        var comments = new Button { Text = "Comentarios" };
        comments.Clicked += async (_, _) => await ShowAsync(true);
        var close = new Button { Text = "Cerrar" };
        close.Clicked += (_, _) => Hide();
        var tabs = new HorizontalStackLayout { Spacing = 4, Padding = 6,
            Children = { bookmarks, comments, close } };
        var root = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto),
            new RowDefinition(GridLength.Star) } };
        root.Add(tabs, 0, 0);
        root.Add(new ScrollView { Content = _items }, 0, 1);
        Content = root;
    }

    public async Task ShowAsync(bool comments)
    {
        _comments = comments;
        IsVisible = true;
        _items.Children.Clear();
        var bookId = _bookId();
        if (bookId == null) return;
        if (!_comments)
        {
            var marks = await _loadBookmarks();
            foreach (var mark in marks)
            {
                var item = mark;
                var open = new Button { Text = item.Label };
                open.Clicked += async (_, _) => { Hide(); await _openBookmark(item); };
                _items.Children.Add(open);
            }
            if (marks.Count == 0) AddEmpty("No hay marcadores.");
            return;
        }

        var notes = (await _database.GetFragmentCommentsAsync(bookId))
            .OrderBy(note => note.Format == BookFormat.Epub ? note.SpinePath : "")
            .ThenBy(note => note.PageNumber).ThenBy(note => note.TextOffset).ToArray();
        foreach (var note in notes)
        {
            var item = note;
            var location = new Label { Text = _location(item), TextColor = Color.FromArgb("#D685FF"),
                FontSize = 12 };
            var quote = new Label { Text = $"«{item.Quote}»", TextColor = Color.FromArgb("#E9B5FF"),
                FontAttributes = FontAttributes.Bold, MaxLines = 3 };
            var comment = new Label { Text = item.Comment, TextColor = Color.FromArgb("#DDD6E9"), MaxLines = 4 };
            var open = new Button { Text = "Abrir" };
            open.Clicked += async (_, _) => { Hide(); await _openComment(item); };
            var edit = new Button { Text = "Editar" };
            edit.Clicked += async (_, _) =>
            {
                var updated = await _owner.DisplayPromptAsync("Editar comentario", "Comentario:",
                    "Guardar", "Cancelar", initialValue: item.Comment, maxLength: 4000);
                if (updated == null) return;
                if (string.IsNullOrWhiteSpace(updated))
                {
                    await _owner.DisplayAlertAsync("Comentario vacío", "Escribe un comentario o usa Eliminar.", "Cerrar");
                    return;
                }
                item.Comment = updated.Trim();
                item.UpdatedAtUtc = DateTime.UtcNow;
                await _database.SaveFragmentCommentAsync(item);
                await ShowAsync(true);
            };
            var delete = new Button { Text = "Eliminar" };
            delete.Clicked += async (_, _) =>
            {
                if (!await _owner.DisplayAlertAsync("Eliminar comentario", "¿Eliminar este comentario?",
                    "Eliminar", "Cancelar")) return;
                await _database.DeleteFragmentCommentAsync(bookId, item.Id);
                await ShowAsync(true);
            };
            var actions = new HorizontalStackLayout { Spacing = 4, Children = { open, edit, delete } };
            var card = new VerticalStackLayout { Spacing = 3, Padding = 8,
                BackgroundColor = Color.FromArgb("#211C31"),
                Children = { location, quote, comment, actions } };
            _items.Children.Add(card);
        }
        if (notes.Length == 0) AddEmpty("No hay comentarios.");
    }

    public void Hide() => IsVisible = false;

    private void AddEmpty(string message) => _items.Children.Add(new Label
    {
        Text = message, TextColor = Colors.White, Padding = 12
    });
}
