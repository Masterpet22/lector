using NebulaReader.Models;
using NebulaReader.Services;
using NebulaReader.ViewModels;
using SkiaSharp;
using SkiaSharp.Views.Maui.Controls;

namespace NebulaReader.Views;

/// <summary>
/// Visor de lectura: ciclo de vida, coordinación del HUD, barra deslizante, overlays y navegación.
/// El renderizado Skia reside en ReaderPage.Rendering.cs y los gestos/zoom/inercia en ReaderPage.Gestures.cs.
/// </summary>
public partial class ReaderPage : ContentPage
{
#if ANDROID
    private readonly SKGLView _readerSurfaceView = new();
#else
    private readonly SKCanvasView _readerSurfaceView = new();
#endif

    private bool _sliderDragActive;
    private bool _isUpdatingSliderFromCode;
    private int _pendingSliderPage = 1;
    private CancellationTokenSource? _sliderTrackClickCts;
    private bool _platformInputAttached;
    private CancellationTokenSource? _hudHideCts;
    private CancellationTokenSource? _unlockButtonHideCts;
#if ANDROID
    private AndroidSafeInsets _safeInsets;
#endif

    private float CanvasPixelWidth => _readerSurfaceView.CanvasSize.Width;
    private float CanvasPixelHeight => _readerSurfaceView.CanvasSize.Height;

    private void InvalidateCanvasSurface()
    {
        _readerSurfaceView.InvalidateSurface();
#if WINDOWS
        ScheduleWindowsPdfOverlaySync();
        ScheduleWindowsPdfDrawingSync();
#endif
    }

    private ReaderViewModel? ViewModel => BindingContext as ReaderViewModel;

    public static ReaderPage? ActiveInstance { get; private set; }

    public bool CanHandleVolumePageNavigation =>
        ViewModel is { IsVolumeButtonNavigationEnabled: true, TotalPages: > 0, IsReadingOptionsVisible: false, IsNavigationOverlayVisible: false };

    public bool TryHandleVolumePageNavigation(bool isVolumeUp)
    {
        if (ViewModel is not { IsVolumeButtonNavigationEnabled: true, TotalPages: > 0 } vm)
        {
            return false;
        }

        if (vm.IsReadingOptionsVisible || vm.IsNavigationOverlayVisible)
        {
            return false;
        }

        // Subir volumen -> Siguiente página; Bajar volumen -> Página anterior.
        // Sigue funcionando incluso cuando el modo lectura está bloqueado (IsReadingLocked).
        ResetZoomAndVerticalPosition();
        _activeContentBounds = SKRect.Empty;
        var command = isVolumeUp ? vm.NextPageCommand : vm.PreviousPageCommand;
        _ = command.ExecuteAsync(null);
        InvalidateCanvasSurface();
        return true;
    }

    public ReaderPage(ReaderViewModel viewModel, ILibraryDatabase database, PdfOcrService ocr)
    {
        InitializeComponent();
#if ANDROID
        SafeAreaEdges = Microsoft.Maui.SafeAreaEdges.None;
        ((Grid)Content).SafeAreaEdges = Microsoft.Maui.SafeAreaEdges.None;
        BookmarksPanel.SafeAreaEdges = Microsoft.Maui.SafeAreaEdges.None;
#endif
        ConfigureSurfaceView();
        InitializePdfText(database, ocr);
        InitializePdfDrawing();
        BindingContext = viewModel;
        viewModel.PageContentReady += OnPageContentReady;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private async void OnAdaptivePdfClicked(object? sender, EventArgs e)
    {
        if (ViewModel?.CurrentBook is not { Format: BookFormat.Pdf } book) return;
        ViewModel.IsReadingOptionsVisible = false;
        await Shell.Current.GoToAsync(nameof(PdfAdaptiveReaderPage), new Dictionary<string, object>
        {
            ["Book"] = book,
            ["Page"] = ViewModel.CurrentPageIndex + 1,
            ["OriginalReader"] = this
        });
    }

    public async Task GoToPdfPageAsync(int pageNumber, int textOffset, double scrollFraction)
    {
        if (ViewModel?.CurrentBook?.Format == BookFormat.Pdf)
        {
            await ViewModel.GoToPageAsync(pageNumber - 1);
            ViewModel.CurrentBook.PdfTextOffset = Math.Max(0, textOffset);
            ViewModel.CurrentBook.PdfScrollFraction = Math.Clamp(scrollFraction, 0, 1);
        }
    }

    public void ShowOcrHighlight(PdfOcrResult result, int offset, int length,
        double pageWidth, double pageHeight)
    {
        _ocrHighlight = result;
        _ocrHighlightOffset = offset;
        _ocrHighlightLength = length;
        _ocrHighlightPageWidth = pageWidth;
        _ocrHighlightPageHeight = pageHeight;
        InvalidateCanvasSurface();
    }

    private void ConfigureSurfaceView()
    {
#if ANDROID
        _readerSurfaceView.PaintSurface += OnGlPaintSurface;
#else
        _readerSurfaceView.PaintSurface += OnCpuPaintSurface;
#endif
        _readerSurfaceView.HandlerChanged += OnCanvasHandlerChanged;

        var pinch = new PinchGestureRecognizer();
        pinch.PinchUpdated += OnPinchUpdated;

        var pan = new PanGestureRecognizer();
        pan.PanUpdated += OnPanUpdated;

        var doubleTap = new TapGestureRecognizer { NumberOfTapsRequired = 2 };
        doubleTap.Tapped += OnDoubleTapped;

        var singleTap = new TapGestureRecognizer { NumberOfTapsRequired = 1 };
        singleTap.Tapped += OnSingleTapped;

        _readerSurfaceView.GestureRecognizers.Add(pinch);
        _readerSurfaceView.GestureRecognizers.Add(pan);
        _readerSurfaceView.GestureRecognizers.Add(doubleTap);
        _readerSurfaceView.GestureRecognizers.Add(singleTap);

        CanvasHost.Content = _readerSurfaceView;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (AppLifetime.IsShuttingDown) return;
        if (e.PropertyName == nameof(ReaderViewModel.IsReadingLocked) && ViewModel?.IsReadingLocked == true)
        {
            PauseAutoScroll();
            StopFlingInertia();
            _isActivelyInteracting = false;
            ExitPdfDrawingMode();
            ClearPdfSelection();
        }
        if (e.PropertyName is nameof(ReaderViewModel.IsReadingOptionsVisible) && ViewModel?.IsReadingOptionsVisible == true)
        {
            PauseAutoScroll();
            ExitPdfDrawingMode();
            ClearPdfSelection();
        }
        if (e.PropertyName is nameof(ReaderViewModel.IsNavigationOverlayVisible) && ViewModel?.IsNavigationOverlayVisible == true)
        {
            PauseAutoScroll();
            ExitPdfDrawingMode();
            ClearPdfSelection();
        }
        if (e.PropertyName == nameof(ReaderViewModel.HasPdfOutline))
        {
            MainThread.BeginInvokeOnMainThread(SyncNavigationTabColumns);
        }
        if (e.PropertyName is nameof(ReaderViewModel.CurrentPageNumber)
            or nameof(ReaderViewModel.SliderMaximum)
            or nameof(ReaderViewModel.TotalPages)
            or nameof(ReaderViewModel.IsHudVisible))
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!AppLifetime.IsShuttingDown)
                {
                    SyncSliderFromViewModel();
                    UpdatePdfOcrControls();
                    UpdateAutoScrollPillPosition();
                }
            });
        }

        if (e.PropertyName is nameof(ReaderViewModel.IsHudVisible)
            or nameof(ReaderViewModel.IsReadingOptionsVisible)
            or nameof(ReaderViewModel.IsNavigationOverlayVisible))
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!AppLifetime.IsShuttingDown) ScheduleHudHide();
            });
        }

        if (e.PropertyName is nameof(ReaderViewModel.PageFitMode)
            or nameof(ReaderViewModel.LayoutMode)
            or nameof(ReaderViewModel.IsCoverSoloInDoublePage)
            or nameof(ReaderViewModel.IsSmartCropMarginsEnabled)
            or nameof(ReaderViewModel.VisualFilter))
        {
            if (ViewModel?.IsContinuousVertical != true)
            {
                StopAutoScroll();
            }
            if (e.PropertyName is nameof(ReaderViewModel.PageFitMode) or nameof(ReaderViewModel.LayoutMode))
            {
                ResetZoomAndVerticalPosition();
            }
            _activeContentBounds = SKRect.Empty;
            InvalidateCanvasSurface();
            return;
        }

        if (e.PropertyName == nameof(ReaderViewModel.CurrentPageIndex) && !(ViewModel?.IsContinuousVertical ?? false))
        {
            ResetZoomAndVerticalPosition();
            _activeContentBounds = SKRect.Empty;
            InvalidateCanvasSurface();
        }
        if (e.PropertyName is nameof(ReaderViewModel.CurrentPageIndex) or nameof(ReaderViewModel.CurrentBook))
        {
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                if (!AppLifetime.IsShuttingDown)
                {
                    ResetPdfDrawingCacheIfBookChanged();
                    if (ViewModel?.CurrentBook?.Format == BookFormat.Pdf)
                        EnsurePageDrawingLoaded(ViewModel.CurrentPageIndex + 1);
                    SyncPdfDrawingToolbarUi();
                    await RefreshPdfTextPageAsync();
                }
            });
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ActiveInstance = this;
#if ANDROID
        AndroidSafeArea.Changed += OnAndroidSafeInsetsChanged;
        _safeInsets = AndroidSafeArea.Current;
#endif
        if (_readerSurfaceView.Handler?.PlatformView != null)
        {
            AttachPlatformInput(_readerSurfaceView);
            _platformInputAttached = true;
        }
        if (ViewModel is { IsReadingLocked: false } vm) vm.IsHudVisible = true;
        ViewModel?.UpdateViewportSize(Width, Height);
        UpdateAdaptiveHudLayout(Width, Height);
        SyncNavigationTabColumns();
        SyncSliderFromViewModel();
        InvalidateCanvasSurface();
        ScheduleHudHide();
        _ = RefreshPdfTextPageAsync();
    }

    private void ScheduleHudHide()
    {
        _hudHideCts?.Cancel();
        _hudHideCts?.Dispose();
        _hudHideCts = null;
        if (ViewModel is not { IsHudVisible: true, IsReadingOptionsVisible: false, IsNavigationOverlayVisible: false }) return;
        var cts = new CancellationTokenSource();
        _hudHideCts = cts;
        _ = HideHudAfterInactivityAsync(cts.Token);
    }

    private void OnLockedPageTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel is not { IsReadingLocked: true } vm) return;
        vm.IsUnlockButtonVisible = true;
        ScheduleUnlockButtonHide();
    }

    private void OnUnlockButtonClicked(object? sender, EventArgs e)
    {
        _unlockButtonHideCts?.Cancel();
        _unlockButtonHideCts?.Dispose();
        _unlockButtonHideCts = null;
        ViewModel?.UnlockReadingCommand.Execute(null);
        ScheduleHudHide();
    }

    private void ScheduleUnlockButtonHide()
    {
        _unlockButtonHideCts?.Cancel();
        _unlockButtonHideCts?.Dispose();
        var cts = new CancellationTokenSource();
        _unlockButtonHideCts = cts;
        _ = HideUnlockButtonAfterInactivityAsync(cts.Token);
    }

    private async Task HideUnlockButtonAfterInactivityAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), token);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (!AppLifetime.IsShuttingDown && !token.IsCancellationRequested && ViewModel is { IsReadingLocked: true } vm)
                    vm.IsUnlockButtonVisible = false;
            });
        }
        catch (OperationCanceledException) { }
    }

    private async Task HideHudAfterInactivityAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (!AppLifetime.IsShuttingDown && !token.IsCancellationRequested && !_sliderDragActive && !_isActivelyInteracting
                    && ViewModel is { IsReadingOptionsVisible: false, IsNavigationOverlayVisible: false } vm)
                    vm.IsHudVisible = false;
            });
        }
        catch (OperationCanceledException) { }
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        _activeContentBounds = SKRect.Empty;
        ViewModel?.UpdateViewportSize(width, height);
        UpdateAdaptiveHudLayout(width, height);
        _pdfSearchPanel?.SetAvailableHeight(height);
        ClampPan();
        InvalidateCanvasSurface();
        SchedulePdfSelectionMenuReposition();
    }

    private void UpdateAdaptiveHudLayout(double width, double height)
    {
        if (width <= 0 || height <= 0 || TopHudBar == null || BottomHudBar == null)
        {
            return;
        }

        var isCompactHeight = height < 520;

#if ANDROID
        var safe = new Thickness(_safeInsets.Left, _safeInsets.Top, _safeInsets.Right, _safeInsets.Bottom);
#else
        var safe = new Thickness(0);
#endif
        TopHudBar.Margin = isCompactHeight
            ? new Thickness(8 + safe.Left, 6 + safe.Top, 8 + safe.Right, 0)
            : new Thickness(14 + safe.Left, 14 + safe.Top, 14 + safe.Right, 0);
        TopHudBar.Padding = isCompactHeight ? new Thickness(10, 8) : new Thickness(14, 12);
        // Icon buttons leave room for the title on the same row at phone widths.
        ReadingOptionsPanel.Margin = new Thickness(safe.Left, 8 + safe.Top, 8 + safe.Right, 8 + safe.Bottom);
        ReadingOptionsPanel.WidthRequest = Math.Min(340, Math.Max(0, width - safe.Left - safe.Right - 16));
        BookmarksPanel.Margin = Thickness.Zero;
        BookmarksPanel.Padding = new Thickness(14 + safe.Left, 12 + safe.Top, 14 + safe.Right, 12 + safe.Bottom);
        PdfSearchHost.Margin = new Thickness(8 + safe.Left, (isCompactHeight ? 58 : 72) + safe.Top, 8 + safe.Right, 0);
        PdfNotesHost.Margin = new Thickness(16 + safe.Left, (isCompactHeight ? 62 : 76) + safe.Top, 16 + safe.Right, 92 + safe.Bottom);
        PdfOcrBanner.Margin = new Thickness(12 + safe.Left, 0, 12 + safe.Right, (isCompactHeight ? 128 : 176) + safe.Bottom);
        if (PdfDrawingToolbar != null)
            PdfDrawingToolbar.Margin = new Thickness(10 + safe.Left, 0, 10 + safe.Right, 12 + safe.Bottom);
        UnlockButton.Margin = new Thickness(0, 0, 20 + safe.Right, 20 + safe.Bottom);
        var thumbnailSpan = ResponsiveLayout.GetColumnCount(width - safe.Left - safe.Right - 30, 140, 10, 8);
        if (ThumbnailGridLayout.Span != thumbnailSpan)
        {
            ThumbnailGridLayout.Span = thumbnailSpan;
            if (ViewModel is { IsThumbnailGridVisible: true } reader)
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80), () =>
                    ThumbnailsView.ScrollTo(reader.CurrentPageIndex, position: ScrollToPosition.Center, animate: false));
        }

        BottomHudBar.Margin = isCompactHeight
            ? new Thickness(8 + safe.Left, 0, 8 + safe.Right, 6 + safe.Bottom)
            : new Thickness(14 + safe.Left, 0, 14 + safe.Right, 14 + safe.Bottom);
        BottomHudBar.Padding = isCompactHeight ? new Thickness(12, 6) : new Thickness(16, 10, 16, 12);
        BottomHudStack.Spacing = isCompactHeight ? 2 : 6;
        var stackedNavigation = width < 360;
        BottomNavigationGrid.RowSpacing = stackedNavigation ? 6 : 0;
        Grid.SetRow(PageIndicatorLabel, 0);
        Grid.SetColumn(PageIndicatorLabel, stackedNavigation ? 0 : 1);
        Grid.SetColumnSpan(PageIndicatorLabel, stackedNavigation ? 3 : 1);
        Grid.SetRow(PreviousPageButton, stackedNavigation ? 1 : 0);
        Grid.SetRow(NextPageButton, stackedNavigation ? 1 : 0);
        var pageButtonPadding = width < 400 ? new Thickness(5, 8) : new Thickness(12, 8);
        PreviousPageButton.Padding = pageButtonPadding;
        NextPageButton.Padding = pageButtonPadding;

        if (width > 980)
        {
            TopHudBar.HorizontalOptions = LayoutOptions.Center;
            TopHudBar.WidthRequest = Math.Min(940, width - safe.Left - safe.Right - 32);

            BottomHudBar.HorizontalOptions = LayoutOptions.Center;
            BottomHudBar.WidthRequest = Math.Min(860, width - safe.Left - safe.Right - 32);
        }
        else
        {
            TopHudBar.HorizontalOptions = LayoutOptions.Fill;
            TopHudBar.WidthRequest = -1;

            BottomHudBar.HorizontalOptions = LayoutOptions.Fill;
            BottomHudBar.WidthRequest = -1;
        }
    }

#if ANDROID
    private void OnAndroidSafeInsetsChanged(AndroidSafeInsets insets)
    {
        _safeInsets = insets;
        UpdateAdaptiveHudLayout(Width, Height);
    }
#endif

    private void OnCanvasHandlerChanged(object? sender, EventArgs e)
    {
        if (_platformInputAttached || _readerSurfaceView.Handler?.PlatformView == null)
        {
            return;
        }

        _platformInputAttached = true;
        AttachPlatformInput(_readerSurfaceView);
    }

    private void OnPageContentReady(object? sender, EventArgs e)
    {
        InvalidateCanvasSurface();
    }

    private void SyncSliderFromViewModel()
    {
        var vm = ViewModel;
        if (vm == null || _sliderDragActive || PageSlider == null)
        {
            return;
        }

        var targetMax = Math.Max(2.0, vm.SliderMaximum);
        var targetVal = Math.Clamp((double)vm.CurrentPageNumber, 1.0, targetMax);

        _isUpdatingSliderFromCode = true;
        try
        {
            if (Math.Abs(PageSlider.Maximum - targetMax) > 0.01)
            {
                PageSlider.Maximum = targetMax;
            }

            if (Math.Abs(PageSlider.Value - targetVal) > 0.01)
            {
                PageSlider.Value = targetVal;
            }
        }
        finally
        {
            _isUpdatingSliderFromCode = false;
        }
    }

    private void OnPageSliderDragStarted(object? sender, EventArgs e)
    {
        PauseAutoScroll();
        _sliderDragActive = true;
        _sliderTrackClickCts?.Cancel();
        _hudHideCts?.Cancel();
    }

    private void OnPageSliderValueChanged(object? sender, ValueChangedEventArgs e)
    {
        if (_isUpdatingSliderFromCode) return;

        var vm = ViewModel;
        if (vm == null || vm.TotalPages <= 0) return;

        var targetPage = Math.Clamp((int)Math.Round(e.NewValue), 1, vm.TotalPages);
        _pendingSliderPage = targetPage;
        vm.PageIndicator = $"Página {targetPage} / {vm.TotalPages}";

        if (_sliderDragActive)
        {
            return;
        }

        // Si el usuario pulsa directamente en la pista del Slider (p. ej. en Windows sin DragStarted/DragCompleted),
        // aplicar el salto de página tras una breve pausa de estabilización.
        _sliderTrackClickCts?.Cancel();
        _sliderTrackClickCts?.Dispose();
        var cts = new CancellationTokenSource();
        _sliderTrackClickCts = cts;
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(75, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;

                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    if (ct.IsCancellationRequested || _sliderDragActive) return;
                    ResetZoomAndVerticalPosition();
                    await vm.OnSliderPageSelectedAsync(targetPage);
                    SyncSliderFromViewModel();
                });
            }
            catch (OperationCanceledException)
            {
                // Reemplazado por un ajuste más reciente
            }
        }, ct);
    }

    private async void OnPageSliderDragCompleted(object? sender, EventArgs e)
    {
        var vm = ViewModel;
        if (vm == null) return;

        _sliderTrackClickCts?.Cancel();
        _sliderDragActive = false;
        ResetZoomAndVerticalPosition();
        await vm.OnSliderPageSelectedAsync(_pendingSliderPage);
        SyncSliderFromViewModel();
        ScheduleHudHide();
    }

    private void OnShowThumbnailsClicked(object? sender, EventArgs e)
    {
        var vm = ViewModel;
        if (vm == null) return;
        vm.ShowThumbnailsCommand.Execute(null);
        if (vm.IsThumbnailGridVisible)
            ThumbnailsView.ScrollTo(vm.CurrentPageIndex, position: ScrollToPosition.Center, animate: false);
    }

    private async void OnBookmarkSelected(object? sender, SelectionChangedEventArgs e) =>
        await NavigateFromOverlayAsync(BookmarksView, e);

    private async void OnThumbnailSelected(object? sender, SelectionChangedEventArgs e) =>
        await NavigateFromOverlayAsync(ThumbnailsView, e);

    private async void OnOutlineSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not PdfOutlineItem item || ViewModel is not { } vm) return;
        OutlineView.SelectedItem = null;
        vm.CloseNavigationOverlayCommand.Execute(null);
        await vm.GoToPageAsync(item.PageNumber - 1);
    }

    private void SyncNavigationTabColumns()
    {
        if (NavigationTabsGrid == null) return;
        var hasOutline = ViewModel?.HasPdfOutline == true;
        NavigationTabsGrid.ColumnDefinitions = hasOutline
            ? new ColumnDefinitionCollection(
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star))
            : new ColumnDefinitionCollection(
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star));
    }

    private void OnToggleAutoScrollClicked(object? sender, EventArgs e)
    {
        if (ViewModel?.IsReadingOptionsVisible == true)
        {
            ViewModel.CloseReadingOptionsCommand.Execute(null);
        }
        ToggleAutoScrollFromUi();
    }

    private void OnAutoScrollPlayPauseClicked(object? sender, EventArgs e)
    {
        if (_isAutoScrollRunning) PauseAutoScroll();
        else StartAutoScroll();
    }

    private void OnAutoScrollSlowerClicked(object? sender, EventArgs e) => StepAutoScrollSpeed(-1);
    private void OnAutoScrollFasterClicked(object? sender, EventArgs e) => StepAutoScrollSpeed(1);
    private void OnAutoScrollCloseClicked(object? sender, EventArgs e) => StopAutoScroll();

    private async Task NavigateFromOverlayAsync(CollectionView view, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not PageNavigationItem item || ViewModel is not { } vm) return;
        view.SelectedItem = null;
        vm.CloseNavigationOverlayCommand.Execute(null);
        await vm.GoToPageAsync(item.PageNumber - 1);
    }

    protected override bool OnBackButtonPressed()
    {
        if (NebulaDialog.TryDismissActive()) return true;
        if (_pdfSearchPanel?.IsVisible == true) { _pdfSearchPanel.Hide(); PdfSearchHost.IsVisible = false; return true; }
        if (_pdfNotesPanel?.IsVisible == true) { _pdfNotesPanel.Hide(); PdfNotesHost.IsVisible = false; return true; }
        if (IsPdfDrawingMode) { ExitPdfDrawingMode(); return true; }
        if (HasPdfSelection || HasActivePdfHighlightEdit) { ClearPdfSelection(); return true; }
        if (ViewModel is not { } vm) return base.OnBackButtonPressed();
        if (vm.IsReadingLocked) return true;
        if (vm.IsReadingOptionsVisible)
        {
            vm.CloseReadingOptionsCommand.Execute(null);
            return true;
        }
        if (vm.IsNavigationOverlayVisible)
        {
            vm.CloseNavigationOverlayCommand.Execute(null);
            return true;
        }
        // Usar la misma salida que el botón del visor: persistir antes de recargar la biblioteca.
        if (!vm.CloseReaderCommand.IsRunning)
        {
            _ = vm.CloseReaderCommand.ExecuteAsync(null);
        }
        return true;
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (ReferenceEquals(ActiveInstance, this))
        {
            ActiveInstance = null;
        }
#if ANDROID
        AndroidSafeArea.Changed -= OnAndroidSafeInsetsChanged;
#endif
        if (!AppLifetime.IsShuttingDown)
        {
            if (ViewModel is { IsReadingLocked: true } vm)
                vm.UnlockReadingCommand.Execute(null);
            ViewModel?.CloseNavigationOverlayCommand.Execute(null);
            ViewModel?.CloseReadingOptionsCommand.Execute(null);
        }
        StopTransientActivities();
    }

    public void PrepareForShutdown()
    {
        if (ReferenceEquals(ActiveInstance, this))
        {
            ActiveInstance = null;
        }
        StopTransientActivities();
        ViewModel?.SaveProgressForShutdown();
    }

    private void StopTransientActivities()
    {
        StopPdfDrawingActivities();
        StopPdfTextActivities();
        _unlockButtonHideCts?.Cancel();
        _unlockButtonHideCts?.Dispose();
        _unlockButtonHideCts = null;
        _hudHideCts?.Cancel();
        _hudHideCts?.Dispose();
        _hudHideCts = null;
        StopAutoScroll();
        StopFlingInertia();
        _sliderTrackClickCts?.Cancel();
        _sliderTrackClickCts?.Dispose();
        _sliderTrackClickCts = null;
        if (_sliderDragActive)
        {
            _sliderDragActive = false;
        }
        DetachPlatformInput();
        _platformInputAttached = false;
    }

    private partial void AttachPlatformInput(View surfaceView);
    private partial void DetachPlatformInput();
    private partial void StartVSyncLoop();
    private partial void StopVSyncLoop();
}
