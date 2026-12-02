using Android.Views;

namespace NebulaReader.Views;

public partial class LibraryPage
{
    private void CaptureSelectionPointer()
    {
        MainActivity.SelectionTouchHandler = HandleSelectionTouch;
        _selectionPointerCaptured = true;
    }

    private bool IsSelectionPointerCaptured() => _selectionPointerCaptured;

    private void ReleaseSelectionPointer()
    {
        _selectionPointerCaptured = false;
        if (MainActivity.SelectionTouchHandler == HandleSelectionTouch)
            MainActivity.SelectionTouchHandler = null;
    }

    private bool HandleSelectionTouch(MotionEvent motion)
    {
        if (!_dragSelecting || !_selectionPointerCaptured) return false;
        if (motion.ActionMasked is MotionEventActions.Up or MotionEventActions.Cancel or
            MotionEventActions.PointerDown)
        {
            EndSelectionDrag();
            return true;
        }
        if (motion.ActionMasked != MotionEventActions.Move) return false;
        if (LibraryCollection.Handler?.PlatformView is not Android.Views.View nativeCollection) return false;
        var location = new int[2];
        nativeCollection.GetLocationOnScreen(location);
        var density = nativeCollection.Resources?.DisplayMetrics?.Density ?? 1;
        UpdateSelectionPointer(new Point((motion.RawX - location[0]) / density,
            (motion.RawY - location[1]) / density));
        return true;
    }
}
