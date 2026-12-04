using AndroidChoreographer = Android.Views.Choreographer;

namespace NebulaReader.Views;

public partial class ReaderPage
{
    private Android.Views.View? _pdfTouchView;
    private bool _pdfTouchSelecting;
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
        if (!_pdfSelectionMode || e.Event == null || ViewModel?.IsReadingLocked == true) return;
        var motion = e.Event;
        if (motion.PointerCount > 1) { _pdfTouchSelecting = false; return; }
        switch (motion.ActionMasked)
        {
            case Android.Views.MotionEventActions.Down:
                _pdfTouchSelecting = SelectPdfWordAt(motion.GetX(), motion.GetY(), false);
                e.Handled = _pdfTouchSelecting;
                break;
            case Android.Views.MotionEventActions.Move:
                if (_pdfTouchSelecting)
                {
                    SelectPdfWordAt(motion.GetX(), motion.GetY(), true);
                    e.Handled = true;
                }
                break;
            case Android.Views.MotionEventActions.Up:
            case Android.Views.MotionEventActions.Cancel:
                e.Handled = _pdfTouchSelecting;
                _pdfTouchSelecting = false;
                break;
        }
    }

    private partial void DetachPlatformInput()
    {
        StopVSyncLoop();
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
