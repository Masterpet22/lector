using NebulaReader.Models;
using NebulaReader.Services;
using SkiaSharp;

namespace NebulaReader.Views;

public partial class ReaderPage
{
    private sealed class PdfPageDrawingState(int pageNumber, double pageWidth, double pageHeight)
    {
        public int PageNumber { get; } = pageNumber;
        public double PageWidth { get; set; } = pageWidth;
        public double PageHeight { get; set; } = pageHeight;
        public List<PdfInkStroke> Strokes { get; set; } = [];
        public PdfDrawingHistory History { get; } = new();
        public bool IsDirty { get; set; }
        public bool LoadedFromDb { get; set; }
    }

    private readonly Dictionary<int, PdfPageDrawingState> _pdfDrawingCache = new();
    private readonly LinkedList<int> _pdfDrawingLru = new();
    private readonly HashSet<int> _pdfDrawingLoadingPages = new();
    private readonly Dictionary<int, SKRect> _visiblePdfPageRects = new();
    private readonly Dictionary<string, Button> _pdfInkColorButtons = new(StringComparer.Ordinal);
    private readonly Dictionary<float, Button> _pdfInkThicknessButtons = new();
    private Button? _pdfPencilToolButton;
    private Button? _pdfEraserToolButton;
    private Button? _pdfUndoDrawingButton;
    private Button? _pdfRedoDrawingButton;
    private Button? _pdfClearDrawingButton;
    private Label? _pdfDrawingStatusLabel;

    private bool _isPdfDrawingMode;
    private bool _isPdfEraserActive;
    private bool _isPdfStrokeInProgress;
    private bool _activeGestureIsEraser;
    private bool _eraserRecordedUndoForGesture;
    private string _pdfInkColorKey = PdfDrawingEngine.DefaultColorKey;
    private float _pdfInkWidthPt = PdfDrawingEngine.DefaultWidthPt;
    private int _activeStrokePageNumber;
    private double _activeStrokePageWidth = 595.28;
    private double _activeStrokePageHeight = 841.89;
    private List<PdfDrawingPoint>? _activeStrokePoints;
    private CancellationTokenSource? _pdfDrawingSaveCts;
    private string? _pdfDrawingBookId;
    private int _pdfDrawingRevision;

#if WINDOWS
    private Microsoft.UI.Xaml.Controls.Canvas? _windowsDrawingCanvas;
    private Microsoft.UI.Xaml.Shapes.Polyline? _windowsLivePolyline;
    private bool _windowsDrawingSyncQueued;
    private string? _lastWindowsDrawingKey;
#endif

    internal bool IsPdfDrawingMode => _isPdfDrawingMode;
    internal bool IsPdfStrokeInProgress => _isPdfStrokeInProgress;

    private void InitializePdfDrawing()
    {
        Button CreateToolButton(string text, string? icon, string description, EventHandler clicked)
        {
            var btn = new Button
            {
                Text = text,
                FontSize = 12,
                Padding = string.IsNullOrEmpty(text) ? new Thickness(8) : new Thickness(9, 4),
                MinimumWidthRequest = 40,
                WidthRequest = string.IsNullOrEmpty(text) ? 40 : -1,
                HeightRequest = 38,
                MinimumHeightRequest = 38,
                CornerRadius = 11,
                BackgroundColor = Color.FromArgb("#211C35"),
                BorderColor = Color.FromArgb("#3A2F5E"),
                BorderWidth = 1,
                TextColor = Colors.White
            };
            if (!string.IsNullOrEmpty(icon))
            {
                btn.ImageSource = icon;
                if (!string.IsNullOrEmpty(text))
                    btn.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 5);
            }
            SemanticProperties.SetDescription(btn, description);
            ToolTipProperties.SetText(btn, description);
            btn.Clicked += clicked;
            return btn;
        }

        _pdfDrawingStatusLabel = new Label
        {
            Text = "Modo lápiz activo",
            TextColor = Color.FromArgb("#E9D5FF"),
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            VerticalTextAlignment = TextAlignment.Center
        };
        var indicatorDot = new BoxView
        {
            WidthRequest = 8,
            HeightRequest = 8,
            CornerRadius = 4,
            Color = Color.FromArgb("#C084FC"),
            VerticalOptions = LayoutOptions.Center
        };
        var statusPill = new HorizontalStackLayout
        {
            Spacing = 6,
            VerticalOptions = LayoutOptions.Center,
            Children = { indicatorDot, _pdfDrawingStatusLabel }
        };

        _pdfPencilToolButton = CreateToolButton("Lápiz", "nebula_pencil.png", "Usar herramienta lápiz", (_, _) =>
        {
            _isPdfEraserActive = false;
            SyncPdfDrawingToolbarUi();
        });
        _pdfEraserToolButton = CreateToolButton("Borrador", "nebula_eraser.png", "Usar borrador de trazos", (_, _) =>
        {
            _isPdfEraserActive = true;
            SyncPdfDrawingToolbarUi();
        });
        _pdfUndoDrawingButton = CreateToolButton("", "nebula_undo.png", "Deshacer último trazo (Ctrl+Z)", (_, _) => UndoPdfDrawing());
        _pdfRedoDrawingButton = CreateToolButton("", "nebula_redo.png", "Rehacer trazo (Ctrl+Y)", (_, _) => RedoPdfDrawing());
        _pdfClearDrawingButton = CreateToolButton("Borrar", "nebula_trash.png", "Eliminar todos los trazos de esta página",
            async (_, _) => await ClearCurrentPageDrawingsAsync());
        var exitButton = CreateToolButton("Salir", "nebula_close.png", "Salir del modo lápiz (Esc)", (_, _) => ExitPdfDrawingMode());
        exitButton.BackgroundColor = Color.FromArgb("#7C3AED");
        exitButton.BorderColor = Color.FromArgb("#C084FC");

        PdfDrawingHeaderRow.Children.Add(statusPill);
        PdfDrawingHeaderRow.Children.Add(_pdfPencilToolButton);
        PdfDrawingHeaderRow.Children.Add(_pdfEraserToolButton);
        PdfDrawingHeaderRow.Children.Add(_pdfUndoDrawingButton);
        PdfDrawingHeaderRow.Children.Add(_pdfRedoDrawingButton);
        PdfDrawingHeaderRow.Children.Add(_pdfClearDrawingButton);
        PdfDrawingExitHost.Content = exitButton;

        foreach (var colorOption in PdfDrawingEngine.Palette)
        {
            var opt = colorOption;
            var swatch = new Button
            {
                WidthRequest = 28,
                HeightRequest = 28,
                MinimumWidthRequest = 28,
                MinimumHeightRequest = 28,
                CornerRadius = 14,
                Padding = 0,
                BackgroundColor = Color.FromArgb(opt.Hex),
                BorderColor = Color.FromArgb("#3A2F5E"),
                BorderWidth = 1.5
            };
            SemanticProperties.SetDescription(swatch, $"Color de lápiz {opt.Label}");
            swatch.Clicked += (_, _) =>
            {
                _pdfInkColorKey = opt.Key;
                _isPdfEraserActive = false;
                SyncPdfDrawingToolbarUi();
            };
            _pdfInkColorButtons[opt.Key] = swatch;
            PdfDrawingStyleRow.Children.Add(swatch);
        }

        foreach (var thickOption in PdfDrawingEngine.Thicknesses)
        {
            var opt = thickOption;
            var btn = CreateToolButton(opt.Label, null, $"Grosor {opt.Label}", (_, _) =>
            {
                _pdfInkWidthPt = opt.WidthPt;
                _isPdfEraserActive = false;
                SyncPdfDrawingToolbarUi();
            });
            btn.HeightRequest = 30;
            btn.MinimumHeightRequest = 30;
            btn.Padding = new Thickness(8, 2);
            _pdfInkThicknessButtons[opt.WidthPt] = btn;
            PdfDrawingStyleRow.Children.Add(btn);
        }

        SyncPdfDrawingToolbarUi();
    }

    private void OnPdfDrawingModeClicked(object? sender, EventArgs e)
    {
        if (ViewModel?.CurrentBook?.Format != BookFormat.Pdf || ViewModel.IsReadingLocked) return;
        if (_isPdfDrawingMode) ExitPdfDrawingMode();
        else EnterPdfDrawingMode();
    }

    internal void EnterPdfDrawingMode()
    {
        if (ViewModel?.CurrentBook?.Format != BookFormat.Pdf || ViewModel.IsReadingLocked) return;
        StopFlingInertia();
        ClearPdfSelection();
        ViewModel.IsReadingOptionsVisible = false;
        ViewModel.IsNavigationOverlayVisible = false;
        ViewModel.IsHudVisible = false;
        _pdfSearchPanel?.Hide();
        _pdfNotesPanel?.Hide();
        PdfSearchHost.IsVisible = false;
        PdfNotesHost.IsVisible = false;

        _isPdfDrawingMode = true;
        _isPdfEraserActive = false;
        PdfDrawingToolbar.IsVisible = true;
        EnsurePageDrawingLoaded(ViewModel.CurrentPageIndex + 1);
        SyncPdfDrawingToolbarUi();
        UpdatePdfOcrControls();
        InvalidateCanvasSurface();
    }

    internal void ExitPdfDrawingMode()
    {
        if (!_isPdfDrawingMode && !_isPdfStrokeInProgress) return;
        if (_isPdfStrokeInProgress) EndPdfDrawingStroke();
        _isPdfDrawingMode = false;
        _isPdfEraserActive = false;
        if (PdfDrawingToolbar != null) PdfDrawingToolbar.IsVisible = false;
        _ = FlushPendingPdfDrawingSavesAsync();
        UpdatePdfOcrControls();
        InvalidateCanvasSurface();
    }

    private void SyncPdfDrawingToolbarUi()
    {
        if (_pdfPencilToolButton == null || _pdfEraserToolButton == null) return;
        static void StyleToggle(Button btn, bool active)
        {
            btn.BackgroundColor = Color.FromArgb(active ? "#7C3AED" : "#211C35");
            btn.BorderColor = Color.FromArgb(active ? "#C084FC" : "#3A2F5E");
        }
        StyleToggle(_pdfPencilToolButton, !_isPdfEraserActive);
        StyleToggle(_pdfEraserToolButton, _isPdfEraserActive);

        if (_pdfDrawingStatusLabel != null)
            _pdfDrawingStatusLabel.Text = _isPdfEraserActive ? "Borrador activo" : "Modo lápiz activo";

        foreach (var (key, swatch) in _pdfInkColorButtons)
        {
            var selected = !_isPdfEraserActive && string.Equals(key, _pdfInkColorKey, StringComparison.Ordinal);
            swatch.BorderColor = selected ? Colors.White : Color.FromArgb("#3A2F5E");
            swatch.BorderWidth = selected ? 2.5 : 1.5;
        }
        foreach (var (widthPt, btn) in _pdfInkThicknessButtons)
        {
            var selected = !_isPdfEraserActive && Math.Abs(widthPt - _pdfInkWidthPt) < 0.1f;
            StyleToggle(btn, selected);
        }

        var state = GetCurrentPageDrawingStateIfLoaded();
        if (_pdfUndoDrawingButton != null)
            _pdfUndoDrawingButton.IsEnabled = state?.History.CanUndo == true;
        if (_pdfRedoDrawingButton != null)
            _pdfRedoDrawingButton.IsEnabled = state?.History.CanRedo == true;
        if (_pdfClearDrawingButton != null)
            _pdfClearDrawingButton.IsEnabled = state?.Strokes.Count > 0;
    }

    private PdfPageDrawingState? GetCurrentPageDrawingStateIfLoaded()
    {
        if (ViewModel == null) return null;
        return _pdfDrawingCache.TryGetValue(ViewModel.CurrentPageIndex + 1, out var state) ? state : null;
    }

    private PdfPageDrawingState GetOrCreatePageDrawingState(int pageNumber, double pageWidth, double pageHeight)
    {
        if (_pdfDrawingCache.TryGetValue(pageNumber, out var existing))
        {
            TouchDrawingLru(pageNumber);
            if (pageWidth > 0 && pageHeight > 0 && existing.Strokes.Count == 0)
            {
                existing.PageWidth = pageWidth;
                existing.PageHeight = pageHeight;
            }
            return existing;
        }
        var created = new PdfPageDrawingState(pageNumber,
            pageWidth > 0 ? pageWidth : 595.28,
            pageHeight > 0 ? pageHeight : 841.89);
        _pdfDrawingCache[pageNumber] = created;
        TouchDrawingLru(pageNumber);
        EvictDrawingCacheIfNeeded();
        return created;
    }

    private void TouchDrawingLru(int pageNumber)
    {
        _pdfDrawingLru.Remove(pageNumber);
        _pdfDrawingLru.AddLast(pageNumber);
    }

    private void EvictDrawingCacheIfNeeded()
    {
        while (_pdfDrawingCache.Count > PdfDrawingEngine.MaxCachedPages && _pdfDrawingLru.First != null)
        {
            var oldest = _pdfDrawingLru.First.Value;
            if (ViewModel != null && oldest == ViewModel.CurrentPageIndex + 1)
            {
                _pdfDrawingLru.RemoveFirst();
                _pdfDrawingLru.AddLast(oldest);
                break;
            }
            if (_pdfDrawingCache.TryGetValue(oldest, out var state) && state.IsDirty)
            {
                _ = PersistPageDrawingStateAsync(state);
            }
            _pdfDrawingLru.RemoveFirst();
            _pdfDrawingCache.Remove(oldest);
        }
    }

    private void ResetPdfDrawingCacheIfBookChanged()
    {
        var bookId = ViewModel?.CurrentBook?.Format == BookFormat.Pdf ? ViewModel.CurrentBook.Id : null;
        if (string.Equals(_pdfDrawingBookId, bookId, StringComparison.Ordinal)) return;
        _ = FlushPendingPdfDrawingSavesAsync();
        _pdfDrawingCache.Clear();
        _pdfDrawingLru.Clear();
        _pdfDrawingLoadingPages.Clear();
        _visiblePdfPageRects.Clear();
        _pdfDrawingBookId = bookId;
        _pdfDrawingRevision++;
    }

    private void EnsurePageDrawingLoaded(int pageNumber)
    {
        ResetPdfDrawingCacheIfBookChanged();
        if (_pdfDatabase == null || ViewModel?.CurrentBook is not { Format: BookFormat.Pdf } book || pageNumber < 1)
            return;
        if (_pdfDrawingCache.TryGetValue(pageNumber, out var existing) && existing.LoadedFromDb)
        {
            TouchDrawingLru(pageNumber);
            return;
        }
        if (!_pdfDrawingLoadingPages.Add(pageNumber)) return;
        var bookId = book.Id;
        _ = LoadPageDrawingAsync(bookId, pageNumber);
    }

    private async Task LoadPageDrawingAsync(string bookId, int pageNumber)
    {
        try
        {
            if (_pdfDatabase == null) return;
            var saved = await _pdfDatabase.GetPdfPageDrawingAsync(bookId, pageNumber).ConfigureAwait(false);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                _pdfDrawingLoadingPages.Remove(pageNumber);
                if (AppLifetime.IsShuttingDown || !string.Equals(_pdfDrawingBookId, bookId, StringComparison.Ordinal))
                    return;
                var state = GetOrCreatePageDrawingState(pageNumber,
                    saved?.PageWidth ?? (_pdfTextMap?.Width ?? 595.28),
                    saved?.PageHeight ?? (_pdfTextMap?.Height ?? 841.89));
                if (!state.IsDirty && saved != null)
                {
                    state.PageWidth = saved.PageWidth;
                    state.PageHeight = saved.PageHeight;
                    state.Strokes = [.. PdfDrawingEngine.DeserializeStrokes(saved.StrokesJson)];
                }
                state.LoadedFromDb = true;
                _pdfDrawingRevision++;
                if (ViewModel?.CurrentPageIndex + 1 == pageNumber)
                    SyncPdfDrawingToolbarUi();
                InvalidateCanvasSurface();
#if WINDOWS
                ScheduleWindowsPdfDrawingSync();
#endif
            });
        }
        catch
        {
            MainThread.BeginInvokeOnMainThread(() => _pdfDrawingLoadingPages.Remove(pageNumber));
        }
    }

    private (int PageNumber, SKRect Dest, double PageWidth, double PageHeight)? ResolveDrawingTargetAt(float pixelX, float pixelY)
    {
        if (ViewModel?.CurrentBook?.Format != BookFormat.Pdf || CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0)
            return null;
        var safeZoom = Math.Max(0.01f, _zoom);
        var worldX = (pixelX - CanvasPixelWidth / 2f - _panX) / safeZoom + CanvasPixelWidth / 2f;
        var worldY = (pixelY - CanvasPixelHeight / 2f - _panY) / safeZoom + CanvasPixelHeight / 2f;

        foreach (var (pageIndex, rect) in _visiblePdfPageRects)
        {
            if (rect.IsEmpty) continue;
            if (worldX >= rect.Left && worldX <= rect.Right && worldY >= rect.Top && worldY <= rect.Bottom)
            {
                var pageNumber = pageIndex + 1;
                var (pw, ph) = ResolvePdfPageMetrics(pageIndex, rect);
                return (pageNumber, rect, pw, ph);
            }
        }
        if (!_pdfCurrentRect.IsEmpty)
        {
            var idx = ViewModel.CurrentPageIndex;
            var (pw, ph) = ResolvePdfPageMetrics(idx, _pdfCurrentRect);
            return (idx + 1, _pdfCurrentRect, pw, ph);
        }
        return null;
    }

    private (double PageWidth, double PageHeight) ResolvePdfPageMetrics(int pageIndex, SKRect rect)
    {
        if (_pdfDrawingCache.TryGetValue(pageIndex + 1, out var cached) &&
            cached.PageWidth > 0 && cached.PageHeight > 0 && cached.Strokes.Count > 0)
            return (cached.PageWidth, cached.PageHeight);
        if (ViewModel?.CurrentPageIndex == pageIndex && _pdfTextMap is { Width: > 0, Height: > 0 } map)
            return (map.Width, map.Height);
        var aspect = rect.Width > 1 ? rect.Height / (double)rect.Width : 841.89 / 595.28;
        return (595.28, 595.28 * aspect);
    }

    internal bool BeginPdfDrawingStroke(float pixelX, float pixelY, bool forceEraser = false)
    {
        if (!_isPdfDrawingMode || ViewModel?.CurrentBook?.Format != BookFormat.Pdf || ViewModel.IsReadingLocked)
            return false;
        var target = ResolveDrawingTargetAt(pixelX, pixelY);
        if (target == null) return false;

        StopFlingInertia();
        var (pageNumber, dest, pageW, pageH) = target.Value;
        var state = GetOrCreatePageDrawingState(pageNumber, pageW, pageH);
        state.LoadedFromDb = true;
        _activeStrokePageNumber = pageNumber;
        _activeStrokePageWidth = state.PageWidth;
        _activeStrokePageHeight = state.PageHeight;
        _activeGestureIsEraser = forceEraser || _isPdfEraserActive;
        _eraserRecordedUndoForGesture = false;
        _isPdfStrokeInProgress = true;

        var (pdfX, pdfY) = PdfSelectionGeometry.ScreenToPdf(pixelX, pixelY,
            CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
            dest.Left, dest.Top, dest.Width, dest.Height,
            state.PageWidth, state.PageHeight);

        if (_activeGestureIsEraser)
        {
            ApplyPdfEraserAt(state, dest, pdfX, pdfY);
            return true;
        }

        if (state.Strokes.Count >= PdfDrawingEngine.MaxStrokesPerPage)
        {
            _isPdfStrokeInProgress = false;
            ShowPdfStatus("Límite de trazos alcanzado en esta página.", autoHideSeconds: 3);
            return false;
        }

        _activeStrokePoints = new List<PdfDrawingPoint>(32);
        PdfDrawingEngine.TryAppendPoint(_activeStrokePoints, pdfX, pdfY,
            state.PageWidth, state.PageHeight, minDistancePt: 0);
#if WINDOWS
        BeginWindowsLivePolyline(dest, state.PageWidth, state.PageHeight, pdfX, pdfY);
#else
        InvalidateCanvasSurface();
#endif
        return true;
    }

    internal void MovePdfDrawingStroke(float pixelX, float pixelY)
    {
        if (!_isPdfStrokeInProgress) return;
        if (!_visiblePdfPageRects.TryGetValue(_activeStrokePageNumber - 1, out var dest) || dest.IsEmpty)
            dest = _pdfCurrentRect;
        if (dest.IsEmpty || CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0) return;

        var (pdfX, pdfY) = PdfSelectionGeometry.ScreenToPdf(pixelX, pixelY,
            CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
            dest.Left, dest.Top, dest.Width, dest.Height,
            _activeStrokePageWidth, _activeStrokePageHeight);

        if (_activeGestureIsEraser)
        {
            if (_pdfDrawingCache.TryGetValue(_activeStrokePageNumber, out var state))
                ApplyPdfEraserAt(state, dest, pdfX, pdfY);
            return;
        }

        if (_activeStrokePoints == null) return;
        if (!PdfDrawingEngine.TryAppendPoint(_activeStrokePoints, pdfX, pdfY,
                _activeStrokePageWidth, _activeStrokePageHeight))
            return;

#if WINDOWS
        AppendWindowsLivePolylinePoint(dest, _activeStrokePageWidth, _activeStrokePageHeight, pdfX, pdfY);
#else
        InvalidateCanvasSurface();
#endif
    }

    internal void EndPdfDrawingStroke(bool cancel = false)
    {
        if (!_isPdfStrokeInProgress) return;
        _isPdfStrokeInProgress = false;

        if (_activeGestureIsEraser)
        {
            _activeGestureIsEraser = false;
            _eraserRecordedUndoForGesture = false;
            SyncPdfDrawingToolbarUi();
            return;
        }

        var points = _activeStrokePoints;
        _activeStrokePoints = null;
#if WINDOWS
        ClearWindowsLivePolyline();
#endif
        if (!cancel && points is { Count: > 0 } &&
            _pdfDrawingCache.TryGetValue(_activeStrokePageNumber, out var state))
        {
            state.History.RecordBeforeChange(state.Strokes);
            state.Strokes.Add(new PdfInkStroke(_pdfInkColorKey, _pdfInkWidthPt, points));
            state.IsDirty = true;
            _pdfDrawingRevision++;
            ScheduleDebouncedPdfDrawingSave();
        }
        SyncPdfDrawingToolbarUi();
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfDrawings(force: true);
#endif
    }

    private void ApplyPdfEraserAt(PdfPageDrawingState state, SKRect dest, double pdfX, double pdfY)
    {
        var scale = Math.Max(0.5f, DipToPixelScale());
        var pxPerPt = Math.Max(0.1, dest.Width / Math.Max(1.0, state.PageWidth) * _zoom);
        var radiusPt = Math.Clamp(16.0 * scale / pxPerPt, 6.0, 48.0);
        var (remaining, removedAny) = PdfDrawingEngine.EraseAt(state.Strokes, pdfX, pdfY, radiusPt);
        if (!removedAny) return;

        if (!_eraserRecordedUndoForGesture)
        {
            state.History.RecordBeforeChange(state.Strokes);
            _eraserRecordedUndoForGesture = true;
        }
        state.Strokes = remaining;
        state.IsDirty = true;
        _pdfDrawingRevision++;
        ScheduleDebouncedPdfDrawingSave();
        SyncPdfDrawingToolbarUi();
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfDrawings(force: true);
#endif
    }

    internal bool UndoPdfDrawing()
    {
        if (!_isPdfDrawingMode || GetCurrentPageDrawingStateIfLoaded() is not { } state) return false;
        var previous = state.History.Undo(state.Strokes);
        if (previous == null) return false;
        state.Strokes = previous;
        state.IsDirty = true;
        _pdfDrawingRevision++;
        ScheduleDebouncedPdfDrawingSave();
        SyncPdfDrawingToolbarUi();
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfDrawings(force: true);
#endif
        return true;
    }

    internal bool RedoPdfDrawing()
    {
        if (!_isPdfDrawingMode || GetCurrentPageDrawingStateIfLoaded() is not { } state) return false;
        var next = state.History.Redo(state.Strokes);
        if (next == null) return false;
        state.Strokes = next;
        state.IsDirty = true;
        _pdfDrawingRevision++;
        ScheduleDebouncedPdfDrawingSave();
        SyncPdfDrawingToolbarUi();
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfDrawings(force: true);
#endif
        return true;
    }

    private async Task ClearCurrentPageDrawingsAsync()
    {
        if (GetCurrentPageDrawingStateIfLoaded() is not { Strokes.Count: > 0 } state) return;
        if (!await NebulaDialog.ShowConfirmAsync(this, "Borrar dibujos de la página",
                $"¿Eliminar los {state.Strokes.Count} trazo(s) de la página {state.PageNumber}?",
                "Eliminar", "Cancelar", isDestructive: true, icon: "nebula_trash.png"))
            return;
        state.History.RecordBeforeChange(state.Strokes);
        state.Strokes = [];
        state.IsDirty = true;
        _pdfDrawingRevision++;
        ScheduleDebouncedPdfDrawingSave();
        SyncPdfDrawingToolbarUi();
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfDrawings(force: true);
#endif
    }

    private void ScheduleDebouncedPdfDrawingSave()
    {
        _pdfDrawingSaveCts?.Cancel();
        _pdfDrawingSaveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _pdfDrawingSaveCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(600, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    if (!token.IsCancellationRequested)
                        await FlushPendingPdfDrawingSavesAsync();
                });
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    private async Task FlushPendingPdfDrawingSavesAsync()
    {
        _pdfDrawingSaveCts?.Cancel();
        _pdfDrawingSaveCts?.Dispose();
        _pdfDrawingSaveCts = null;
        var dirtyStates = _pdfDrawingCache.Values.Where(s => s.IsDirty).ToArray();
        foreach (var state in dirtyStates)
            await PersistPageDrawingStateAsync(state);
    }

    private async Task PersistPageDrawingStateAsync(PdfPageDrawingState state)
    {
        if (_pdfDatabase == null || string.IsNullOrWhiteSpace(_pdfDrawingBookId)) return;
        var bookId = _pdfDrawingBookId;
        state.IsDirty = false;
        var json = PdfDrawingEngine.SerializeStrokes(state.Strokes);
        var model = new PdfPageDrawing
        {
            Id = PdfPageDrawing.CreateId(bookId, state.PageNumber),
            BookId = bookId,
            PageNumber = state.PageNumber,
            PageWidth = state.PageWidth,
            PageHeight = state.PageHeight,
            StrokeCount = state.Strokes.Count,
            StrokesJson = json,
            UpdatedAtUtc = DateTime.UtcNow
        };
        try
        {
            if (state.Strokes.Count == 0)
                await _pdfDatabase.DeletePdfPageDrawingAsync(bookId, state.PageNumber);
            else
                await _pdfDatabase.SavePdfPageDrawingAsync(model);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("Error guardando dibujos PDF", ex);
        }
    }

    private async Task OpenPdfDrawingPageAsync(PdfPageDrawing drawing)
    {
        await NavigatePdfPageAsync(drawing.PageNumber);
        EnsurePageDrawingLoaded(drawing.PageNumber);
    }

    private async Task ReloadVisiblePdfDrawingsAsync()
    {
        _pdfDrawingCache.Clear();
        _pdfDrawingLru.Clear();
        _pdfDrawingLoadingPages.Clear();
        _pdfDrawingRevision++;
        if (ViewModel?.CurrentBook?.Format == BookFormat.Pdf)
            EnsurePageDrawingLoaded(ViewModel.CurrentPageIndex + 1);
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfDrawings(force: true);
#endif
        await Task.CompletedTask;
    }

    private void BeginRenderVisiblePdfPageRects()
    {
        _visiblePdfPageRects.Clear();
    }

    private void DrawPdfPageStrokes(SKCanvas canvas, int pageIndex, SKRect destination)
    {
        if (ViewModel?.CurrentBook?.Format != BookFormat.Pdf) return;
        _visiblePdfPageRects[pageIndex] = destination;
        var pageNumber = pageIndex + 1;
        EnsurePageDrawingLoaded(pageNumber);

#if !WINDOWS
        if (_pdfDrawingCache.TryGetValue(pageNumber, out var state) && state.Strokes.Count > 0)
        {
            foreach (var stroke in state.Strokes)
                DrawSkiaInkStroke(canvas, destination, state.PageWidth, state.PageHeight,
                    stroke.ColorKey, stroke.WidthPt, stroke.Points);
        }
        if (_isPdfStrokeInProgress && !_activeGestureIsEraser &&
            _activeStrokePageNumber == pageNumber && _activeStrokePoints is { Count: > 0 })
        {
            DrawSkiaInkStroke(canvas, destination, _activeStrokePageWidth, _activeStrokePageHeight,
                _pdfInkColorKey, _pdfInkWidthPt, _activeStrokePoints);
        }
#else
        ScheduleWindowsPdfDrawingSync();
#endif
    }

#if !WINDOWS
    private static void DrawSkiaInkStroke(SKCanvas canvas, SKRect dest, double pageWidth, double pageHeight,
        string colorKey, float widthPt, IReadOnlyList<PdfDrawingPoint> points)
    {
        if (points.Count == 0 || pageWidth <= 0 || pageHeight <= 0) return;
        var colorOpt = PdfDrawingEngine.GetColor(colorKey);
        var strokePx = Math.Max(1.2f, (float)(widthPt / pageWidth * dest.Width));
        using var paint = new SKPaint
        {
            Color = new SKColor(colorOpt.R, colorOpt.G, colorOpt.B, 235),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokePx,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true
        };

        float ToX(double pdfX) => dest.Left + (float)(pdfX / pageWidth * dest.Width);
        float ToY(double pdfY) => dest.Top + (float)((pageHeight - pdfY) / pageHeight * dest.Height);

        if (points.Count == 1)
        {
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawCircle(ToX(points[0].X), ToY(points[0].Y), strokePx * 0.5f, paint);
            return;
        }

        using var builder = new SKPathBuilder();
        builder.MoveTo(ToX(points[0].X), ToY(points[0].Y));
        for (var i = 1; i < points.Count - 1; i++)
        {
            var x1 = ToX(points[i].X);
            var y1 = ToY(points[i].Y);
            var x2 = ToX(points[i + 1].X);
            var y2 = ToY(points[i + 1].Y);
            builder.QuadTo(x1, y1, (x1 + x2) * 0.5f, (y1 + y2) * 0.5f);
        }
        var last = points[^1];
        builder.LineTo(ToX(last.X), ToY(last.Y));
        using var path = builder.Detach();
        canvas.DrawPath(path, paint);
    }
#else
    private Microsoft.UI.Xaml.Controls.Canvas? EnsureWindowsDrawingCanvas()
    {
        if (_windowsDrawingCanvas != null) return _windowsDrawingCanvas;
        if (PdfDrawingHost?.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.Panel hostPanel)
        {
            var canvas = new Microsoft.UI.Xaml.Controls.Canvas
            {
                IsHitTestVisible = false,
                HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch,
                VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Stretch
            };
            hostPanel.Children.Add(canvas);
            _windowsDrawingCanvas = canvas;
        }
        return _windowsDrawingCanvas;
    }

    private Windows.Foundation.Point PdfPointToWindowsDip(SKRect dest, double pageW, double pageH, double pdfX, double pdfY)
    {
        var scale = Math.Max(0.5f, DipToPixelScale());
        var (sx, sy) = PdfSelectionGeometry.PdfToScreen(pdfX, pdfY,
            CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
            dest.Left, dest.Top, dest.Width, dest.Height, pageW, pageH);
        return new Windows.Foundation.Point(sx / scale, sy / scale);
    }

    private double PdfStrokeWidthToWindowsDip(SKRect dest, double pageW, float widthPt)
    {
        var scale = Math.Max(0.5f, DipToPixelScale());
        return Math.Max(1.2, widthPt / Math.Max(1.0, pageW) * dest.Width * _zoom / scale);
    }

    private void BeginWindowsLivePolyline(SKRect dest, double pageW, double pageH, double pdfX, double pdfY)
    {
        PdfDrawingHost.IsVisible = true;
        var canvas = EnsureWindowsDrawingCanvas();
        if (canvas == null) return;
        ClearWindowsLivePolyline();
        var colorOpt = PdfDrawingEngine.GetColor(_pdfInkColorKey);
        var pt = PdfPointToWindowsDip(dest, pageW, pageH, pdfX, pdfY);
        var poly = new Microsoft.UI.Xaml.Shapes.Polyline
        {
            Stroke = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Windows.UI.Color.FromArgb(235, colorOpt.R, colorOpt.G, colorOpt.B)),
            StrokeThickness = PdfStrokeWidthToWindowsDip(dest, pageW, _pdfInkWidthPt),
            StrokeStartLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            StrokeEndLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            StrokeLineJoin = Microsoft.UI.Xaml.Media.PenLineJoin.Round,
            IsHitTestVisible = false
        };
        poly.Points.Add(pt);
        poly.Points.Add(new Windows.Foundation.Point(pt.X + 0.2, pt.Y + 0.2));
        canvas.Children.Add(poly);
        _windowsLivePolyline = poly;
    }

    private void AppendWindowsLivePolylinePoint(SKRect dest, double pageW, double pageH, double pdfX, double pdfY)
    {
        if (_windowsLivePolyline == null) return;
        _windowsLivePolyline.Points.Add(PdfPointToWindowsDip(dest, pageW, pageH, pdfX, pdfY));
    }

    private void ClearWindowsLivePolyline()
    {
        if (_windowsLivePolyline != null && _windowsDrawingCanvas != null)
            _windowsDrawingCanvas.Children.Remove(_windowsLivePolyline);
        _windowsLivePolyline = null;
    }

    private void ScheduleWindowsPdfDrawingSync()
    {
        if (_windowsDrawingSyncQueued || AppLifetime.IsShuttingDown) return;
        _windowsDrawingSyncQueued = true;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _windowsDrawingSyncQueued = false;
            if (!AppLifetime.IsShuttingDown)
                SyncWindowsPdfDrawings(force: false);
        });
    }

    private void SyncWindowsPdfDrawings(bool force)
    {
        if (PdfDrawingHost == null) return;
        var vm = ViewModel;
        if (vm?.CurrentBook?.Format != BookFormat.Pdf || CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0)
        {
            if (_windowsDrawingCanvas != null && _windowsDrawingCanvas.Children.Count > 0)
                _windowsDrawingCanvas.Children.Clear();
            _windowsLivePolyline = null;
            PdfDrawingHost.IsVisible = false;
            _lastWindowsDrawingKey = null;
            return;
        }

        var hasAnyStrokes = _windowsLivePolyline != null;
        var keyParts = new System.Text.StringBuilder();
        keyParts.Append(FormattableString.Invariant($"{_zoom:F3}|{_panX:F1},{_panY:F1}|{CanvasPixelWidth:F0}x{CanvasPixelHeight:F0}|{_pdfDrawingRevision}"));
        foreach (var (pageIndex, rect) in _visiblePdfPageRects)
        {
            if (!_pdfDrawingCache.TryGetValue(pageIndex + 1, out var st) || st.Strokes.Count == 0) continue;
            hasAnyStrokes = true;
            keyParts.Append(FormattableString.Invariant($"|{pageIndex}:{rect.Left:F1},{rect.Top:F1},{rect.Width:F1},{rect.Height:F1}:{st.Strokes.Count}"));
        }

        if (!hasAnyStrokes)
        {
            if (_windowsDrawingCanvas != null && _windowsDrawingCanvas.Children.Count > 0)
                _windowsDrawingCanvas.Children.Clear();
            PdfDrawingHost.IsVisible = false;
            _lastWindowsDrawingKey = null;
            return;
        }

        var key = keyParts.ToString();
        if (!force && key == _lastWindowsDrawingKey) return;
        _lastWindowsDrawingKey = key;

        PdfDrawingHost.IsVisible = true;
        var canvas = EnsureWindowsDrawingCanvas();
        if (canvas == null) return;

        var livePoly = _windowsLivePolyline;
        canvas.Children.Clear();

        foreach (var (pageIndex, rect) in _visiblePdfPageRects)
        {
            if (rect.IsEmpty || !_pdfDrawingCache.TryGetValue(pageIndex + 1, out var state) || state.Strokes.Count == 0)
                continue;
            foreach (var stroke in state.Strokes)
            {
                if (stroke.Points.Count == 0) continue;
                var colorOpt = PdfDrawingEngine.GetColor(stroke.ColorKey);
                var poly = new Microsoft.UI.Xaml.Shapes.Polyline
                {
                    Stroke = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                        Windows.UI.Color.FromArgb(235, colorOpt.R, colorOpt.G, colorOpt.B)),
                    StrokeThickness = PdfStrokeWidthToWindowsDip(rect, state.PageWidth, stroke.WidthPt),
                    StrokeStartLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
                    StrokeEndLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
                    StrokeLineJoin = Microsoft.UI.Xaml.Media.PenLineJoin.Round,
                    IsHitTestVisible = false
                };
                foreach (var pt in stroke.Points)
                    poly.Points.Add(PdfPointToWindowsDip(rect, state.PageWidth, state.PageHeight, pt.X, pt.Y));
                if (stroke.Points.Count == 1)
                {
                    var only = poly.Points[0];
                    poly.Points.Add(new Windows.Foundation.Point(only.X + 0.2, only.Y + 0.2));
                }
                canvas.Children.Add(poly);
            }
        }

        if (livePoly != null)
            canvas.Children.Add(livePoly);
    }
#endif

    private void StopPdfDrawingActivities()
    {
        if (_isPdfStrokeInProgress) EndPdfDrawingStroke(cancel: true);
        _isPdfDrawingMode = false;
        _isPdfEraserActive = false;
        if (PdfDrawingToolbar != null) PdfDrawingToolbar.IsVisible = false;
        _ = FlushPendingPdfDrawingSavesAsync();
#if WINDOWS
        if (_windowsDrawingCanvas != null) _windowsDrawingCanvas.Children.Clear();
        _windowsLivePolyline = null;
        if (PdfDrawingHost != null) PdfDrawingHost.IsVisible = false;
#endif
    }
}
