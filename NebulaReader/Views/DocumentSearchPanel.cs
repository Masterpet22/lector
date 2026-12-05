using System.Collections.ObjectModel;
using NebulaReader.Services;

namespace NebulaReader.Views;

internal sealed class DocumentSearchPanel : ContentView
{
    private sealed record ResultItem(DocumentSearchHit Hit, string Display);

    private readonly Func<string, IProgress<DocumentSearchProgress>, CancellationToken, Task> _search;
    private readonly Func<DocumentSearchHit, Task> _navigate;
    private readonly Func<int, string> _unitLabel;
    private readonly ObservableCollection<ResultItem> _items = [];
    private readonly SearchBar _input = new()
    {
        Placeholder = "Buscar en el documento",
        PlaceholderColor = Color.FromArgb("#9C92B8"),
        TextColor = Colors.White,
        CancelButtonColor = Color.FromArgb("#D884FF"),
        BackgroundColor = Color.FromArgb("#1C1830"),
        HeightRequest = 42
    };
    private readonly Label _status = new()
    {
        Text = "Escribe un término para buscar.",
        TextColor = Color.FromArgb("#C9BFE0"),
        FontSize = 12,
        Margin = new Thickness(4, 0)
    };
    private readonly Button _cancelButton;
    private readonly CollectionView _results;
    private readonly Grid _layout;
    private CancellationTokenSource? _searchCancellation;
    private int _generation;

    public DocumentSearchPanel(Func<string, IProgress<DocumentSearchProgress>, CancellationToken, Task> search,
        Func<DocumentSearchHit, Task> navigate, Func<int, string> unitLabel)
    {
        _search = search;
        _navigate = navigate;
        _unitLabel = unitLabel;
        IsVisible = false;
        Padding = new Thickness(6, 2);

        SemanticProperties.SetDescription(_input, "Buscar texto en el documento");
        _input.TextChanged += (_, _) => StartSearch();

        _cancelButton = CreateIconButton("nebula_stop.png", "Cancelar búsqueda");
        _cancelButton.IsVisible = false;
        _cancelButton.Clicked += (_, _) =>
        {
            CancelSearch();
            _cancelButton.IsVisible = false;
            _status.Text = "Búsqueda cancelada.";
        };
        var close = CreateIconButton("nebula_close.png", "Cerrar búsqueda");
        close.Clicked += (_, _) => Hide();

        var controls = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 6
        };
        controls.Add(_input, 0, 0);
        controls.Add(_cancelButton, 1, 0);
        controls.Add(close, 2, 0);

        _results = new CollectionView
        {
            ItemsSource = _items,
            SelectionMode = SelectionMode.Single,
            ItemTemplate = new DataTemplate(() =>
            {
                var label = new Label
                {
                    TextColor = Colors.White,
                    FontSize = 13,
                    LineBreakMode = LineBreakMode.TailTruncation,
                    MaxLines = 2
                };
                label.SetBinding(Label.TextProperty, nameof(ResultItem.Display));
                return new Border
                {
                    BackgroundColor = Color.FromArgb("#1C1830"),
                    Stroke = Color.FromArgb("#2A2346"),
                    StrokeThickness = 1,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
                    Padding = new Thickness(10, 7),
                    Margin = new Thickness(0, 2),
                    Content = label
                };
            })
        };
        _results.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is not ResultItem item) return;
            _results.SelectedItem = null;
            Hide();
            await _navigate(item.Hit);
        };

        _layout = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
            RowSpacing = 4,
            Padding = new Thickness(10, 8),
            HeightRequest = 220
        };
        _layout.Add(controls, 0, 0);
        _layout.Add(_status, 0, 1);
        _layout.Add(_results, 0, 2);

        Content = new Border
        {
            BackgroundColor = Color.FromArgb("#F2120F1F"),
            Stroke = Color.FromArgb("#3A2F5E"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
            Content = _layout
        };
    }

    private static Button CreateIconButton(string image, string description)
    {
        var btn = new Button
        {
            ImageSource = image,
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
        SemanticProperties.SetDescription(btn, description);
        ToolTipProperties.SetText(btn, description);
        return btn;
    }

    public void SetAvailableHeight(double pageHeight)
    {
        if (pageHeight > 0) _layout.HeightRequest = Math.Clamp(pageHeight * .36, 110, 230);
    }

    public void Show()
    {
        IsVisible = true;
        _input.Focus();
        if (!string.IsNullOrWhiteSpace(_input.Text)) StartSearch();
    }

    public void Hide()
    {
        CancelSearch();
        _cancelButton.IsVisible = false;
        IsVisible = false;
        _input.Unfocus();
    }

    private void CancelSearch()
    {
        _generation++;
        var previous = _searchCancellation;
        _searchCancellation = null;
        try { previous?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async void StartSearch()
    {
        CancelSearch();
        var generation = _generation;
        var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        _items.Clear();
        var term = _input.Text?.Trim() ?? "";
        _status.Text = term.Length == 0 ? "Escribe un término para buscar." : "Buscando…";
        _cancelButton.IsVisible = term.Length > 0;
        if (term.Length == 0) { _searchCancellation = null; cancellation.Dispose(); return; }
        var completed = false;
        try
        {
            await Task.Delay(300, cancellation.Token);
            var progress = new Progress<DocumentSearchProgress>(update =>
            {
                if (_generation != generation || cancellation.IsCancellationRequested) return;
                foreach (var hit in update.Hits)
                    _items.Add(new ResultItem(hit, $"{_unitLabel(hit.UnitIndex)} · {hit.Context}"));
                _status.Text = completed
                    ? FinalStatus()
                    : update.LimitReached
                    ? $"Primeros {DocumentTextSearch.MaxResults} resultados."
                    : $"Buscando {update.UnitIndex + 1}/{update.UnitCount} · {_items.Count} resultados";
            });
            await _search(term, progress, cancellation.Token);
            completed = true;
            if (_generation == generation && !cancellation.IsCancellationRequested)
                _status.Text = FinalStatus();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_generation == generation)
                _status.Text = $"No se pudo buscar: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation))
            {
                _searchCancellation = null;
                _cancelButton.IsVisible = false;
            }
            cancellation.Dispose();
        }
    }

    private string FinalStatus() => _items.Count == 0 ? "Sin coincidencias." :
        _items.Count >= DocumentTextSearch.MaxResults
            ? $"Primeros {DocumentTextSearch.MaxResults} resultados."
            : $"{_items.Count} resultados.";
}
