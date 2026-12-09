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
        PlaceholderColor = NebulaTheme.TextMuted,
        TextColor = Colors.White,
        CancelButtonColor = NebulaTheme.NeonPurpleBright,
        BackgroundColor = NebulaTheme.Surface2,
        HeightRequest = 42
    };
    private readonly Label _status = new()
    {
        Text = "Escribe un término para buscar.",
        TextColor = NebulaTheme.Gray200,
        FontSize = 12,
        Margin = new Thickness(4, 0)
    };
    private readonly Button _cancelButton;
    private readonly CollectionView _results;
    private readonly Grid _layout;
    private readonly Border _fullBorder;
    private readonly Border _compactBar;
    private readonly Button _compactCounterButton;
    private readonly Button _compactPrevButton;
    private readonly Button _compactNextButton;
    private CancellationTokenSource? _searchCancellation;
    private int _generation;
    private int _activeHitIndex = -1;
    private bool _isCompactBar;
    private string _lastCompletedTerm = string.Empty;

    public bool IsExpanded => IsVisible && !_isCompactBar;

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
                    BackgroundColor = NebulaTheme.Surface2,
                    Stroke = NebulaTheme.SubtleBorder,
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
            var index = _items.IndexOf(item);
            _results.SelectedItem = null;
            if (index >= 0)
            {
                _activeHitIndex = index;
                SetCompactMode(true);
            }
            else
            {
                Hide();
            }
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

        _fullBorder = new Border
        {
            BackgroundColor = NebulaTheme.PanelOverlay,
            Stroke = NebulaTheme.ControlBorder,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
            Content = _layout
        };

        // Minibarra flotante continua para recorrer resultados (< 3 / 14 >  ×) sin re-escanear el documento.
        _compactPrevButton = CreateIconButton("nebula_previous.png", "Resultado anterior", size: 44);
        _compactPrevButton.Clicked += async (_, _) => await StepResultAsync(-1);

        _compactCounterButton = new Button
        {
            Text = "0 / 0",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            TextColor = NebulaTheme.TextPrimary,
            BackgroundColor = NebulaTheme.Surface2,
            BorderColor = NebulaTheme.NeonBorder,
            BorderWidth = 1,
            CornerRadius = 12,
            Padding = new Thickness(12, 4),
            HeightRequest = 44,
            MinimumHeightRequest = 44,
            MinimumWidthRequest = 84
        };
        SemanticProperties.SetDescription(_compactCounterButton, "Abrir lista completa de resultados de búsqueda");
        ToolTipProperties.SetText(_compactCounterButton, "Ver todos los resultados");
        _compactCounterButton.Clicked += (_, _) => ExpandFromCompactBar();

        _compactNextButton = CreateIconButton("nebula_next.png", "Siguiente resultado", size: 44);
        _compactNextButton.Clicked += async (_, _) => await StepResultAsync(1);

        var compactClose = CreateIconButton("nebula_close.png", "Cerrar búsqueda", size: 44);
        compactClose.Clicked += (_, _) => Hide();

        var compactRow = new HorizontalStackLayout
        {
            Spacing = 6,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Children = { _compactPrevButton, _compactCounterButton, _compactNextButton, compactClose }
        };

        _compactBar = new Border
        {
            IsVisible = false,
            HorizontalOptions = LayoutOptions.Center,
            BackgroundColor = NebulaTheme.PanelOverlay,
            Stroke = NebulaTheme.NeonBorder,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
            Padding = new Thickness(8, 5),
            Content = compactRow
        };

        var root = new Grid();
        root.Add(_fullBorder);
        root.Add(_compactBar);
        Content = root;
    }

    private static Button CreateIconButton(string image, string description, double size = 40)
    {
        var btn = new Button
        {
            ImageSource = image,
            WidthRequest = size,
            HeightRequest = size,
            MinimumWidthRequest = size,
            MinimumHeightRequest = size,
            CornerRadius = 12,
            Padding = 8,
            BackgroundColor = NebulaTheme.ControlSurface,
            BorderColor = NebulaTheme.ControlBorder,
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
        SetCompactMode(false);
        _input.Focus();
        var currentTerm = _input.Text?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(currentTerm)
            && !string.Equals(currentTerm, _lastCompletedTerm, StringComparison.Ordinal))
        {
            StartSearch();
        }
    }

    public void Hide()
    {
        CancelSearch();
        _cancelButton.IsVisible = false;
        SetCompactMode(false);
        IsVisible = false;
        _input.Unfocus();
    }

    private void ExpandFromCompactBar()
    {
        SetCompactMode(false);
        if (_activeHitIndex >= 0 && _activeHitIndex < _items.Count)
        {
            _results.ScrollTo(_activeHitIndex, position: ScrollToPosition.Center, animate: false);
        }
    }

    private void SetCompactMode(bool compact)
    {
        _isCompactBar = compact && _items.Count > 0;
        _fullBorder.IsVisible = !_isCompactBar;
        _compactBar.IsVisible = _isCompactBar;
        if (_isCompactBar)
        {
            _input.Unfocus();
            UpdateCompactBarState();
        }
    }

    private void UpdateCompactBarState()
    {
        var count = _items.Count;
        if (count == 0)
        {
            _compactCounterButton.Text = "0 / 0";
            _compactPrevButton.IsEnabled = false;
            _compactNextButton.IsEnabled = false;
            return;
        }

        var safeIndex = Math.Clamp(_activeHitIndex, 0, count - 1);
        _activeHitIndex = safeIndex;
        _compactCounterButton.Text = $"{safeIndex + 1} / {count}";
        var hasMultiple = count > 1;
        _compactPrevButton.IsEnabled = hasMultiple;
        _compactNextButton.IsEnabled = hasMultiple;
        SemanticProperties.SetDescription(_compactCounterButton,
            $"Resultado {safeIndex + 1} de {count}. Pulsa para ver la lista completa");
    }

    private async Task StepResultAsync(int delta)
    {
        if (_items.Count == 0) return;
        _activeHitIndex = DocumentSearchNavigator.StepIndex(_activeHitIndex, delta, _items.Count);
        UpdateCompactBarState();
        await _navigate(_items[_activeHitIndex].Hit);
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
        var term = _input.Text?.Trim() ?? "";
        if (term.Length == 0)
        {
            _items.Clear();
            _activeHitIndex = -1;
            _lastCompletedTerm = string.Empty;
            _status.Text = "Escribe un término para buscar.";
            _cancelButton.IsVisible = false;
            _searchCancellation = null;
            cancellation.Dispose();
            return;
        }

        // Conservar resultados anteriores hasta que venza el debounce de 300 ms para evitar parpadeo al teclear.
        _status.Text = "Buscando…";
        _cancelButton.IsVisible = true;
        var completed = false;
        try
        {
            await Task.Delay(300, cancellation.Token);
            if (_generation != generation || cancellation.IsCancellationRequested) return;
            _items.Clear();
            _activeHitIndex = -1;
            _lastCompletedTerm = string.Empty;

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
                if (_isCompactBar) UpdateCompactBarState();
            });
            await _search(term, progress, cancellation.Token);
            completed = true;
            if (_generation == generation && !cancellation.IsCancellationRequested)
            {
                _lastCompletedTerm = term;
                _status.Text = FinalStatus();
                if (_isCompactBar) UpdateCompactBarState();
            }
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
