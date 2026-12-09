using NebulaReader.Services;
using NebulaReader.ViewModels;

namespace NebulaReader.Views;

/// <summary>
/// Diseño adaptable, métricas de cuadrícula y modos de vista de la biblioteca.
/// </summary>
public partial class LibraryPage
{
    private const double SidebarSpacing = 16;

    private void OnMainContentSizeChanged(object? sender, EventArgs e)
    {
        if (MainContentGrid.Width <= 0) return;
        var contentWidth = GetVisibleContentWidth(Width);
        UpdateHeaderLayout(contentWidth, Width >= 1000, Width < 760);
        UpdateContentLayout(contentWidth);
    }

    private void OnLibraryCollectionSizeChanged(object? sender, EventArgs e)
    {
        if (LibraryCollection.Width > 0)
            UpdateContentLayout(Math.Min(GetVisibleContentWidth(Width), LibraryCollection.Width));
    }

    private void OnHomeScrollSizeChanged(object? sender, EventArgs e)
    {
        if (HomeScroll.Width > 0) UpdateRecentCardWidth(HomeScroll.Width);
    }

    private void UpdateAdaptiveLayout(double width, double height)
    {
        if (width <= 0 || height <= 0 || LibraryCollection == null)
        {
            return;
        }

        var isCompactHeight = height < 520;
        var isWide = width >= 1000;
        var isCompact = width < 760;
        CompactFilterPanel.MaximumHeightRequest = Math.Clamp(height * 0.35, 100, 300);

        // Espaciado adaptable para evitar recortes en móviles horizontales de altura reducida
        LibraryRootGrid.Padding = isCompactHeight ? new Thickness(10, 6) : new Thickness(18, 16);
        LibraryRootGrid.RowSpacing = isCompactHeight ? 8 : 16;
        LibraryToolbarBorder.Padding = isCompactHeight ? new Thickness(12, 9) : new Thickness(18, 16);
        LibraryBreadcrumbBorder.Padding = isCompactHeight ? new Thickness(10, 6) : new Thickness(12, 9);
        LibraryFooterBorder.Padding = isCompactHeight ? new Thickness(10, 5) : new Thickness(14, 9);

        PrimarySidebar.IsVisible = isWide;
        PrimarySidebar.WidthRequest = Math.Clamp(width * 0.2, 200, 246);
        BottomNavigation.IsVisible = !isWide;
        ApplyRootGridMetrics(isWide);
        ManagementHeaderButton.IsVisible = !isWide;
        CompactFilterToggle.IsVisible = isCompact;
        InlineFilters.IsVisible = !isCompact && !isWide;
        ViewModel.UseCompactFilters = isCompact;

        var contentWidth = GetVisibleContentWidth(width);
        UpdateHeaderLayout(contentWidth, isWide, isCompact);
        UpdateContentLayout(contentWidth);
    }

    /// <summary>
    /// Fija el ancho de la columna del panel lateral y la fila de navegación inferior. Con columnas Auto,
    /// cambiar IsVisible durante OnSizeAllocated no remedía el Grid y la columna central conservaba el ancho
    /// de pantalla completo, de modo que el contenido se salía por la derecha.
    /// </summary>
    private void ApplyRootGridMetrics(bool isWide)
    {
        var sidebarColumn = isWide ? PrimarySidebar.WidthRequest : 0;
        var changed = false;

        if (LibraryRootGrid.ColumnDefinitions[0].Width.Value != sidebarColumn ||
            !LibraryRootGrid.ColumnDefinitions[0].Width.IsAbsolute)
        {
            LibraryRootGrid.ColumnDefinitions[0].Width = new GridLength(sidebarColumn);
            changed = true;
        }

        var spacing = isWide ? SidebarSpacing : 0;
        if (LibraryRootGrid.ColumnSpacing != spacing)
        {
            LibraryRootGrid.ColumnSpacing = spacing;
            changed = true;
        }

        var bottomRow = isWide ? new GridLength(0) : GridLength.Auto;
        if (LibraryRootGrid.RowDefinitions[1].Height != bottomRow)
        {
            LibraryRootGrid.RowDefinitions[1].Height = bottomRow;
            changed = true;
        }

        if (changed)
            Dispatcher.Dispatch(() =>
            {
                if (!AppLifetime.IsShuttingDown) LibraryRootGrid.InvalidateMeasure();
            });
    }

    private double GetVisibleContentWidth(double pageWidth)
    {
        var expectedWidth = pageWidth - LibraryRootGrid.Padding.HorizontalThickness -
            (PrimarySidebar.IsVisible ? PrimarySidebar.WidthRequest + SidebarSpacing : 0);

        return ResponsiveLayout.GetVisibleWidth(expectedWidth, MainContentGrid.Width,
            LibraryCollection.IsVisible ? LibraryCollection.Width : 0);
    }

    private void UpdateHeaderLayout(double contentWidth, bool isWide, bool isCompact)
    {
        var stackedToolbar = contentWidth < 560;
        LibraryToolbarGrid.ColumnDefinitions = stackedToolbar
            ? new ColumnDefinitionCollection
            {
                new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)
            }
            : new ColumnDefinitionCollection
            {
                new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)
            };
        LibraryToolbarGrid.RowSpacing = stackedToolbar ? 8 : 0;
        Grid.SetColumnSpan(LibraryToolbarTitle, stackedToolbar ? 4 : 1);
        Grid.SetRow(AddHeaderButton, stackedToolbar ? 1 : 0);
        Grid.SetColumn(AddHeaderButton, stackedToolbar ? 0 : 1);
        Grid.SetColumnSpan(AddHeaderButton, 1);
        Grid.SetRow(RefreshLibraryButton, stackedToolbar ? 1 : 0);
        Grid.SetColumn(RefreshLibraryButton, stackedToolbar ? 1 : 2);
        Grid.SetColumnSpan(RefreshLibraryButton, 1);
        Grid.SetRow(ManagementHeaderButton, stackedToolbar ? 1 : 0);
        Grid.SetColumn(ManagementHeaderButton, stackedToolbar ? 2 : 3);
        Grid.SetColumnSpan(ManagementHeaderButton, 1);

        Grid.SetColumnSpan(LibrarySearchBar, 1);
        Grid.SetRow(CompactFilterToggle, 0);
        Grid.SetColumn(CompactFilterToggle, 1);
        Grid.SetColumnSpan(CompactFilterToggle, 1);
        if (!isWide && !isCompact)
        {
            Grid.SetRow(InlineFilters, 0);
            Grid.SetColumn(InlineFilters, 1);
            Grid.SetColumnSpan(InlineFilters, 1);
            InlineFilters.WidthRequest = Math.Min(360, Math.Max(0, contentWidth * 0.43));
        }
        else
        {
            Grid.SetRow(InlineFilters, 1);
            Grid.SetColumn(InlineFilters, 0);
            Grid.SetColumnSpan(InlineFilters, 2);
            InlineFilters.WidthRequest = -1;
        }
    }

    private void UpdateContentLayout(double contentWidth)
    {
        if (contentWidth <= 0 || LibraryCollection == null) return;

        var mode = LibraryViewModeCatalog.Clamp(_libraryViewMode);
        var isCard = mode == LibraryViewModeCatalog.Grid;
        var isCompactIcon = mode == LibraryViewModeCatalog.CompactGrid;
        var templateKey = mode switch
        {
            LibraryViewModeCatalog.Grid => "CardRowTemplate",
            LibraryViewModeCatalog.CompactGrid => "CompactRowTemplate",
            LibraryViewModeCatalog.List => "ContentItemTemplate",
            _ => "CardRowTemplate"
        };
        var template = LibraryCollection.Resources[templateKey] as DataTemplate;
        if (template != null && !ReferenceEquals(LibraryCollection.ItemTemplate, template))
            LibraryCollection.ItemTemplate = template;

        // CompactGrid y List tienen filas de altura uniforme -> MeasureFirstItem acelera el reciclado.
        var desiredSizing = mode is LibraryViewModeCatalog.CompactGrid or LibraryViewModeCatalog.List
            ? ItemSizingStrategy.MeasureFirstItem
            : ItemSizingStrategy.MeasureAllItems;
        if (LibraryCollection.ItemSizingStrategy != desiredSizing)
            LibraryCollection.ItemSizingStrategy = desiredSizing;

        var showRows = isCard || isCompactIcon;
        if (_showingCardRows != showRows)
        {
            _showingCardRows = showRows;
            LibraryCollection.SetBinding(ItemsView.ItemsSourceProperty,
                new Binding(showRows ? nameof(LibraryViewModel.DisplayRows) : nameof(LibraryViewModel.DisplayItems)));
        }

        // Las filas son virtualizadas; cada tarjeta tiene un ancho acotado y queda alineada a la izquierda.
        // Se reservan 18 DIP a la derecha para que la barra de desplazamiento vertical no pise las tarjetas.
        const double hSpacing = 10;
        const double scrollbarReserve = 18;
        var gridWidth = Math.Max(0, Math.Min(contentWidth, LibraryCollection.Width > 0
            ? LibraryCollection.Width : contentWidth) - scrollbarReserve);
        var (minimumItemWidth, maximumItemWidth) = mode switch
        {
            LibraryViewModeCatalog.Grid => (190.0, 225.0),
            LibraryViewModeCatalog.CompactGrid => (115.0, 155.0),
            _ => (gridWidth, gridWidth)
        };
        var metrics = ResponsiveLayout.GetCardGridMetrics(gridWidth, minimumItemWidth,
            maximumItemWidth, hSpacing);
#if DEBUG
        System.Diagnostics.Debug.WriteLine($"Biblioteca: vista={mode}, ancho={gridWidth:F0} DIP, " +
            $"columnas={metrics.Columns}, tarjeta={metrics.CardWidth:F0} DIP");
#endif
        ViewModel.CardWidth = Math.Floor(metrics.CardWidth);
        var columnsChanged = showRows && _cardColumns != metrics.Columns;
        if (columnsChanged)
        {
            _firstVisibleLibraryItem = _firstVisibleLibraryItem * _cardColumns / metrics.Columns;
            _cardColumns = metrics.Columns;
            _restoringLibraryPosition = true;
        }
        ViewModel.UpdateCardColumns(showRows ? metrics.Columns : 1);
        if (columnsChanged && ViewModel.IsLibrarySelected)
            RestoreLibraryPosition();

        if (LibraryCollection.ItemsLayout is LinearItemsLayout linearLayout)
            linearLayout.ItemSpacing = hSpacing;

        // Las tarjetas mantienen sus acciones; las vistas compactas abren al tocar el elemento.
        var approxColWidth = metrics.CardWidth;
        ViewModel.UseStackedBookActions = approxColWidth < 190;
        var desiredCoverHeight = Math.Clamp(approxColWidth * 0.85, 130.0, 200.0);

        if (Height < 520)
        {
            desiredCoverHeight = Math.Min(desiredCoverHeight, Math.Clamp(Height * 0.32, 100.0, 140.0));
        }

        UpdateRecentCardWidth(contentWidth);
        ViewModel.UpdateCardCoverHeight(Math.Round(desiredCoverHeight));
    }

    private void ApplyLibraryViewMode(int mode)
    {
        if (LibraryCollection == null) return;
        _libraryViewMode = LibraryViewModeCatalog.Clamp(mode);
        LibraryViewLabel.Text = LibraryViewModeCatalog.Options[_libraryViewMode];
        AppPreferences.Set(LibraryViewModeCatalog.PreferenceKey, _libraryViewMode);
        _firstVisibleLibraryItem = 0;
        UpdateContentLayout(GetVisibleContentWidth(Width));
        ScrollLibraryToTop();
    }

    private void ScrollLibraryToTop()
    {
        if (!ViewModel.IsLibrarySelected || LibraryCollection == null) return;
#if ANDROID
        // En Android, CollectionView.ScrollTo(0) desplaza el Header ~ItemSpacing hacia arriba
        // recortando el borde redondeado superior de «Tu biblioteca»; posicionar a (0, 0) lo muestra intacto.
        if (LibraryCollection.Handler?.PlatformView is AndroidX.RecyclerView.Widget.RecyclerView recyclerView &&
            recyclerView.GetLayoutManager() is AndroidX.RecyclerView.Widget.LinearLayoutManager layoutManager)
        {
            layoutManager.ScrollToPositionWithOffset(0, 0);
            return;
        }
#endif
        LibraryCollection.ScrollTo(0, position: ScrollToPosition.Start, animate: false);
    }

    private void UpdateRecentCardWidth(double contentWidth)
    {
        // ScrollView puede reservar una barra vertical dentro de su Width. Dejar aire
        // adicional evita que el borde derecho de la última tarjeta quede recortado.
        var viewportWidth = HomeScroll.Width > 0 ? Math.Min(contentWidth, HomeScroll.Width) : contentWidth;
        ViewModel.UpdateRecentCardLayout(ResponsiveLayout.GetRecentCardGridMetrics(viewportWidth));
    }
}
