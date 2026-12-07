using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;
using CompositionTarget = Microsoft.UI.Xaml.Media.CompositionTarget;

namespace NebulaReader.Views;

public partial class ReaderPage
{
    private const VirtualKey VolumeDownVirtualKey = (VirtualKey)0xAE;
    private const VirtualKey VolumeUpVirtualKey = (VirtualKey)0xAF;
    private const uint WmAppCommand = 0x0319;
    private const int AppCommandVolumeDown = 9;
    private const int AppCommandVolumeUp = 10;
    private const nuint VolumeSubclassId = 0x4E52564F;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    private bool _isPointerDragging;
    private bool _pdfPointerSelecting;
    private int _pdfPendingMouseWord = -1;
    private bool HasPendingPdfMouseSelection => _pdfPendingMouseWord >= 0 || _pdfPointerSelecting;
    private Windows.Foundation.Point _pdfPendingMouseDownDip;
    private Windows.Foundation.Point _lastDragDip;
    private UIElement? _attachedNativeElement;
    private UIElement? _attachedWindowRoot;
    private IntPtr _subclassedHwnd;
    private SubclassProc? _windowSubclassProc;
    private long _lastVolumePreviewKeyTimestamp;
    private bool _vsyncRunning;

    private partial void AttachPlatformInput(View surfaceView)
    {
        if (surfaceView.Handler?.PlatformView is UIElement nativeElement && !ReferenceEquals(_attachedNativeElement, nativeElement))
        {
            _attachedNativeElement = nativeElement;
            nativeElement.PointerWheelChanged += OnNativePointerWheelChanged;
            nativeElement.PointerPressed += OnNativePointerPressed;
            nativeElement.PointerMoved += OnNativePointerMoved;
            nativeElement.PointerReleased += OnNativePointerReleased;
            nativeElement.PointerCanceled += OnNativePointerReleased;
            nativeElement.PointerCaptureLost += OnNativePointerReleased;
        }

        var nativeWindow = GetNativeWindow();
        if (nativeWindow?.Content is UIElement rootElement && !ReferenceEquals(_attachedWindowRoot, rootElement))
        {
            _attachedWindowRoot = rootElement;
            rootElement.PreviewKeyDown += OnWindowPreviewKeyDown;
        }

        if (nativeWindow != null)
        {
            var hwnd = WindowNative.GetWindowHandle(nativeWindow);
            if (hwnd != IntPtr.Zero && _subclassedHwnd != hwnd)
            {
                DetachWindowSubclass();
                _windowSubclassProc ??= OnWindowSubclassProc;
                if (SetWindowSubclass(hwnd, _windowSubclassProc, VolumeSubclassId, 0))
                {
                    _subclassedHwnd = hwnd;
                }
            }
        }
    }

    private partial void DetachPlatformInput()
    {
        StopVSyncLoop();
        DetachWindowSubclass();

        if (_attachedNativeElement != null)
        {
            _attachedNativeElement.PointerWheelChanged -= OnNativePointerWheelChanged;
            _attachedNativeElement.PointerPressed -= OnNativePointerPressed;
            _attachedNativeElement.PointerMoved -= OnNativePointerMoved;
            _attachedNativeElement.PointerReleased -= OnNativePointerReleased;
            _attachedNativeElement.PointerCanceled -= OnNativePointerReleased;
            _attachedNativeElement.PointerCaptureLost -= OnNativePointerReleased;
            _attachedNativeElement = null;
        }

        if (_attachedWindowRoot != null)
        {
            _attachedWindowRoot.PreviewKeyDown -= OnWindowPreviewKeyDown;
            _attachedWindowRoot = null;
        }
    }

    private void DetachWindowSubclass()
    {
        if (_subclassedHwnd != IntPtr.Zero && _windowSubclassProc != null)
        {
            RemoveWindowSubclass(_subclassedHwnd, _windowSubclassProc, VolumeSubclassId);
            _subclassedHwnd = IntPtr.Zero;
        }
    }

    private IntPtr OnWindowSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (uMsg == WmAppCommand && ReferenceEquals(ActiveInstance, this))
        {
            var command = (int)(((long)lParam >> 16) & 0x0FFF);
            if (command is AppCommandVolumeUp or AppCommandVolumeDown && CanHandleVolumePageNavigation)
            {
                TryHandleVolumeKeyFromWindows(command == AppCommandVolumeUp, fromAppCommand: true);
                return (IntPtr)1;
            }
        }

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private bool TryHandleVolumeKeyFromWindows(bool isVolumeUp, bool fromAppCommand = false)
    {
        var now = Stopwatch.GetTimestamp();
        if (fromAppCommand)
        {
            var elapsedMs = (now - _lastVolumePreviewKeyTimestamp) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs >= 0 && elapsedMs < 65.0)
            {
                return true;
            }
        }

        if (!TryHandleVolumePageNavigation(isVolumeUp))
        {
            return false;
        }

        if (!fromAppCommand)
        {
            _lastVolumePreviewKeyTimestamp = now;
        }

        return true;
    }

    private partial void StartVSyncLoop()
    {
        if (_vsyncRunning) return;
        _vsyncRunning = true;
        CompositionTarget.Rendering += OnWindowsCompositionRendering;
    }

    private partial void StopVSyncLoop()
    {
        if (!_vsyncRunning) return;
        _vsyncRunning = false;
        CompositionTarget.Rendering -= OnWindowsCompositionRendering;
    }

    private void OnWindowsCompositionRendering(object? sender, object e)
    {
        if (!_vsyncRunning) return;
        AdvanceVSyncAnimation();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (NebulaDialog.HasActive)
        {
            if (e.Key == VirtualKey.Escape && NebulaDialog.TryDismissActive())
                e.Handled = true;
            return;
        }
        var vm = ViewModel;
        if (vm == null) return;
        if (e.Key is VolumeUpVirtualKey or VolumeDownVirtualKey
            || e.OriginalKey is VolumeUpVirtualKey or VolumeDownVirtualKey)
        {
            var isVolumeUp = e.Key == VolumeUpVirtualKey || e.OriginalKey == VolumeUpVirtualKey;
            if (TryHandleVolumeKeyFromWindows(isVolumeUp))
            {
                e.Handled = true;
                return;
            }
        }
        if (vm.IsReadingLocked)
        {
            e.Handled = true;
            return;
        }
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(CoreVirtualKeyStates.Down);

        if (ctrl && e.Key == VirtualKey.F && TryHandlePdfSelectionKey(PdfSelectionKeyAction.Search, false))
        {
            e.Handled = true;
            return;
        }
        if (IsPdfAuxiliaryPanelOpen)
        {
            if (e.Key == VirtualKey.Escape)
            {
                OnBackButtonPressed();
                e.Handled = true;
            }
            return;
        }
        if (IsPdfDrawingMode)
        {
            if (e.Key == VirtualKey.Escape)
            {
                ExitPdfDrawingMode();
                e.Handled = true;
                return;
            }
            if (ctrl && e.Key == VirtualKey.Z)
            {
                if (shift ? RedoPdfDrawing() : UndoPdfDrawing())
                {
                    e.Handled = true;
                    return;
                }
            }
            if (ctrl && e.Key == VirtualKey.Y && RedoPdfDrawing())
            {
                e.Handled = true;
                return;
            }
        }
        if (HasPdfSelection || HasActivePdfHighlightEdit)
        {
            if (ctrl && e.Key == VirtualKey.C && TryHandlePdfSelectionKey(PdfSelectionKeyAction.Copy, false))
            {
                e.Handled = true;
                return;
            }
            if (e.Key == VirtualKey.Escape)
            {
                ClearPdfSelection();
                e.Handled = true;
                return;
            }
            var keyAction = e.Key switch
            {
                VirtualKey.Left => PdfSelectionKeyAction.Left,
                VirtualKey.Right => PdfSelectionKeyAction.Right,
                VirtualKey.Up when shift => PdfSelectionKeyAction.Up,
                VirtualKey.Down when shift => PdfSelectionKeyAction.Down,
                _ => (PdfSelectionKeyAction?)null
            };
            if (keyAction is { } action && TryHandlePdfSelectionKey(action, shift))
            {
                e.Handled = true;
                return;
            }
        }
        if (vm.IsReadingOptionsVisible)
        {
            if (e.Key == VirtualKey.Escape)
            {
                vm.CloseReadingOptionsCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        if (vm.IsNavigationOverlayVisible)
        {
            if (e.Key == VirtualKey.Escape)
            {
                vm.CloseNavigationOverlayCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Left:
                ResetZoomAndVerticalPosition();
                _ = vm.GoPreviousVisualCommand.ExecuteAsync(null);
                e.Handled = true;
                break;

            case VirtualKey.Right:
                ResetZoomAndVerticalPosition();
                _ = vm.GoNextVisualCommand.ExecuteAsync(null);
                e.Handled = true;
                break;

            case VirtualKey.PageUp:
                ResetZoomAndVerticalPosition();
                _ = vm.PreviousPageCommand.ExecuteAsync(null);
                e.Handled = true;
                break;

            case VirtualKey.PageDown:
                ResetZoomAndVerticalPosition();
                _ = vm.NextPageCommand.ExecuteAsync(null);
                e.Handled = true;
                break;

            case VirtualKey.Down:
                if (vm.IsContinuousVertical)
                {
                    var stepPx = Math.Max(140f, CanvasPixelHeight * 0.16f);
                    QueueSmoothVerticalScroll(stepPx);
                    e.Handled = true;
                }
                else if (CanPanY())
                {
                    var stepPx = Math.Max(120f, CanvasPixelHeight * 0.16f);
                    ApplyPanDelta(0f, -stepPx);
                    e.Handled = true;
                }
                break;

            case VirtualKey.Up:
                if (vm.IsContinuousVertical)
                {
                    var stepPx = Math.Max(140f, CanvasPixelHeight * 0.16f);
                    QueueSmoothVerticalScroll(-stepPx);
                    e.Handled = true;
                }
                else if (CanPanY())
                {
                    var stepPx = Math.Max(120f, CanvasPixelHeight * 0.16f);
                    ApplyPanDelta(0f, stepPx);
                    e.Handled = true;
                }
                break;

            case VirtualKey.Space:
                if (vm.IsContinuousVertical)
                {
                    var stepPx = Math.Max(260f, CanvasPixelHeight * 0.72f);
                    QueueSmoothVerticalScroll(stepPx);
                    e.Handled = true;
                }
                break;

            case VirtualKey.F11:
                vm.ToggleFullScreenCommand.Execute(null);
                e.Handled = true;
                break;

            case VirtualKey.Escape:
                if (vm.IsFullScreen)
                {
                    vm.ToggleFullScreenCommand.Execute(null);
                }
                else
                {
                    _ = vm.CloseReaderCommand.ExecuteAsync(null);
                }
                e.Handled = true;
                break;
        }
    }

    private Microsoft.UI.Xaml.Window? GetNativeWindow()
    {
        return (this.Window?.Handler?.PlatformView ?? Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView) as Microsoft.UI.Xaml.Window;
    }

    private void OnNativePointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (ViewModel?.IsReadingLocked == true)
        {
            e.Handled = true;
            return;
        }
        if (sender is not UIElement element) return;

        var point = e.GetCurrentPoint(element);
        var wheelDelta = point.Properties.MouseWheelDelta;
        if (wheelDelta == 0) return;

        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        var isCtrlPressed = ctrlState.HasFlag(CoreVirtualKeyStates.Down);
        var pixelScale = DipToPixelScale();

        if (isCtrlPressed)
        {
            var factor = wheelDelta > 0 ? 1.15f : 1f / 1.15f;
            var focalX = (float)(point.Position.X * pixelScale);
            var focalY = (float)(point.Position.Y * pixelScale);
            ApplyZoomAtFocalPoint(_zoom * factor, focalX, focalY);
            e.Handled = true;
            return;
        }

        var vm = ViewModel;
        if (vm == null) return;

        if (vm.IsContinuousVertical && _zoom <= 1.02f)
        {
            var stepScrollPx = (wheelDelta > 0 ? -115f : 115f) * pixelScale;
            QueueSmoothVerticalScroll(stepScrollPx);
            e.Handled = true;
        }
        else if (_zoom > 1.02f || CanPanY())
        {
            var stepPx = (wheelDelta > 0 ? 115f : -115f) * pixelScale;
            ApplyPanDelta(0f, stepPx);
            e.Handled = true;
        }
        else
        {
            ResetZoomAndVerticalPosition();
            var cmd = wheelDelta < 0 ? vm.NextPageCommand : vm.PreviousPageCommand;
            _ = cmd.ExecuteAsync(null);
            e.Handled = true;
        }
    }

    private void OnNativePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (ViewModel?.IsReadingLocked == true) return;
        if (sender is not UIElement element) return;

        var point = e.GetCurrentPoint(element);
        if (IsPdfDrawingMode)
        {
            var isPrimary = point.Properties.IsLeftButtonPressed ||
                point.PointerDeviceType is PointerDeviceType.Pen or PointerDeviceType.Touch;
            if (!isPrimary) return;
            var scale = DipToPixelScale();
            if (BeginPdfDrawingStroke((float)(point.Position.X * scale), (float)(point.Position.Y * scale),
                    forceEraser: point.Properties.IsEraser))
            {
                element.CapturePointer(e.Pointer);
                e.Handled = true;
            }
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;
        _pdfPendingMouseWord = -1;

        if (CanDirectlySelectPdfText())
        {
            var scale = DipToPixelScale();
            var px = (float)(point.Position.X * scale);
            var py = (float)(point.Position.Y * scale);

            if (HasPdfSelection)
            {
                var handle = HitTestPdfSelectionHandle(px, py);
                if (handle != Services.PdfSelectionHandle.None)
                {
                    BeginPdfHandleDrag(handle);
                    _pdfPointerSelecting = true;
                    element.CapturePointer(e.Pointer);
                    e.Handled = true;
                    return;
                }
                var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                    .HasFlag(CoreVirtualKeyStates.Down);
                if (shift && ExtendPdfSelectionAt(px, py))
                {
                    _pdfPointerSelecting = true;
                    element.CapturePointer(e.Pointer);
                    e.Handled = true;
                    return;
                }
            }

            var hitWord = TryHitPdfWordAt(px, py, maxDipDistance: 12);
            if (hitWord >= 0)
            {
                _pdfPendingMouseWord = hitWord;
                _pdfPendingMouseDownDip = point.Position;
                return;
            }
        }

        if (!CanPanContent() && !(ViewModel?.IsContinuousVertical ?? false))
        {
            return;
        }

        StopFlingInertia();
        _isActivelyInteracting = true;
        _isPointerDragging = true;
        _lastDragDip = point.Position;
        element.CapturePointer(e.Pointer);
    }

    private void OnNativePointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (ViewModel?.IsReadingLocked == true) return;
        if (IsPdfStrokeInProgress && sender is UIElement drawElement)
        {
            var scale = DipToPixelScale();
            var intermediates = e.GetIntermediatePoints(drawElement);
            for (var i = intermediates.Count - 1; i >= 0; i--)
            {
                var pt = intermediates[i].Position;
                MovePdfDrawingStroke((float)(pt.X * scale), (float)(pt.Y * scale), invalidate: false);
            }
            e.Handled = true;
            return;
        }
        if (_pdfPointerSelecting && sender is UIElement pdfElement)
        {
            var pdfPoint = e.GetCurrentPoint(pdfElement);
            var scale = DipToPixelScale();
            ExtendPdfSelectionAt((float)(pdfPoint.Position.X * scale), (float)(pdfPoint.Position.Y * scale));
            e.Handled = true;
            return;
        }
        if (_pdfPendingMouseWord >= 0 && sender is UIElement pendingElement)
        {
            var pt = e.GetCurrentPoint(pendingElement);
            if (!pt.Properties.IsLeftButtonPressed)
            {
                _pdfPendingMouseWord = -1;
            }
            else
            {
                var dragDx = pt.Position.X - _pdfPendingMouseDownDip.X;
                var dragDy = pt.Position.Y - _pdfPendingMouseDownDip.Y;
                if (dragDx * dragDx + dragDy * dragDy >= 25.0)
                {
                    var anchor = _pdfPendingMouseWord;
                    _pdfPendingMouseWord = -1;
                    _pdfPointerSelecting = true;
                    BeginDirectPdfSelectionAtWord(anchor, fromTouch: false);
                    var scale = DipToPixelScale();
                    ExtendPdfSelectionAt((float)(pt.Position.X * scale), (float)(pt.Position.Y * scale));
                    pendingElement.CapturePointer(e.Pointer);
                    e.Handled = true;
                    return;
                }
            }
        }
        if (!_isPointerDragging || sender is not UIElement element) return;

        var point = e.GetCurrentPoint(element);
        var dx = point.Position.X - _lastDragDip.X;
        var dy = point.Position.Y - _lastDragDip.Y;
        _lastDragDip = point.Position;

        var pixelScale = DipToPixelScale();
        ApplyPanDelta((float)(dx * pixelScale), (float)(dy * pixelScale));
        e.Handled = true;
    }

    private void OnNativePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _pdfPendingMouseWord = -1;
        if (IsPdfStrokeInProgress)
        {
            if (sender is UIElement drawElement) drawElement.ReleasePointerCapture(e.Pointer);
            EndPdfDrawingStroke();
            e.Handled = true;
            return;
        }
        if (_pdfPointerSelecting)
        {
            _pdfPointerSelecting = false;
            if (sender is UIElement pdfElement) pdfElement.ReleasePointerCapture(e.Pointer);
            FinishPdfSelectionDrag();
            e.Handled = true;
            return;
        }
        if (!_isPointerDragging) return;

        _isPointerDragging = false;
        _isActivelyInteracting = false;
        if (sender is UIElement element)
        {
            element.ReleasePointerCapture(e.Pointer);
        }
        InvalidateCanvasSurface();
    }
}
