using System.Diagnostics;
using NebulaReader.Services;
using SkiaSharp;

namespace NebulaReader.Views;

/// <summary>
/// Gestos táctiles y de ratón, zoom focal, desplazamiento, inercia VSync y límites de encuadre.
/// </summary>
public partial class ReaderPage
{
    private const float MinZoom = 1.0f;
    private const float MaxZoom = 5.0f;
    private const float DoubleTapZoom = 2.25f;

    private float _zoom = 1.0f;
    private float _panX;
    private float _panY;
    private float _verticalScrollOffset;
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

    private static readonly (string Label, float SpeedDpPerSec)[] AutoScrollPresets =
    [
        ("0.5×", 42f),
        ("1.0×", 85f),
        ("1.5×", 135f),
        ("2.0×", 200f),
        ("3.0×", 300f)
    ];
    private bool _isAutoScrollPillVisible;
    private bool _isAutoScrollRunning;
    private int _autoScrollPresetIndex = 1;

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

    private bool ScrollContinuousVertical(float deltaScrollPx)
    {
        var vm = ViewModel;
        if (vm == null || vm.TotalPages <= 0) return true;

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

        var reachedEnd = false;
        if (targetIndex == vm.TotalPages - 1)
        {
            var maxScroll = Math.Max(0f, currentSpan - canvasHeight);
            if (_verticalScrollOffset >= maxScroll)
            {
                _verticalScrollOffset = maxScroll;
                reachedEnd = deltaScrollPx > 0;
            }
        }

        if (targetIndex != vm.CurrentPageIndex)
        {
            vm.SyncContinuousPage(targetIndex);
        }

        InvalidateCanvasSurface();
        SchedulePdfSelectionMenuReposition();
        return reachedEnd;
    }

    private void ToggleAutoScrollFromUi()
    {
        if (ViewModel is not { IsContinuousVertical: true })
        {
            StopAutoScroll();
            return;
        }

        if (!_isAutoScrollPillVisible)
        {
            _isAutoScrollPillVisible = true;
            StartAutoScroll();
        }
        else if (_isAutoScrollRunning)
        {
            PauseAutoScroll();
        }
        else
        {
            StartAutoScroll();
        }
    }

    private void StartAutoScroll()
    {
        if (ViewModel is not { IsContinuousVertical: true, TotalPages: > 0 })
        {
            StopAutoScroll();
            return;
        }

        _flingVelocityPxPerSec = 0f;
        _pendingSmoothScrollPx = 0f;
        _isAutoScrollPillVisible = true;
        _isAutoScrollRunning = true;
        _isActivelyInteracting = false;
        _lastVSyncTickTimestamp = Stopwatch.GetTimestamp();
        StartVSyncLoop();
        SyncAutoScrollUi();
    }

    private void PauseAutoScroll()
    {
        if (!_isAutoScrollRunning) return;
        _isAutoScrollRunning = false;
        if (Math.Abs(_flingVelocityPxPerSec) < 1f && Math.Abs(_pendingSmoothScrollPx) < 0.5f)
        {
            StopVSyncLoop();
        }
        SyncAutoScrollUi();
    }

    private void StopAutoScroll()
    {
        var wasActive = _isAutoScrollRunning || _isAutoScrollPillVisible;
        _isAutoScrollRunning = false;
        _isAutoScrollPillVisible = false;
        if (wasActive && Math.Abs(_flingVelocityPxPerSec) < 1f && Math.Abs(_pendingSmoothScrollPx) < 0.5f)
        {
            StopVSyncLoop();
        }
        SyncAutoScrollUi();
    }

    private void StepAutoScrollSpeed(int delta)
    {
        _autoScrollPresetIndex = Math.Clamp(_autoScrollPresetIndex + delta, 0, AutoScrollPresets.Length - 1);
        SyncAutoScrollUi();
    }

    private void SyncAutoScrollUi()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (AppLifetime.IsShuttingDown || AutoScrollPill is null) return;
            var canShow = _isAutoScrollPillVisible && ViewModel?.IsContinuousVertical == true;
            AutoScrollPill.IsVisible = canShow;
            UpdateAutoScrollPillPosition();
            AutoScrollSpeedLabel.Text = AutoScrollPresets[_autoScrollPresetIndex].Label;
            AutoScrollPlayPauseButton.Text = _isAutoScrollRunning ? "Pausar" : "Reanudar";
            AutoScrollSlowerButton.IsEnabled = _autoScrollPresetIndex > 0;
            AutoScrollFasterButton.IsEnabled = _autoScrollPresetIndex < AutoScrollPresets.Length - 1;
        });
    }

    private void UpdateAutoScrollPillPosition()
    {
        if (AutoScrollPill is null) return;
        double safeBottom = 0;
#if ANDROID
        safeBottom = _safeInsets.Bottom;
#endif
        var hudVisible = ViewModel?.IsHudVisible == true;
        var bottomOffset = hudVisible
            ? (BottomHudBar.Height > 40 ? BottomHudBar.Height + 22 : 196) + safeBottom
            : 20 + safeBottom;
        AutoScrollPill.Margin = new Thickness(12, 0, 12, bottomOffset);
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

        PauseAutoScroll();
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
            StopAutoScroll();
            StopFlingInertia();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var dt = (float)((now - _lastVSyncTickTimestamp) / (double)Stopwatch.Frequency);
        dt = Math.Clamp(dt, 0.001f, 0.05f);
        _lastVSyncTickTimestamp = now;

        if (_isAutoScrollRunning)
        {
            var speedDp = AutoScrollPresets[_autoScrollPresetIndex].SpeedDpPerSec;
            var stepPx = speedDp * DipToPixelScale() * dt;
            if (ScrollContinuousVertical(stepPx))
            {
                PauseAutoScroll();
            }
            return;
        }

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
        if (!_isAutoScrollRunning)
        {
            StopVSyncLoop();
        }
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
            PauseAutoScroll();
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
                PauseAutoScroll();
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

        PauseAutoScroll();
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
}
