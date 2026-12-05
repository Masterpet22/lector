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
    private readonly SearchBar _input = new() { Placeholder = "Buscar en el documento" };
    private readonly Label _status = new() { Text = "Escribe un término para buscar.", TextColor = Colors.White,
        FontSize = 12 };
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
        BackgroundColor = Color.FromArgb("#211E2A");
        _input.TextChanged += (_, _) => StartSearch();
        var cancel = new Button { Text = "Cancelar" };
        cancel.Clicked += (_, _) => { CancelSearch(); _status.Text = "Búsqueda cancelada."; };
        var close = new Button { Text = "Cerrar" };
        close.Clicked += (_, _) => Hide();
        var controls = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star),
            new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 4 };
        controls.Add(_input, 0, 0); controls.Add(cancel, 1, 0); controls.Add(close, 2, 0);
        _results = new CollectionView
        {
            ItemsSource = _items, SelectionMode = SelectionMode.Single,
            ItemTemplate = new DataTemplate(() =>
            {
                var label = new Label { TextColor = Colors.White, FontSize = 13,
                    Padding = new Thickness(10, 7), LineBreakMode = LineBreakMode.TailTruncation,
                    MaxLines = 2 };
                label.SetBinding(Label.TextProperty, nameof(ResultItem.Display));
                return label;
            })
        };
        _results.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is not ResultItem item) return;
            _results.SelectedItem = null;
            Hide();
            await _navigate(item.Hit);
        };
        _layout = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto),
            new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) },
            Padding = new Thickness(6, 3), HeightRequest = 240 };
        _layout.Add(controls, 0, 0); _layout.Add(_status, 0, 1); _layout.Add(_results, 0, 2);
        Content = _layout;
    }

    public void SetAvailableHeight(double pageHeight)
    {
        if (pageHeight > 0) _layout.HeightRequest = Math.Clamp(pageHeight * .38, 100, 240);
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
            if (ReferenceEquals(_searchCancellation, cancellation)) _searchCancellation = null;
            cancellation.Dispose();
        }
    }

    private string FinalStatus() => _items.Count == 0 ? "Sin coincidencias." :
        _items.Count >= DocumentTextSearch.MaxResults
            ? $"Primeros {DocumentTextSearch.MaxResults} resultados."
            : $"{_items.Count} resultados.";
}
