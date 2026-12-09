using AndroidChoreographer = Android.Views.Choreographer;

namespace NebulaReader.Views;

public partial class ReaderPage
{
    private const int AndroidLongPressDelayMs = 380;
    private Android.Views.View? _pdfTouchView;
    private bool _pdfTouchSelecting;
    private CancellationTokenSource? _pdfLongPressCts;
    private float _pdfLongPressDownX;
    private float _pdfLongPressDownY;
    private ChoreographerFrameCallback? _vsyncCallback;
    private bool _vsyncRunning;

    private partial void AttachPlatformInput(View surfaceView)
    {
        if (surfaceView.Handler?.PlatformView is Android.Views.View native &&
            !ReferenceEquals(_pdfTouchView, native))
        {
            _pdfTouchView = native;
            native.Touch += OnPdfNativeTouch;
        }
    }

    private void OnPdfNativeTouch(object? sender, Android.Views.View.TouchEventArgs e)
    {
        if (e.Event == null || ViewModel?.IsReadingLocked == true) return;
        var motion = e.Event;
        if (motion.ActionMasked == Android.Views.MotionEventActions.Down)
        {
            PauseAutoScroll();
        }
        if (IsPdfDrawingMode)
        {
            if (motion.PointerCount <= 0) return;
            if (motion.PointerCount > 1)
            {
                if (IsPdfStrokeInProgress)
                {
                    // Cancel tiny pinch-start dots, but preserve real strokes on accidental palm brush.
                    EndPdfDrawingStroke(cancel: ActivePdfStrokePointCount < 12);
                    _pdfTouchView?.Parent?.RequestDisallowInterceptTouchEvent(false);
                }
                return;
            }
            var drawX = motion.GetX();
            var drawY = motion.GetY();
            var isStylusEraser = motion.GetToolType(0) == Android.Views.MotionEventToolType.Eraser;
            switch (motion.ActionMasked)
            {
                case Android.Views.MotionEventActions.Down:
                    if (BeginPdfDrawingStroke(drawX, drawY, forceEraser: isStylusEraser))
                    {
                        _pdfTouchView?.Parent?.RequestDisallowInterceptTouchEvent(true);
                        e.Handled = true;
                    }
                    break;
                case Android.Views.MotionEventActions.Move:
                    if (IsPdfStrokeInProgress)
                    {
                        var changed = false;
                        for (var h = 0; h < motion.HistorySize; h++)
                        {
                            if (MovePdfDrawingStroke(motion.GetHistoricalX(0, h), motion.GetHistoricalY(0, h), invalidate: false))
                                changed = true;
                        }
                        if (MovePdfDrawingStroke(drawX, drawY, invalidate: false))
                            changed = true;
                        if (changed)
                            InvalidateCanvasSurface();
                        e.Handled = true;
                    }
                    break;
                case Android.Views.MotionEventActions.Up:
                case Android.Views.MotionEventActions.Cancel:
                    if (IsPdfStrokeInProgress)
                    {
                        EndPdfDrawingStroke(cancel: motion.ActionMasked == Android.Views.MotionEventActions.Cancel);
                        _pdfTouchView?.Parent?.RequestDisallowInterceptTouchEvent(false);
                        e.Handled = true;
                    }
                    break;
            }
            return;
        }
        if (motion.PointerCount > 1)
        {
            CancelAndroidLongPress();
            if (_pdfTouchSelecting)
            {
                _pdfTouchSelecting = false;
                _pdfTouchView?.Parent?.RequestDisallowInterceptTouchEvent(false);
                FinishPdfSelectionDrag();
            }
            return;
        }

        var x = motion.GetX();
        var y = motion.GetY();

        switch (motion.ActionMasked)
        {
            case Android.Views.MotionEventActions.Down:
                CancelAndroidLongPress();
                if (!CanDirectlySelectPdfText()) return;

                if (HasPdfSelection)
                {
                    var handle = HitTestPdfSelectionHandle(x, y);
                    if (handle != Services.PdfSelectionHandle.None)
                    {
                        _pdfTouchSelecting = true;
                        BeginPdfHandleDrag(handle);
                        _pdfTouchView?.Parent?.RequestDisallowInterceptTouchEvent(true);
                        e.Handled = true;
                        return;
                    }
                }

                var hitWord = TryHitPdfWordAt(x, y, maxDipDistance: 18);
                if (hitWord >= 0)
                {
                    _pdfLongPressDownX = x;
                    _pdfLongPressDownY = y;
                    StartAndroidLongPress(hitWord);
                }
                break;

            case Android.Views.MotionEventActions.Move:
                if (_pdfTouchSelecting)
                {
                    ExtendPdfSelectionAt(x, y);
                    e.Handled = true;
                    return;
                }
                if (_pdfLongPressCts != null)
                {
                    var slopPx = 14f * DipToPixelScale();
                    var dx = x - _pdfLongPressDownX;
                    var dy = y - _pdfLongPressDownY;
                    if (dx * dx + dy * dy > slopPx * slopPx)
                        CancelAndroidLongPress();
                }
                break;

            case Android.Views.MotionEventActions.Up:
            case Android.Views.MotionEventActions.Cancel:
                CancelAndroidLongPress();
                if (_pdfTouchSelecting)
                {
                    _pdfTouchSelecting = false;
                    _pdfTouchView?.Parent?.RequestDisallowInterceptTouchEvent(false);
                    FinishPdfSelectionDrag();
                    e.Handled = true;
                }
                break;
        }
    }

    private void StartAndroidLongPress(int wordIndex)
    {
        CancelAndroidLongPress();
        var cts = new CancellationTokenSource();
        _pdfLongPressCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(AndroidLongPressDelayMs, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (token.IsCancellationRequested || !ReferenceEquals(_pdfLongPressCts, cts) ||
                        !CanDirectlySelectPdfText())
                        return;
                    _pdfLongPressCts = null;
                    cts.Dispose();
                    _pdfTouchSelecting = true;
                    _pdfTouchView?.Parent?.RequestDisallowInterceptTouchEvent(true);
                    BeginDirectPdfSelectionAtWord(wordIndex, fromTouch: true);
                });
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    private void CancelAndroidLongPress()
    {
        var cts = _pdfLongPressCts;
        _pdfLongPressCts = null;
        if (cts == null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        cts.Dispose();
    }

    private partial void DetachPlatformInput()
    {
        StopVSyncLoop();
        CancelAndroidLongPress();
        if (_pdfTouchView != null) _pdfTouchView.Touch -= OnPdfNativeTouch;
        _pdfTouchView = null;
        _pdfTouchSelecting = false;
    }

    private partial void StartVSyncLoop()
    {
        if (_vsyncRunning) return;

        _vsyncRunning = true;
        _vsyncCallback ??= new ChoreographerFrameCallback(OnAndroidVSyncFrame);
        AndroidChoreographer.Instance?.PostFrameCallback(_vsyncCallback);
    }

    private partial void StopVSyncLoop()
    {
        if (!_vsyncRunning) return;

        _vsyncRunning = false;
        if (_vsyncCallback != null)
        {
            AndroidChoreographer.Instance?.RemoveFrameCallback(_vsyncCallback);
        }
    }

    private void OnAndroidVSyncFrame(long frameTimeNanos)
    {
        if (!_vsyncRunning) return;

        AdvanceVSyncAnimation();

        if (_vsyncRunning && _vsyncCallback != null)
        {
            AndroidChoreographer.Instance?.PostFrameCallback(_vsyncCallback);
        }
    }

    private sealed class ChoreographerFrameCallback(Action<long> callback)
        : Java.Lang.Object, AndroidChoreographer.IFrameCallback
    {
        public void DoFrame(long frameTimeNanos) => callback(frameTimeNanos);
    }
}
