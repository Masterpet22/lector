using Microsoft.Maui.Dispatching;
using NebulaReader.Models;
using NebulaReader.Services;

namespace NebulaReader.Views;

/// <summary>
/// Selección múltiple, gesto de mantener/arrastrar con auto-scroll y atajos de teclado en la biblioteca.
/// </summary>
public partial class LibraryPage
{
    private readonly HashSet<Border> _visibleSelectableCards = new();
    private readonly Dictionary<Border, PointerGestureRecognizer> _cardPointers = new();
    private CancellationTokenSource? _holdCts;
    private Border? _pressedCard;
    private Point _pressPosition;
    private Point _pressCollectionPosition;
    private bool _dragSelecting;
    private readonly LibraryDragScrollGesture _dragScrollGesture = new();
    private IDispatcherTimer? _selectionScrollTimer;
    private int _selectionScrollDirection;
    private int _selectionScrollRow = -1;
    private double _selectionPointerX;
    private LibraryDisplayItem? _suppressNextTapItem;
    private int _selectionAnchorIndex = -1;
    private int _keyboardIndex = -1;
#if WINDOWS
    private Microsoft.UI.Xaml.UIElement? _selectionWindowRoot;
    private Microsoft.UI.Xaml.Input.Pointer? _selectionNativePointer;
    private bool _selectionPointerCaptured;
#elif ANDROID
    private bool _selectionPointerCaptured;
#endif

    private void OnSelectableCardLoaded(object sender, EventArgs e)
    {
        if (sender is not Border card || _cardPointers.ContainsKey(card)) return;
        _visibleSelectableCards.Add(card);
        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) => OnCardPointerEntered(card);
        pointer.PointerExited += (_, _) => OnCardPointerExited(card);
        pointer.PointerPressed += (_, args) => OnCardPointerPressed(card, args);
        pointer.PointerMoved += (_, args) => OnSelectionPointerMoved(card, args);
        pointer.PointerReleased += OnSelectionPointerReleased;
        card.GestureRecognizers.Add(pointer);
        _cardPointers.Add(card, pointer);
    }

    private void OnSelectableCardUnloaded(object sender, EventArgs e)
    {
        if (sender is not Border card) return;
        _visibleSelectableCards.Remove(card);
        if (_cardPointers.Remove(card, out var pointer)) card.GestureRecognizers.Remove(pointer);
        if (ReferenceEquals(_pressedCard, card)) CancelPendingHold();
    }

    private void OnCardPointerEntered(Border card)
    {
#if WINDOWS
        if (card.BindingContext is LibraryDisplayItem item)
        {
            item.IsHovered = true;
            var index = ViewModel.DisplayItems.IndexOf(item);
            if (index >= 0) _keyboardIndex = index;
        }
#endif
    }

    private void OnCardPointerExited(Border card)
    {
#if WINDOWS
        if (card.BindingContext is LibraryDisplayItem item) item.IsHovered = false;
#endif
    }

    private void OnCardPointerPressed(Border card, PointerEventArgs e)
    {
        if (card.BindingContext is not LibraryDisplayItem item || !ViewModel.IsLibrarySelected) return;
        CancelPendingHold();
        _pressedCard = card;
        _pressPosition = e.GetPosition(card) ?? Point.Zero;
        _pressCollectionPosition = e.GetPosition(LibraryCollection) ?? Point.Zero;
        _holdCts = new CancellationTokenSource();
        _ = BeginSelectionAfterHoldAsync(card, item, _holdCts.Token);
    }

    private async Task BeginSelectionAfterHoldAsync(Border card, LibraryDisplayItem item, CancellationToken ct)
    {
        try
        {
            await Task.Delay(500, ct);
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (ct.IsCancellationRequested || !ReferenceEquals(_pressedCard, card)
                    || !ReferenceEquals(card.BindingContext, item)) return;
                ViewModel.AddToSelection(item);
                _selectionAnchorIndex = ViewModel.DisplayItems.IndexOf(item);
                _keyboardIndex = _selectionAnchorIndex;
                _dragSelecting = true;
                _dragScrollGesture.Begin(_pressCollectionPosition.Y);
                _selectionPointerX = _pressCollectionPosition.X;
                _suppressNextTapItem = item;
                CaptureSelectionPointer();
            });
        }
        catch (OperationCanceledException) { }
    }

    private void OnSelectionPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragSelecting && IsSelectionPointerCaptured()) return;
        if (!_dragSelecting)
        {
            if (_pressedCard is { } card && e.GetPosition(card) is { } point
                && (Math.Abs(point.X - _pressPosition.X) > 12 || Math.Abs(point.Y - _pressPosition.Y) > 12))
                CancelPendingHold();
            return;
        }

        if (e.GetPosition(LibraryCollection) is { } collectionPoint)
            UpdateSelectionPointer(collectionPoint);
    }

    private void UpdateSelectionPointer(Point collectionPoint)
    {
        if (!_dragSelecting) return;
        _selectionPointerX = collectionPoint.X;
        var (direction, interval) = _dragScrollGesture.Update(collectionPoint.Y,
            LibraryCollection.Height, collectionPoint.X - _pressCollectionPosition.X);
        if (direction != _selectionScrollDirection) _selectionScrollRow = -1;
        _selectionScrollDirection = direction;
        if (direction == 0) StopSelectionAutoScroll();
        else StartSelectionAutoScroll(interval);

        foreach (var card in _visibleSelectableCards.ToArray())
        {
            if (card.BindingContext is not LibraryDisplayItem item) continue;
            if (!TryGetCardBounds(card, out var bounds)) continue;
            var localX = collectionPoint.X - bounds.X;
            var localY = collectionPoint.Y - bounds.Y;
            if (localX >= 0 && localY >= 0 && localX <= card.Width && localY <= card.Height)
            {
                var index = ViewModel.DisplayItems.IndexOf(item);
                if (index >= 0 && index != _keyboardIndex)
                {
                    _keyboardIndex = index;
                    ViewModel.SelectRange(_selectionAnchorIndex >= 0 ? _selectionAnchorIndex : index, index);
                }
                break;
            }
        }
    }

    private void OnSelectionPointerReleased(object? sender, PointerEventArgs e)
    {
        EndSelectionDrag();
    }

    private void EndSelectionDrag()
    {
        CancelPendingHold();
        _dragSelecting = false;
        StopSelectionAutoScroll();
        ReleaseSelectionPointer();
        var suppressedItem = _suppressNextTapItem;
        if (suppressedItem != null)
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(500), () =>
            {
                if (ReferenceEquals(_suppressNextTapItem, suppressedItem)) _suppressNextTapItem = null;
            });
    }

    private void CancelPendingHold()
    {
        _holdCts?.Cancel();
        _holdCts?.Dispose();
        _holdCts = null;
        _pressedCard = null;
    }

    private void StartSelectionAutoScroll(TimeSpan interval)
    {
        _selectionScrollTimer ??= Dispatcher.CreateTimer();
        _selectionScrollTimer.Interval = interval;
        if (!_selectionScrollTimer.IsRunning)
        {
            _selectionScrollTimer.Tick -= OnSelectionScrollTick;
            _selectionScrollTimer.Tick += OnSelectionScrollTick;
            _selectionScrollTimer.Start();
        }
    }

    private void StopSelectionAutoScroll()
    {
        _selectionScrollDirection = 0;
        _selectionScrollRow = -1;
        _selectionScrollTimer?.Stop();
    }

    private bool TryGetCardBounds(Border card, out Rect bounds)
    {
#if WINDOWS
        if (card.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement nativeCard &&
            LibraryCollection.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement nativeCollection)
        {
            var origin = nativeCard.TransformToVisual(nativeCollection)
                .TransformPoint(new Windows.Foundation.Point(0, 0));
            bounds = new Rect(origin.X, origin.Y, card.Width, card.Height);
            return true;
        }
#elif ANDROID
        if (card.Handler?.PlatformView is Android.Views.View nativeCard &&
            LibraryCollection.Handler?.PlatformView is Android.Views.View nativeCollection)
        {
            var cardLocation = new int[2];
            var collectionLocation = new int[2];
            nativeCard.GetLocationOnScreen(cardLocation);
            nativeCollection.GetLocationOnScreen(collectionLocation);
            var density = nativeCollection.Resources?.DisplayMetrics?.Density ?? 1;
            bounds = new Rect((cardLocation[0] - collectionLocation[0]) / density,
                (cardLocation[1] - collectionLocation[1]) / density, card.Width, card.Height);
            return true;
        }
#endif
        bounds = Rect.Zero;
        return false;
    }

    private void OnSelectionScrollTick(object? sender, EventArgs e)
    {
        if (!_dragSelecting || _selectionScrollDirection == 0 || !ViewModel.IsLibrarySelected) return;
        var rowCount = _showingCardRows ? ViewModel.DisplayRows.Count : ViewModel.DisplayItems.Count;
        if (rowCount == 0) return;

        var visibleRow = _selectionScrollDirection > 0 ? _lastVisibleLibraryItem : _firstVisibleScrollRow;
        var nextRow = Math.Clamp((_selectionScrollRow >= 0 ? _selectionScrollRow : visibleRow)
            + _selectionScrollDirection, 0, rowCount - 1);
        if (nextRow == _selectionScrollRow || nextRow == visibleRow &&
            (nextRow == 0 || nextRow == rowCount - 1)) return;
        _selectionScrollRow = nextRow;
        LibraryCollection.ScrollTo(nextRow, position: _selectionScrollDirection > 0
            ? ScrollToPosition.End : ScrollToPosition.Start, animate: false);

        var columns = _showingCardRows ? Math.Max(1, _cardColumns) : 1;
        var column = _showingCardRows ? Math.Clamp((int)(_selectionPointerX / Math.Max(1, ViewModel.CardWidth + 10)), 0, columns - 1) : 0;
        var index = Math.Min(ViewModel.DisplayItems.Count - 1, nextRow * columns + column);
        if (index >= 0 && index != _keyboardIndex)
        {
            _keyboardIndex = index;
            ViewModel.SelectRange(_selectionAnchorIndex >= 0 ? _selectionAnchorIndex : index, index);
        }
    }

    private async void OnLibraryItemTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Element { BindingContext: LibraryDisplayItem item }) return;
        if (ReferenceEquals(_suppressNextTapItem, item))
        {
            _suppressNextTapItem = null;
            return;
        }

        var index = ViewModel.DisplayItems.IndexOf(item);
        if (index >= 0) _keyboardIndex = index;
#if WINDOWS
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (shift && index >= 0)
        {
            ViewModel.SelectRange(_selectionAnchorIndex >= 0 ? _selectionAnchorIndex : index, index);
            return;
        }
        if (control)
        {
            if (index >= 0) _selectionAnchorIndex = index;
            ViewModel.ToggleSelection(item);
            return;
        }
#endif
        if (index >= 0 && !ViewModel.IsSelectionMode) _selectionAnchorIndex = index;
        await ViewModel.OpenItemCommand.ExecuteAsync(item);
    }

    private void OnSelectionIndicatorClicked(object sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: LibraryDisplayItem item }) return;
        var index = ViewModel.DisplayItems.IndexOf(item);
        if (index >= 0) _selectionAnchorIndex = _keyboardIndex = index;
        ViewModel.ToggleSelection(item);
    }

    private void OnSelectionCancelClicked(object sender, EventArgs e) => ViewModel.ClearSelection();

    private async void OnSelectedReadClicked(object sender, EventArgs e)
    {
        try { await ViewModel.SetSelectedStatusAsync(ReadingStatus.Completed); }
        catch (Exception ex) { await NebulaDialog.ShowAlertAsync(this, "No se pudo completar la acción", ex.Message, "Cerrar"); }
    }

    private async void OnSelectedUnreadClicked(object sender, EventArgs e)
    {
        try { await ViewModel.SetSelectedStatusAsync(ReadingStatus.Unread); }
        catch (Exception ex) { await NebulaDialog.ShowAlertAsync(this, "No se pudo completar la acción", ex.Message, "Cerrar"); }
    }

    private async void OnSelectedRemoveClicked(object sender, EventArgs e)
    {
        if (!await NebulaDialog.ShowConfirmAsync(this, "Quitar documentos",
                $"Se quitarán {ViewModel.SelectedDocumentCount} documentos y su progreso. Los archivos originales se conservarán. ¿Continuar?",
                "Quitar", "Cancelar")) return;
        try { await ViewModel.RemoveSelectedAsync(); }
        catch (Exception ex) { await NebulaDialog.ShowAlertAsync(this, "No se pudo completar la acción", ex.Message, "Cerrar"); }
    }

#if WINDOWS
    private void AttachSelectionKeyboard()
    {
        if ((Window?.Handler?.PlatformView ?? Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView)
            is not Microsoft.UI.Xaml.Window nativeWindow || nativeWindow.Content is not Microsoft.UI.Xaml.UIElement root
            || ReferenceEquals(_selectionWindowRoot, root)) return;
        DetachSelectionKeyboard();
        _selectionWindowRoot = root;
        root.PreviewKeyDown += OnSelectionPreviewKeyDown;
        root.AddHandler(Microsoft.UI.Xaml.UIElement.PointerPressedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler(OnNativeSelectionPointerPressed), true);
        root.PointerMoved += OnNativeSelectionPointerMoved;
        root.PointerReleased += OnNativeSelectionPointerReleased;
        root.PointerCanceled += OnNativeSelectionPointerCanceled;
        root.PointerCaptureLost += OnNativeSelectionPointerCaptureLost;
    }

    private void DetachSelectionKeyboard()
    {
        if (_selectionWindowRoot == null) return;
        _selectionWindowRoot.PreviewKeyDown -= OnSelectionPreviewKeyDown;
        _selectionWindowRoot.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerPressedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler(OnNativeSelectionPointerPressed));
        _selectionWindowRoot.PointerMoved -= OnNativeSelectionPointerMoved;
        _selectionWindowRoot.PointerReleased -= OnNativeSelectionPointerReleased;
        _selectionWindowRoot.PointerCanceled -= OnNativeSelectionPointerCanceled;
        _selectionWindowRoot.PointerCaptureLost -= OnNativeSelectionPointerCaptureLost;
        _selectionWindowRoot = null;
    }

    private void OnSelectionPreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (!ViewModel.IsLibrarySelected || LibrarySearchBar.IsFocused) return;
        var control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        if (e.Key == Windows.System.VirtualKey.Escape && ViewModel.IsSelectionMode)
        {
            ViewModel.ClearSelection();
            e.Handled = true;
            return;
        }
        if (control && e.Key == Windows.System.VirtualKey.A)
        {
            ViewModel.SelectAllVisible();
            e.Handled = true;
            return;
        }
        if (!shift || ViewModel.DisplayItems.Count == 0) return;
        var verticalStep = _showingCardRows ? Math.Max(1, _cardColumns) : 1;
        var step = e.Key switch
        {
            Windows.System.VirtualKey.Left => -1,
            Windows.System.VirtualKey.Right => 1,
            Windows.System.VirtualKey.Up => -verticalStep,
            Windows.System.VirtualKey.Down => verticalStep,
            _ => 0
        };
        if (step == 0) return;

        var current = _keyboardIndex >= 0 ? _keyboardIndex : 0;
        var target = Math.Clamp(current + step, 0, ViewModel.DisplayItems.Count - 1);
        if (_selectionAnchorIndex < 0) _selectionAnchorIndex = current;
        _keyboardIndex = target;
        ViewModel.SelectRange(_selectionAnchorIndex, target);
        LibraryCollection.ScrollTo(_showingCardRows ? target / Math.Max(1, _cardColumns) : target,
            position: ScrollToPosition.Center, animate: false);
        e.Handled = true;
    }
#endif
}
