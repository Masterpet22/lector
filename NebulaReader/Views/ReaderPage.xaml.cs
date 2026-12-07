using System.Diagnostics;
using NebulaReader.Models;
using NebulaReader.Services;
using NebulaReader.ViewModels;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace NebulaReader.Views;

/// <summary>
/// Visor de lectura basado en SKCanvasView con SKMatrix para zoom/pan, gestos táctiles,
/// soporte de ratón en Windows, modos de lectura y HUD translúcido.
/// </summary>
public partial class ReaderPage : ContentPage
{
    private const float MinZoom = 1.0f;
    private const float MaxZoom = 5.0f;
    private const float DoubleTapZoom = 2.25f;
    private const float PageGapPx = 16.0f;
    private static readonly SKSamplingOptions HighQualitySampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);
    private static readonly SKSamplingOptions FastGestureSampling = new(SKFilterMode.Linear, SKMipmapMode.None);
    private static readonly float[] SoftNightInvertMatrix =
    [
        -0.80f,  0.00f,  0.00f, 0.00f, 0.88f,
         0.00f, -0.80f,  0.00f, 0.00f, 0.88f,
         0.00f,  0.00f, -0.78f, 0.00f, 0.90f,
         0.00f,  0.00f,  0.00f, 1.00f, 0.00f
    ];
    private static readonly float[] SepiaMatrix =
    [
        0.393f, 0.769f, 0.189f, 0.00f, -0.04f,
        0.349f, 0.686f, 0.168f, 0.00f, -0.05f,
        0.272f, 0.534f, 0.131f, 0.00f, -0.08f,
        0.000f, 0.000f, 0.000f, 1.00f,  0.00f
    ];

    // Instancias reutilizables para evitar asignaciones GC por frame
    private static readonly SKPaint NightInvertPaint = new()
    {
        ColorFilter = SKColorFilter.CreateColorMatrix(SoftNightInvertMatrix)
    };
    private static readonly SKPaint SepiaPaint = new()
    {
        ColorFilter = SKColorFilter.CreateColorMatrix(SepiaMatrix)
    };
    private static readonly SKPaint PlaceholderFillPaint = new()
    {
        Color = new SKColor(0x12, 0x10, 0x1E),
        Style = SKPaintStyle.Fill
    };
    private static readonly SKPaint PlaceholderBorderPaint = new()
    {
        Color = new SKColor(0x7C, 0x3A, 0xED),
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 2f
    };
    private static readonly SKPaint PlaceholderTextPaint = new()
    {
        Color = new SKColor(0xD8, 0x84, 0xFF),
        IsAntialias = true
    };
    private static readonly SKFont PlaceholderFont = new()
    {
        Size = 28f
    };

    private float _zoom = 1.0f;
    private float _panX;
    private float _panY;
    private float _verticalScrollOffset;
    private float _lastCurrentPageFittedHeight;
    private float _lastPrevPageFittedHeight;
    private SKRect _activeContentBounds;
    private PdfOcrResult? _ocrHighlight;
    private int _ocrHighlightOffset;
    private int _ocrHighlightLength;
    private double _ocrHighlightPageWidth;
    private double _ocrHighlightPageHeight;

#if ANDROID
    private readonly SKGLView _readerSurfaceView = new();
#else
    private readonly SKCanvasView _readerSurfaceView = new();
#endif

    private double _lastPanTotalX;
    private double _lastPanTotalY;
    private double _swipeAccumulatedX;
    private readonly (long TimestampTicks, float TotalYPx)[] _panSamples = new (long, float)[16];
    private int _panSampleCount;
    private int _panSampleWriteIndex;
    private float _flingVelocityPxPerSec;
    private float _pendingSmoothScrollPx;
    private long _lastVSyncTickTimestamp;
    private bool _isActivelyInteracting;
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

    private SKSamplingOptions CurrentSampling => _isActivelyInteracting ? FastGestureSampling : HighQualitySampling;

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

    private void DrawOcrHighlight(SKCanvas canvas, int pageIndex, SKRect destination)
    {
#if WINDOWS
        return;
#else
        if (_ocrHighlight?.PageNumber != pageIndex + 1 || _ocrHighlightPageWidth <= 0 ||
            _ocrHighlightPageHeight <= 0) return;
        var box = PdfOcrPageComposer.BoundsForRange(_ocrHighlight,
            _ocrHighlightOffset, _ocrHighlightLength);
        if (box == null) return;
        var left = destination.Left + (float)(box.Value.Left / _ocrHighlightPageWidth * destination.Width);
        var right = destination.Left + (float)(box.Value.Right / _ocrHighlightPageWidth * destination.Width);
        var top = destination.Top + (float)((_ocrHighlightPageHeight - box.Value.Top) /
            _ocrHighlightPageHeight * destination.Height);
        var bottom = destination.Top + (float)((_ocrHighlightPageHeight - box.Value.Bottom) /
            _ocrHighlightPageHeight * destination.Height);
        using var fill = new SKPaint { Color = new SKColor(255, 212, 67, 88),
            Style = SKPaintStyle.Fill };
        using var border = new SKPaint { Color = new SKColor(255, 198, 40, 220),
            Style = SKPaintStyle.Stroke, StrokeWidth = 2, IsAntialias = true };
        var rectangle = new SKRect(left, top, right, bottom);
        canvas.DrawRect(rectangle, fill);
        canvas.DrawRect(rectangle, border);
#endif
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
            StopFlingInertia();
            _isActivelyInteracting = false;
            ExitPdfDrawingMode();
            ClearPdfSelection();
        }
        if (e.PropertyName is nameof(ReaderViewModel.IsReadingOptionsVisible) && ViewModel?.IsReadingOptionsVisible == true)
        {
            ExitPdfDrawingMode();
            ClearPdfSelection();
        }
        if (e.PropertyName is nameof(ReaderViewModel.IsNavigationOverlayVisible) && ViewModel?.IsNavigationOverlayVisible == true)
        {
            ExitPdfDrawingMode();
            ClearPdfSelection();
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

        if (e.PropertyName is nameof(ReaderViewModel.PageFitMode) or nameof(ReaderViewModel.LayoutMode))
        {
            ResetZoomAndVerticalPosition();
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

#if ANDROID
    private void OnGlPaintSurface(object? sender, SKPaintGLSurfaceEventArgs e)
    {
        RenderSurface(e.Surface.Canvas, e.Info.Width, e.Info.Height);
    }
#else
    private void OnCpuPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        RenderSurface(e.Surface.Canvas, e.Info.Width, e.Info.Height);
    }
#endif

    private void RenderSurface(SKCanvas canvas, int pixelWidth, int pixelHeight)
    {
        var vm = ViewModel;

        var backgroundColor = vm?.IsNightMode ?? true
            ? new SKColor(0x08, 0x07, 0x0E)
            : new SKColor(0x12, 0x10, 0x1E);
        canvas.Clear(backgroundColor);

        if (vm == null || vm.TotalPages <= 0)
        {
            return;
        }

        float width = pixelWidth;
        float height = pixelHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        UpdateExpectedContentBounds(vm, width, height);
        ClampPan(width, height);

        var transform = BuildTransformMatrix(width, height);
        canvas.Save();
        canvas.SetMatrix(transform);

        // PDF pages may contain illustrations and scans. Keep their pixels untouched.
        var filterPaint = vm.CurrentBook?.Format == BookFormat.Pdf
            ? null : GetCachedFilterPaint(vm.VisualFilter);

        BeginRenderVisiblePdfPageRects();

        if (vm.IsContinuousVertical)
        {
            DrawContinuousVertical(canvas, vm, width, height, filterPaint);
        }
        else if (vm.IsDoublePageActive)
        {
            DrawDoublePageSpread(canvas, vm, width, height, filterPaint);
        }
        else
        {
            DrawSinglePage(canvas, vm, vm.CurrentPageIndex, width, height, filterPaint);
        }

        canvas.Restore();
    }

    private void UpdateExpectedContentBounds(ReaderViewModel vm, float canvasWidth, float canvasHeight)
    {
        if (vm.IsContinuousVertical)
        {
            var expectedSize = GetContinuousPageSize(vm, vm.CurrentPageIndex, canvasWidth, canvasHeight);
            var left = (canvasWidth - expectedSize.Width) / 2f;
            _activeContentBounds = new SKRect(left, 0f, left + expectedSize.Width, canvasHeight);
            return;
        }

        if (vm.IsDoublePageActive && vm.CurrentPageIndex + 1 < vm.TotalPages)
        {
            var gap = GetSpreadGapPx(canvasWidth);
            var halfWidth = (canvasWidth - gap) / 2f;
            var leftAspect = vm.GetExpectedAspectRatio(vm.IsRightToLeftManga ? vm.CurrentPageIndex + 1 : vm.CurrentPageIndex);
            var rightAspect = vm.GetExpectedAspectRatio(vm.IsRightToLeftManga ? vm.CurrentPageIndex : vm.CurrentPageIndex + 1);
            var leftAligned = CalculateSpreadHalfRect(1000f, 1000f * leftAspect, 0f, halfWidth, canvasHeight, vm.PageFitMode, alignRightToSpine: true);
            var rightAligned = CalculateSpreadHalfRect(1000f, 1000f * rightAspect, halfWidth + gap, halfWidth, canvasHeight, vm.PageFitMode, alignRightToSpine: false);
            _activeContentBounds = SKRect.Union(leftAligned, rightAligned);
            return;
        }

        var aspect = vm.GetExpectedAspectRatio(vm.CurrentPageIndex);
        _activeContentBounds = CalculateFittedRect(1000f, 1000f * aspect, 0, 0, canvasWidth, canvasHeight, vm.PageFitMode);
    }

    private static SKPaint? GetCachedFilterPaint(ReaderVisualFilter filter)
    {
        return filter switch
        {
            ReaderVisualFilter.NightInvert => NightInvertPaint,
            ReaderVisualFilter.Sepia => SepiaPaint,
            _ => null
        };
    }

    private void DrawSurfaceBitmapOrImage(SKCanvas canvas, SKImage? image, SKBitmap bitmap, SKRect dest, SKPaint? paint)
    {
#if ANDROID
        if (image != null)
        {
            canvas.DrawImage(image, dest, CurrentSampling, paint);
            return;
        }
#endif
        canvas.DrawBitmap(bitmap, dest, CurrentSampling, paint);
    }

    private void DrawSinglePage(SKCanvas canvas, ReaderViewModel vm, int pageIndex, float canvasWidth, float canvasHeight, SKPaint? paint)
    {
        vm.RequestPageLoadIfNeeded(pageIndex);

        if (!vm.TryDrawCachedPage(pageIndex, preferredFitWidthPx: null, (image, bitmap) =>
        {
            var dest = CalculateFittedRect(bitmap.Width, bitmap.Height, 0, 0, canvasWidth, canvasHeight, vm.PageFitMode);
            _activeContentBounds = dest;
            DrawSurfaceBitmapOrImage(canvas, image, bitmap, dest, paint);
            DrawOcrHighlight(canvas, pageIndex, dest);
            DrawPdfTextOverlays(canvas, pageIndex, dest);
        }))
        {
            var fallbackRect = CalculateFittedRect(1000f, 1000f * vm.GetExpectedAspectRatio(pageIndex), 0, 0, canvasWidth, canvasHeight, vm.PageFitMode);
            _activeContentBounds = fallbackRect;
            DrawPlaceholderCard(canvas, pageIndex, fallbackRect.Left, fallbackRect.Top, fallbackRect.Width, fallbackRect.Height);
        }
    }

    private void DrawDoublePageSpread(SKCanvas canvas, ReaderViewModel vm, float canvasWidth, float canvasHeight, SKPaint? paint)
    {
        var currentIndex = vm.CurrentPageIndex;
        var nextIndex = currentIndex + 1 < vm.TotalPages ? currentIndex + 1 : -1;

        if (nextIndex < 0)
        {
            DrawSinglePage(canvas, vm, currentIndex, canvasWidth, canvasHeight, paint);
            return;
        }

        var leftIndex = vm.IsRightToLeftManga ? nextIndex : currentIndex;
        var rightIndex = vm.IsRightToLeftManga ? currentIndex : nextIndex;

        vm.RequestPageLoadIfNeeded(leftIndex);
        vm.RequestPageLoadIfNeeded(rightIndex);

        var gap = GetSpreadGapPx(canvasWidth);
        var halfWidth = (canvasWidth - gap) / 2f;
        var rightX = halfWidth + gap;

        var leftBounds = DrawSpreadHalf(canvas, vm, leftIndex, 0f, halfWidth, canvasHeight, alignRightToSpine: true, paint);
        var rightBounds = DrawSpreadHalf(canvas, vm, rightIndex, rightX, halfWidth, canvasHeight, alignRightToSpine: false, paint);

        _activeContentBounds = SKRect.Union(leftBounds, rightBounds);
    }

    private SKRect DrawSpreadHalf(
        SKCanvas canvas,
        ReaderViewModel vm,
        int pageIndex,
        float slotX,
        float slotWidth,
        float canvasHeight,
        bool alignRightToSpine,
        SKPaint? paint)
    {
        SKRect result = SKRect.Empty;

        if (!vm.TryDrawCachedPage(pageIndex, preferredFitWidthPx: null, (image, bitmap) =>
        {
            result = CalculateSpreadHalfRect(bitmap.Width, bitmap.Height, slotX, slotWidth, canvasHeight, vm.PageFitMode, alignRightToSpine);
            DrawSurfaceBitmapOrImage(canvas, image, bitmap, result, paint);
            DrawOcrHighlight(canvas, pageIndex, result);
            DrawPdfTextOverlays(canvas, pageIndex, result);
        }))
        {
            result = CalculateSpreadHalfRect(1000f, 1000f * vm.GetExpectedAspectRatio(pageIndex), slotX, slotWidth, canvasHeight, vm.PageFitMode, alignRightToSpine);
            DrawPlaceholderCard(canvas, pageIndex, result.Left, result.Top, result.Width, result.Height);
        }

        return result;
    }

    private static SKRect CalculateSpreadHalfRect(
        float sourceWidth,
        float sourceHeight,
        float slotX,
        float slotWidth,
        float canvasHeight,
        PageFitMode fitMode,
        bool alignRightToSpine)
    {
        var dest = CalculateFittedRect(sourceWidth, sourceHeight, slotX, 0, slotWidth, canvasHeight, fitMode);
        var left = alignRightToSpine ? (slotX + slotWidth) - dest.Width : slotX;
        return new SKRect(left, dest.Top, left + dest.Width, dest.Bottom);
    }

    private static float GetSpreadGapPx(float canvasWidth) =>
        MathF.Min(PageGapPx, MathF.Max(4f, canvasWidth * 0.015f));

    private static float GetContinuousMaxPageWidth(float canvasWidth, float canvasHeight)
    {
        if (canvasWidth <= 0 || canvasHeight <= 0) return Math.Max(1f, canvasWidth);
        return Math.Min(canvasWidth, canvasHeight * 1.15f);
    }

    private static SKSize GetContinuousPageSize(ReaderViewModel vm, int pageIndex, float canvasWidth, float canvasHeight, float? knownAspectRatio = null)
    {
        var aspect = knownAspectRatio ?? vm.GetExpectedAspectRatio(pageIndex);
        aspect = Math.Clamp(aspect, 0.2f, 4.5f);

        return vm.PageFitMode switch
        {
            PageFitMode.FitWidth => new SKSize(Math.Max(1f, canvasWidth), Math.Max(1f, canvasWidth) * aspect),
            PageFitMode.FitHeight => new SKSize(Math.Max(1f, canvasHeight) / aspect, Math.Max(1f, canvasHeight)),
            _ => new SKSize(
                GetContinuousMaxPageWidth(canvasWidth, canvasHeight),
                GetContinuousMaxPageWidth(canvasWidth, canvasHeight) * aspect)
        };
    }

    private static float GetContinuousPageHeight(ReaderViewModel vm, int pageIndex, float canvasWidth, float canvasHeight)
    {
        return GetContinuousPageSize(vm, pageIndex, canvasWidth, canvasHeight).Height;
    }

    private int? GetContinuousFitWidthPx(float targetPageWidth)
    {
#if ANDROID
        // En Android SKGLView dibuja texturas directamente en GPU sin necesidad de copia CPU escalada
        return null;
#else
        if (_zoom > 1.02f || targetPageWidth <= 64f) return null;
        return (int)Math.Ceiling(targetPageWidth);
#endif
    }

    private void DrawContinuousVertical(SKCanvas canvas, ReaderViewModel vm, float canvasWidth, float canvasHeight, SKPaint? paint)
    {
        var current = vm.CurrentPageIndex;
        var referenceSize = GetContinuousPageSize(vm, current, canvasWidth, canvasHeight);
        var fitWidthPx = GetContinuousFitWidthPx(referenceSize.Width);
        if (fitWidthPx.HasValue)
        {
            vm.SetPreferredFitWidthPx(fitWidthPx.Value);
        }

        var widestPageWidth = referenceSize.Width;

        // Dibuja todos los espacios de página visibles hacia abajo [actual, actual + 1, actual + 2, ...]
        var topY = -_verticalScrollOffset;
        for (var pageIdx = current; pageIdx < vm.TotalPages && topY <= canvasHeight; pageIdx++)
        {
            var expectedSize = GetContinuousPageSize(vm, pageIdx, canvasWidth, canvasHeight);
            var slotWidth = expectedSize.Width;
            var slotHeight = expectedSize.Height;
            widestPageWidth = Math.Max(widestPageWidth, slotWidth);

            if (pageIdx == current)
            {
                _lastCurrentPageFittedHeight = slotHeight;
            }

            if (topY + slotHeight >= 0)
            {
                vm.RequestPageLoadIfNeeded(pageIdx);
                var currentY = topY;
                var currentSlotWidth = slotWidth;
                var currentSlotHeight = slotHeight;

                var drew = vm.TryDrawCachedPage(pageIdx, fitWidthPx, (image, bitmap) =>
                {
                    var aspect = bitmap.Height / (float)Math.Max(1, bitmap.Width);
                    var actualSize = GetContinuousPageSize(vm, pageIdx, canvasWidth, canvasHeight, aspect);
                    currentSlotWidth = actualSize.Width;
                    currentSlotHeight = actualSize.Height;
                    widestPageWidth = Math.Max(widestPageWidth, currentSlotWidth);

                    if (pageIdx == current)
                    {
                        _lastCurrentPageFittedHeight = currentSlotHeight;
                    }

                    var x = (canvasWidth - currentSlotWidth) / 2f;
                    DrawSurfaceBitmapOrImage(
                        canvas,
                        image,
                        bitmap,
                        new SKRect(x, currentY, x + currentSlotWidth, currentY + currentSlotHeight),
                        paint);
                    DrawOcrHighlight(canvas, pageIdx,
                        new SKRect(x, currentY, x + currentSlotWidth, currentY + currentSlotHeight));
                    DrawPdfTextOverlays(canvas, pageIdx,
                        new SKRect(x, currentY, x + currentSlotWidth, currentY + currentSlotHeight));
                });

                if (!drew)
                {
                    var x = (canvasWidth - currentSlotWidth) / 2f;
                    DrawPlaceholderCard(canvas, pageIdx, x, currentY, currentSlotWidth, currentSlotHeight);
                }

                slotHeight = currentSlotHeight;
            }

            topY += slotHeight + PageGapPx;
        }

        // Dibuja los espacios visibles hacia arriba [actual - 1, actual - 2, ...]
        _lastPrevPageFittedHeight = 0;
        var bottomY = -_verticalScrollOffset - PageGapPx;
        for (var prevIdx = current - 1; prevIdx >= 0 && bottomY >= 0; prevIdx--)
        {
            var expectedPrevSize = GetContinuousPageSize(vm, prevIdx, canvasWidth, canvasHeight);
            vm.RequestPageLoadIfNeeded(prevIdx);

            var drawnWidth = expectedPrevSize.Width;
            var drawnHeight = expectedPrevSize.Height;
            widestPageWidth = Math.Max(widestPageWidth, drawnWidth);

            var drawn = vm.TryDrawCachedPage(prevIdx, fitWidthPx, (image, prevBitmap) =>
            {
                var aspect = prevBitmap.Height / (float)Math.Max(1, prevBitmap.Width);
                var actualSize = GetContinuousPageSize(vm, prevIdx, canvasWidth, canvasHeight, aspect);
                drawnWidth = actualSize.Width;
                drawnHeight = actualSize.Height;
                widestPageWidth = Math.Max(widestPageWidth, drawnWidth);

                var prevTopY = bottomY - drawnHeight;
                if (bottomY >= 0 && prevTopY <= canvasHeight)
                {
                    var x = (canvasWidth - drawnWidth) / 2f;
                    var prevDest = new SKRect(x, prevTopY, x + drawnWidth, bottomY);
                    DrawSurfaceBitmapOrImage(
                        canvas,
                        image,
                        prevBitmap,
                        prevDest,
                        paint);
                    DrawOcrHighlight(canvas, prevIdx, prevDest);
                    DrawPdfTextOverlays(canvas, prevIdx, prevDest);
                }
            });

            if (!drawn)
            {
                var prevTopY = bottomY - drawnHeight;
                if (bottomY >= 0 && prevTopY <= canvasHeight)
                {
                    var x = (canvasWidth - drawnWidth) / 2f;
                    DrawPlaceholderCard(canvas, prevIdx, x, prevTopY, drawnWidth, drawnHeight);
                }
            }

            if (prevIdx == current - 1)
            {
                _lastPrevPageFittedHeight = drawnHeight;
            }

            bottomY -= drawnHeight + PageGapPx;
        }

        var boundsLeft = (canvasWidth - widestPageWidth) / 2f;
        _activeContentBounds = new SKRect(boundsLeft, 0f, boundsLeft + widestPageWidth, canvasHeight);
    }

    private static void DrawPlaceholderCard(SKCanvas canvas, int pageIndex, float x, float y, float width, float height)
    {
        var rect = new SKRect(x, y, x + width, y + height);
        canvas.DrawRect(rect, PlaceholderFillPaint);
        canvas.DrawRect(rect, PlaceholderBorderPaint);
        canvas.DrawText(
            $"Página {pageIndex + 1} · Cargando...",
            x + (width / 2f),
            y + (height / 2f),
            SKTextAlign.Center,
            PlaceholderFont,
            PlaceholderTextPaint);
    }

    private static SKRect CalculateFittedRect(
        float bmpWidth,
        float bmpHeight,
        float areaX,
        float areaY,
        float areaWidth,
        float areaHeight,
        PageFitMode fitMode)
    {
        var safeW = Math.Max(1f, bmpWidth);
        var safeH = Math.Max(1f, bmpHeight);
        var scale = fitMode switch
        {
            PageFitMode.FitWidth => areaWidth / safeW,
            PageFitMode.FitHeight => areaHeight / safeH,
            _ => Math.Min(areaWidth / safeW, areaHeight / safeH)
        };

        var drawW = safeW * scale;
        var drawH = safeH * scale;
        var x = areaX + (areaWidth - drawW) / 2f;
        var y = drawH <= areaHeight
            ? areaY + (areaHeight - drawH) / 2f
            : areaY;
        return new SKRect(x, y, x + drawW, y + drawH);
    }

    private SKMatrix BuildTransformMatrix(float canvasWidth, float canvasHeight)
    {
        var scale = SKMatrix.CreateScale(_zoom, _zoom, canvasWidth / 2f, canvasHeight / 2f);
        return SKMatrix.Concat(SKMatrix.CreateTranslation(_panX, _panY), scale);
    }

    private void ApplyZoomAtFocalPoint(float newZoom, float focalXPx, float focalYPx)
    {
        var canvasWidth = CanvasPixelWidth;
        var canvasHeight = CanvasPixelHeight;
        if (canvasWidth <= 0 || canvasHeight <= 0) return;

        var clampedZoom = Math.Clamp(newZoom, MinZoom, MaxZoom);
        if (Math.Abs(clampedZoom - _zoom) < 0.001f) return;

        var cx = canvasWidth / 2f;
        var cy = canvasHeight / 2f;
        var worldX = (focalXPx - cx - _panX) / _zoom + cx;
        var worldY = (focalYPx - cy - _panY) / _zoom + cy;

        _zoom = clampedZoom;
        _panX = focalXPx - cx - (worldX - cx) * _zoom;
        _panY = focalYPx - cy - (worldY - cy) * _zoom;

        ClampPan(canvasWidth, canvasHeight);
        InvalidateCanvasSurface();
        SchedulePdfSelectionMenuReposition();
    }

    private void ApplyPanDelta(float deltaXPx, float deltaYPx)
    {
        var vm = ViewModel;
        if (vm == null) return;

        if (vm.IsContinuousVertical && _zoom <= 1.02f)
        {
            ScrollContinuousVertical(-deltaYPx);
            return;
        }

        if (!CanPanContent())
        {
            return;
        }

        _panX += deltaXPx;
        var prevPanY = _panY;
        _panY += deltaYPx;

        var width = CanvasPixelWidth;
        var height = CanvasPixelHeight;
        if (width > 0 && height > 0)
        {
            var (_, _, minPanY, maxPanY) = GetPanBounds(width, height);
            var unclampedPanY = _panY;
            ClampPan(width, height);

            // En lectura continua con zoom, al tocar el borde superior/inferior el resto del desplazamiento
            // continúa avanzando de arriba a abajo entre páginas.
            if (vm.IsContinuousVertical && (unclampedPanY > maxPanY || unclampedPanY < minPanY))
            {
                var overflowY = unclampedPanY - _panY;
                if (Math.Abs(overflowY) > 0.5f && Math.Abs(prevPanY - _panY) < Math.Abs(deltaYPx))
                {
                    ScrollContinuousVertical(-overflowY / _zoom);
                    return;
                }
            }
        }
        else
        {
            ClampPan();
        }

        InvalidateCanvasSurface();
        SchedulePdfSelectionMenuReposition();
    }

    private void ScrollContinuousVertical(float deltaScrollPx)
    {
        var vm = ViewModel;
        if (vm == null || vm.TotalPages <= 0) return;

        var canvasWidth = CanvasPixelWidth;
        var canvasHeight = CanvasPixelHeight;

        _verticalScrollOffset += deltaScrollPx;

        var targetIndex = vm.CurrentPageIndex;
        var currentSpan = GetContinuousPageHeight(vm, targetIndex, canvasWidth, canvasHeight) + PageGapPx;

        while (_verticalScrollOffset >= currentSpan && targetIndex + 1 < vm.TotalPages)
        {
            _verticalScrollOffset -= currentSpan;
            targetIndex++;
            currentSpan = GetContinuousPageHeight(vm, targetIndex, canvasWidth, canvasHeight) + PageGapPx;
        }

        while (_verticalScrollOffset < 0 && targetIndex > 0)
        {
            targetIndex--;
            var prevSpan = GetContinuousPageHeight(vm, targetIndex, canvasWidth, canvasHeight) + PageGapPx;
            _verticalScrollOffset += prevSpan;
            currentSpan = prevSpan;
        }

        if (targetIndex == 0 && _verticalScrollOffset < 0)
        {
            _verticalScrollOffset = 0;
        }

        if (targetIndex == vm.TotalPages - 1)
        {
            var maxScroll = Math.Max(0f, currentSpan - canvasHeight);
            _verticalScrollOffset = Math.Min(_verticalScrollOffset, maxScroll);
        }

        if (targetIndex != vm.CurrentPageIndex)
        {
            vm.SyncContinuousPage(targetIndex);
        }

        InvalidateCanvasSurface();
        SchedulePdfSelectionMenuReposition();
    }

    private void ResetZoomAndVerticalPosition()
    {
        StopFlingInertia();
        _zoom = 1.0f;
        _panX = 0f;
        _panY = 0f;
        _verticalScrollOffset = 0f;
    }

    private void QueueSmoothVerticalScroll(float deltaScrollPx)
    {
        if (Math.Abs(deltaScrollPx) < 0.5f) return;

        _flingVelocityPxPerSec = 0f;
        _pendingSmoothScrollPx += deltaScrollPx;
        _isActivelyInteracting = true;
        _lastVSyncTickTimestamp = Stopwatch.GetTimestamp();
        StartVSyncLoop();
    }

    private void StartFlingInertia(float velocityPxPerSec)
    {
        StopFlingInertia();
        _flingVelocityPxPerSec = Math.Clamp(velocityPxPerSec, -28000f, 28000f);
        if (Math.Abs(_flingVelocityPxPerSec) < 180f)
        {
            _flingVelocityPxPerSec = 0f;
            return;
        }

        _isActivelyInteracting = true;
        _lastVSyncTickTimestamp = Stopwatch.GetTimestamp();
        StartVSyncLoop();
    }

    private void AdvanceVSyncAnimation()
    {
        if (ViewModel == null || !ViewModel.IsContinuousVertical)
        {
            StopFlingInertia();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var dt = (float)((now - _lastVSyncTickTimestamp) / (double)Stopwatch.Frequency);
        dt = Math.Clamp(dt, 0.001f, 0.05f);
        _lastVSyncTickTimestamp = now;

        if (Math.Abs(_pendingSmoothScrollPx) > 0.5f)
        {
            var ease = 1f - MathF.Exp(-20f * dt);
            var step = _pendingSmoothScrollPx * ease;
            _pendingSmoothScrollPx -= step;
            ScrollContinuousVertical(step);
            if (Math.Abs(_pendingSmoothScrollPx) <= 0.5f)
            {
                if (Math.Abs(_pendingSmoothScrollPx) > 0.01f)
                {
                    ScrollContinuousVertical(_pendingSmoothScrollPx);
                }
                _pendingSmoothScrollPx = 0f;
                StopFlingInertia();
            }
            return;
        }

        if (Math.Abs(_flingVelocityPxPerSec) < 45f)
        {
            StopFlingInertia();
            return;
        }

        var flingStepPx = _flingVelocityPxPerSec * dt;
        ApplyPanDelta(0f, flingStepPx);
        _flingVelocityPxPerSec *= MathF.Exp(-2.6f * dt);
    }

    private void StopFlingInertia()
    {
        StopVSyncLoop();
        _flingVelocityPxPerSec = 0f;
        _pendingSmoothScrollPx = 0f;
        if (_isActivelyInteracting)
        {
            _isActivelyInteracting = false;
            InvalidateCanvasSurface();
        }
    }

    private void RecordPanSample(long timestampTicks, float totalYPx)
    {
        _panSamples[_panSampleWriteIndex] = (timestampTicks, totalYPx);
        _panSampleWriteIndex = (_panSampleWriteIndex + 1) % _panSamples.Length;
        if (_panSampleCount < _panSamples.Length)
        {
            _panSampleCount++;
        }
    }

    private float ComputeVerticalVelocityPxPerSecond(long nowTicks)
    {
        if (_panSampleCount < 2) return 0f;

        var latestIdx = (_panSampleWriteIndex - 1 + _panSamples.Length) % _panSamples.Length;
        var latest = _panSamples[latestIdx];

        // Si el dedo se detuvo más de 100 ms antes de levantarse, no hay inercia residual
        var ageMs = (nowTicks - latest.TimestampTicks) * 1000.0 / Stopwatch.Frequency;
        if (ageMs > 100.0) return 0f;

        var windowTicks = (long)(0.105 * Stopwatch.Frequency);
        var oldestInWindow = latest;

        for (var i = 1; i < _panSampleCount; i++)
        {
            var idx = (_panSampleWriteIndex - 1 - i + _panSamples.Length) % _panSamples.Length;
            var sample = _panSamples[idx];
            if (latest.TimestampTicks - sample.TimestampTicks > windowTicks)
            {
                break;
            }
            oldestInWindow = sample;
        }

        var dtSec = (latest.TimestampTicks - oldestInWindow.TimestampTicks) / (double)Stopwatch.Frequency;
        if (dtSec < 0.008) return 0f;

        return (float)((latest.TotalYPx - oldestInWindow.TotalYPx) / dtSec);
    }

    private (float MinPanX, float MaxPanX, float MinPanY, float MaxPanY) GetPanBounds(float canvasWidth, float canvasHeight)
    {
        var isContinuous = ViewModel?.IsContinuousVertical ?? false;
        var bounds = _activeContentBounds.IsEmpty
            ? new SKRect(0, 0, canvasWidth, canvasHeight)
            : _activeContentBounds;

        var cx = canvasWidth / 2f;
        var cy = canvasHeight / 2f;

        var scaledLeft = cx + (bounds.Left - cx) * _zoom;
        var scaledRight = cx + (bounds.Right - cx) * _zoom;
        var scaledWidth = scaledRight - scaledLeft;

        var minPanX = 0f;
        var maxPanX = 0f;
        if (scaledWidth > canvasWidth + 0.5f)
        {
            minPanX = canvasWidth - scaledRight;
            maxPanX = -scaledLeft;
        }

        var minPanY = 0f;
        var maxPanY = 0f;
        if (isContinuous)
        {
            if (_zoom > 1.001f)
            {
                maxPanY = canvasHeight * (_zoom - 1f) / 2f;
                minPanY = -maxPanY;
            }
        }
        else
        {
            var scaledTop = cy + (bounds.Top - cy) * _zoom;
            var scaledBottom = cy + (bounds.Bottom - cy) * _zoom;
            var scaledHeight = scaledBottom - scaledTop;
            if (scaledHeight > canvasHeight + 0.5f)
            {
                minPanY = canvasHeight - scaledBottom;
                maxPanY = -scaledTop;
            }
        }

        return (minPanX, maxPanX, minPanY, maxPanY);
    }

    private bool CanPanX()
    {
        var width = CanvasPixelWidth;
        var height = CanvasPixelHeight;
        if (width <= 0 || height <= 0) return false;
        var (minX, maxX, _, _) = GetPanBounds(width, height);
        return maxX - minX > 1.0f;
    }

    private bool CanPanY()
    {
        var width = CanvasPixelWidth;
        var height = CanvasPixelHeight;
        if (width <= 0 || height <= 0) return false;
        var (_, _, minY, maxY) = GetPanBounds(width, height);
        return maxY - minY > 1.0f;
    }

    private bool CanPanContent() => _zoom > 1.02f || CanPanX() || CanPanY();

    private void ClampPan()
    {
        var width = CanvasPixelWidth;
        var height = CanvasPixelHeight;
        if (width > 0 && height > 0)
        {
            ClampPan(width, height);
        }
    }

    private void ClampPan(float canvasWidth, float canvasHeight)
    {
        if (_zoom <= 1.001f)
        {
            _zoom = 1.0f;
        }

        var (minPanX, maxPanX, minPanY, maxPanY) = GetPanBounds(canvasWidth, canvasHeight);
        _panX = minPanX <= maxPanX ? Math.Clamp(_panX, minPanX, maxPanX) : 0f;
        _panY = minPanY <= maxPanY ? Math.Clamp(_panY, minPanY, maxPanY) : 0f;
    }

    private float DipToPixelScale()
    {
        if (_readerSurfaceView.Width <= 0 || CanvasPixelWidth <= 0)
        {
            return (float)DeviceDisplay.Current.MainDisplayInfo.Density;
        }

        return (float)(CanvasPixelWidth / _readerSurfaceView.Width);
    }

    private void OnPinchUpdated(object? sender, PinchGestureUpdatedEventArgs e)
    {
        if (ViewModel?.IsReadingLocked == true) return;
        if (e.Status == GestureStatus.Started)
        {
            StopFlingInertia();
            _isActivelyInteracting = true;
            return;
        }

        if (e.Status == GestureStatus.Completed || e.Status == GestureStatus.Canceled)
        {
            _isActivelyInteracting = false;
            InvalidateCanvasSurface();
            return;
        }

        if (e.Status != GestureStatus.Running) return;

        var canvasWidth = CanvasPixelWidth;
        var canvasHeight = CanvasPixelHeight;
        if (canvasWidth <= 0 || canvasHeight <= 0) return;

        _isActivelyInteracting = true;
        var focalX = (float)(e.ScaleOrigin.X * canvasWidth);
        var focalY = (float)(e.ScaleOrigin.Y * canvasHeight);
        ApplyZoomAtFocalPoint(_zoom * (float)e.Scale, focalX, focalY);
    }

    private void OnPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (IsPdfDrawingMode) return;
#if WINDOWS
        if (IsPdfSelectionDragging || HasPendingPdfMouseSelection) return;
#else
        if (IsPdfSelectionDragging) return;
#endif
        var vm = ViewModel;
        if (vm == null || vm.IsReadingLocked) return;

        var scale = DipToPixelScale();

        switch (e.StatusType)
        {
            case GestureStatus.Started:
                StopFlingInertia();
                _lastPanTotalX = 0;
                _lastPanTotalY = 0;
                _swipeAccumulatedX = 0;
                _panSampleCount = 0;
                _panSampleWriteIndex = 0;
                RecordPanSample(Stopwatch.GetTimestamp(), 0f);
                _isActivelyInteracting = _zoom > 1.02f || vm.IsContinuousVertical;
                break;

            case GestureStatus.Running:
                var dx = e.TotalX - _lastPanTotalX;
                var dy = e.TotalY - _lastPanTotalY;
                _lastPanTotalX = e.TotalX;
                _lastPanTotalY = e.TotalY;

                if (CanPanContent() || vm.IsContinuousVertical)
                {
                    // Si solo hay desborde vertical (p. ej. Ajuste al ancho) sin zoom, un gesto horizontal marcado sigue pasando página
                    if (!vm.IsContinuousVertical &&
                        _zoom <= 1.02f &&
                        !CanPanX() &&
                        Math.Abs(e.TotalX) > Math.Abs(e.TotalY) * 1.4 &&
                        Math.Abs(e.TotalX) > 25)
                    {
                        _swipeAccumulatedX += dx;
                    }
                    else
                    {
                        _isActivelyInteracting = true;
                        RecordPanSample(Stopwatch.GetTimestamp(), (float)(e.TotalY * scale));
                        ApplyPanDelta((float)(dx * scale), (float)(dy * scale));
                    }
                }
                else
                {
                    _swipeAccumulatedX += dx;
                }
                break;

            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                if (vm.IsContinuousVertical)
                {
                    var velocityPxPerSec = e.StatusType == GestureStatus.Completed
                        ? ComputeVerticalVelocityPxPerSecond(Stopwatch.GetTimestamp())
                        : 0f;

                    if (Math.Abs(velocityPxPerSec) >= 180f)
                    {
                        StartFlingInertia(velocityPxPerSec);
                    }
                    else
                    {
                        _isActivelyInteracting = false;
                        InvalidateCanvasSurface();
                    }
                }
                else if (CanPanContent())
                {
                    _isActivelyInteracting = false;
                    if (_zoom <= 1.02f && !CanPanX() && Math.Abs(_swipeAccumulatedX) > 65)
                    {
                        ResetZoomAndVerticalPosition();
                        var swipeLeft = _swipeAccumulatedX < 0;
                        var command = swipeLeft ? vm.GoNextVisualCommand : vm.GoPreviousVisualCommand;
                        _ = command.ExecuteAsync(null);
                    }
                    else
                    {
                        InvalidateCanvasSurface();
                    }
                }
                else
                {
                    _isActivelyInteracting = false;
                    if (Math.Abs(_swipeAccumulatedX) > 65)
                    {
                        ResetZoomAndVerticalPosition();
                        var swipeLeft = _swipeAccumulatedX < 0;
                        var command = swipeLeft ? vm.GoNextVisualCommand : vm.GoPreviousVisualCommand;
                        _ = command.ExecuteAsync(null);
                    }
                }
                _swipeAccumulatedX = 0;
                break;
        }
    }

    private bool TryScrollContinuousEdgeTap(double tapYDips, float canvasHeight)
    {
        if (_readerSurfaceView.Height <= 0 || canvasHeight <= 0) return false;

        var normalizedY = tapYDips / _readerSurfaceView.Height;
        var scrollStepPx = Math.Max(220f, canvasHeight * 0.70f);
        if (normalizedY < 0.22)
        {
            QueueSmoothVerticalScroll(-scrollStepPx);
            return true;
        }

        if (normalizedY > 0.78)
        {
            QueueSmoothVerticalScroll(scrollStepPx);
            return true;
        }

        return false;
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (IsPdfDrawingMode || IsPdfSelectionDragging) return;
        var vm = ViewModel;
        if (vm?.IsReadingLocked == true) return;
        var canvasWidth = CanvasPixelWidth;
        var canvasHeight = CanvasPixelHeight;
        if (vm == null || canvasWidth <= 0 || canvasHeight <= 0 || _readerSurfaceView.Width <= 0) return;

        var pos = e.GetPosition(_readerSurfaceView);
        if (pos.HasValue)
        {
            var normalizedX = pos.Value.X / _readerSurfaceView.Width;
            // Los extremos izquierdo y derecho están reservados para navegación rápida, nunca para zoom
            if (normalizedX < 0.25 || normalizedX > 0.75)
            {
                if (!vm.IsContinuousVertical)
                {
                    ResetZoomAndVerticalPosition();
                    var cmd = normalizedX < 0.25 ? vm.GoPreviousVisualCommand : vm.GoNextVisualCommand;
                    _ = cmd.ExecuteAsync(null);
                }
                else
                {
                    TryScrollContinuousEdgeTap(pos.Value.Y, canvasHeight);
                }
                return;
            }
        }

        var scale = DipToPixelScale();
        var focalX = pos.HasValue ? (float)(pos.Value.X * scale) : canvasWidth / 2f;
        var focalY = pos.HasValue ? (float)(pos.Value.Y * scale) : canvasHeight / 2f;

        var targetZoom = _zoom > 1.15f ? MinZoom : DoubleTapZoom;
        ApplyZoomAtFocalPoint(targetZoom, focalX, focalY);
    }

    private void OnSingleTapped(object? sender, TappedEventArgs e)
    {
        if (IsPdfDrawingMode || IsPdfSelectionDragging || WasPdfSelectionJustFinished()) return;
        if (HasPdfSelection || HasActivePdfHighlightEdit)
        {
            ClearPdfSelection();
            return;
        }
        var vm = ViewModel;
        if (vm == null || vm.IsReadingLocked || _readerSurfaceView.Width <= 0) return;

        StopFlingInertia();

        var pos = e.GetPosition(_readerSurfaceView);
        if (!pos.HasValue)
        {
            vm.ToggleHudCommand.Execute(null);
            return;
        }

        if (TryOpenPdfHighlightAtDip(pos.Value.X, pos.Value.Y))
        {
            return;
        }

        if (TryActivatePdfLinkAtDip(pos.Value.X, pos.Value.Y))
        {
            return;
        }

        if (vm.IsContinuousVertical)
        {
            if (!TryScrollContinuousEdgeTap(pos.Value.Y, CanvasPixelHeight))
            {
                vm.ToggleHudCommand.Execute(null);
            }
            return;
        }

        var normalizedX = pos.Value.X / _readerSurfaceView.Width;
        if (normalizedX < 0.25)
        {
            ResetZoomAndVerticalPosition();
            _ = vm.GoPreviousVisualCommand.ExecuteAsync(null);
        }
        else if (normalizedX > 0.75)
        {
            ResetZoomAndVerticalPosition();
            _ = vm.GoNextVisualCommand.ExecuteAsync(null);
        }
        else
        {
            vm.ToggleHudCommand.Execute(null);
        }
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
