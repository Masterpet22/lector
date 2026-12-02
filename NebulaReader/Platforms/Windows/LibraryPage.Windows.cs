using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace NebulaReader.Views;

public partial class LibraryPage
{
    private void OnNativeSelectionPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedCard != null) _selectionNativePointer = e.Pointer;
    }

    private void CaptureSelectionPointer()
    {
        _selectionPointerCaptured = _selectionWindowRoot?.CapturePointer(_selectionNativePointer) == true;
    }

    private bool IsSelectionPointerCaptured() => _selectionPointerCaptured;

    private void ReleaseSelectionPointer()
    {
        if (_selectionPointerCaptured && _selectionNativePointer != null)
        {
            _selectionPointerCaptured = false;
            _selectionWindowRoot?.ReleasePointerCapture(_selectionNativePointer);
        }
        _selectionNativePointer = null;
    }

    private void OnNativeSelectionPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragSelecting || !_selectionPointerCaptured || e.Pointer != _selectionNativePointer ||
            LibraryCollection.Handler?.PlatformView is not UIElement collection) return;
        var point = e.GetCurrentPoint(collection).Position;
        UpdateSelectionPointer(new Point(point.X, point.Y));
        e.Handled = true;
    }

    private void OnNativeSelectionPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_selectionPointerCaptured || e.Pointer != _selectionNativePointer) return;
        EndSelectionDrag();
        e.Handled = true;
    }

    private void OnNativeSelectionPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (_selectionPointerCaptured && e.Pointer == _selectionNativePointer) EndSelectionDrag();
    }

    private void OnNativeSelectionPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_selectionPointerCaptured && e.Pointer == _selectionNativePointer) EndSelectionDrag();
    }
}
