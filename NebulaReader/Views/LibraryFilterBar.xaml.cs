namespace NebulaReader.Views;

/// <summary>
/// Barra unificada de filtros y ordenación de biblioteca (Formato, Estado, Etiqueta, Estantería,
/// Organizar por, Ordenar por y Favoritos), reutilizable en disposición vertical o cuadrícula 2 columnas.
/// </summary>
public partial class LibraryFilterBar : ContentView
{
    public static readonly BindableProperty UseTwoColumnsProperty = BindableProperty.Create(
        nameof(UseTwoColumns),
        typeof(bool),
        typeof(LibraryFilterBar),
        false,
        propertyChanged: (bindable, _, _) => ((LibraryFilterBar)bindable).ApplyLayout());

    public static readonly BindableProperty ItemMinHeightProperty = BindableProperty.Create(
        nameof(ItemMinHeight),
        typeof(double),
        typeof(LibraryFilterBar),
        44.0,
        propertyChanged: (bindable, _, _) => ((LibraryFilterBar)bindable).ApplyMetrics());

    public static readonly BindableProperty ChevronSizeProperty = BindableProperty.Create(
        nameof(ChevronSize),
        typeof(double),
        typeof(LibraryFilterBar),
        16.0,
        propertyChanged: (bindable, _, _) => ((LibraryFilterBar)bindable).ApplyMetrics());

    public bool UseTwoColumns
    {
        get => (bool)GetValue(UseTwoColumnsProperty);
        set => SetValue(UseTwoColumnsProperty, value);
    }

    public double ItemMinHeight
    {
        get => (double)GetValue(ItemMinHeightProperty);
        set => SetValue(ItemMinHeightProperty, value);
    }

    public double ChevronSize
    {
        get => (double)GetValue(ChevronSizeProperty);
        set => SetValue(ChevronSizeProperty, value);
    }

    public event EventHandler? FormatClicked;
    public event EventHandler? StatusClicked;
    public event EventHandler? TagClicked;
    public event EventHandler? ShelfClicked;
    public event EventHandler? GroupingClicked;
    public event EventHandler? SortClicked;

    public LibraryFilterBar()
    {
        InitializeComponent();
        ApplyLayout();
        ApplyMetrics();
    }

    private void ApplyLayout()
    {
        if (UseTwoColumns)
        {
            FilterGrid.ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Star),
                new(GridLength.Star)
            };
            FilterGrid.RowDefinitions = new RowDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Auto),
                new(GridLength.Auto),
                new(GridLength.Auto)
            };
            Grid.SetRow(FormatGroup, 0); Grid.SetColumn(FormatGroup, 0);
            Grid.SetRow(StatusGroup, 0); Grid.SetColumn(StatusGroup, 1);
            Grid.SetRow(TagGroup, 1); Grid.SetColumn(TagGroup, 0);
            Grid.SetRow(ShelfGroup, 1); Grid.SetColumn(ShelfGroup, 1);
            Grid.SetRow(GroupingGroup, 2); Grid.SetColumn(GroupingGroup, 0);
            Grid.SetRow(SortGroup, 2); Grid.SetColumn(SortGroup, 1);
            Grid.SetRow(FavoritesToggleButton, 3); Grid.SetColumn(FavoritesToggleButton, 0);
            Grid.SetColumnSpan(FavoritesToggleButton, 2);
        }
        else
        {
            FilterGrid.ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Star)
            };
            FilterGrid.RowDefinitions = new RowDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Auto),
                new(GridLength.Auto),
                new(GridLength.Auto),
                new(GridLength.Auto),
                new(GridLength.Auto),
                new(GridLength.Auto)
            };
            Grid.SetRow(FormatGroup, 0); Grid.SetColumn(FormatGroup, 0);
            Grid.SetRow(StatusGroup, 1); Grid.SetColumn(StatusGroup, 0);
            Grid.SetRow(TagGroup, 2); Grid.SetColumn(TagGroup, 0);
            Grid.SetRow(ShelfGroup, 3); Grid.SetColumn(ShelfGroup, 0);
            Grid.SetRow(GroupingGroup, 4); Grid.SetColumn(GroupingGroup, 0);
            Grid.SetRow(SortGroup, 5); Grid.SetColumn(SortGroup, 0);
            Grid.SetRow(FavoritesToggleButton, 6); Grid.SetColumn(FavoritesToggleButton, 0);
            Grid.SetColumnSpan(FavoritesToggleButton, 1);
        }
    }

    private void ApplyMetrics()
    {
        var minHeight = Math.Max(36, ItemMinHeight);
        foreach (var border in new[] { FormatBorder, StatusBorder, TagBorder, ShelfBorder, GroupingBorder, SortBorder })
            border.MinimumHeightRequest = minHeight;
        foreach (var button in new[] { FormatButton, StatusButton, TagButton, ShelfButton, GroupingButton, SortButton, SortDirectionButton, FavoritesToggleButton })
            button.MinimumHeightRequest = minHeight;

        var chevron = Math.Max(12, ChevronSize);
        foreach (var image in new[] { FormatChevron, StatusChevron, TagChevron, ShelfChevron, GroupingChevron, SortChevron })
        {
            image.WidthRequest = chevron;
            image.HeightRequest = chevron;
        }
    }

    private void OnFormatClicked(object? sender, EventArgs e) => FormatClicked?.Invoke(sender ?? this, e);
    private void OnStatusClicked(object? sender, EventArgs e) => StatusClicked?.Invoke(sender ?? this, e);
    private void OnTagClicked(object? sender, EventArgs e) => TagClicked?.Invoke(sender ?? this, e);
    private void OnShelfClicked(object? sender, EventArgs e) => ShelfClicked?.Invoke(sender ?? this, e);
    private void OnGroupingClicked(object? sender, EventArgs e) => GroupingClicked?.Invoke(sender ?? this, e);
    private void OnSortClicked(object? sender, EventArgs e) => SortClicked?.Invoke(sender ?? this, e);
}
