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
        public PdfInkStroke[] RenderSnapshot { get; private set; } = [];
        public PdfDrawingHistory History { get; } = new();
        public bool IsDirty { get; set; }
        public bool LoadedFromDb { get; set; }

        public void RefreshRenderSnapshot()
        {
            RenderSnapshot = Strokes.Count == 0 ? [] : [.. Strokes];
        }
    }

    private readonly object _pdfDrawingLock = new();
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
    private Button? _pdfCollapseDrawingButton;
    private Button? _pdfExitDrawingButton;
    private BoxView? _pdfDrawingStatusDot;
    private Label? _pdfDrawingStatusLabel;

    private bool _isPdfDrawingMode;
    private bool _isPdfEraserActive;
    private bool _isPdfDrawingToolbarCollapsed;
    private double _drawingToolbarTx;
    private double _drawingToolbarTy;
    private bool _drawingToolbarDragging;
    private double _drawingDragStartX;
    private double _drawingDragStartY;
    private double _drawingDragOriginTx;
    private double _drawingDragOriginTy;
    private bool _drawingDragMoved;
    private DateTime _lastDrawingHandleTapUtc;
#if WINDOWS
    private Microsoft.UI.Xaml.UIElement? _drawingDragHandleNative;
    private uint? _drawingDragPointerId;
#elif ANDROID
    private Android.Views.View? _drawingDragHandleNative;
#endif
    private volatile bool _isPdfStrokeInProgress;
    private bool _activeGestureIsEraser;
    private bool _eraserRecordedUndoForGesture;
    private bool _strokeLimitNoticeShownForGesture;
    private string _pdfInkColorKey = PdfDrawingEngine.DefaultColorKey;
    private float _pdfInkWidthPt = PdfDrawingEngine.DefaultWidthPt;
    private int _activeStrokePageNumber;
    private double _activeStrokePageWidth = 595.28;
    private double _activeStrokePageHeight = 841.89;
    private List<PdfDrawingPoint>? _activeStrokePoints;
    private List<PdfInkStroke>? _activeGestureSegments;
    private int _activeGesturePointCount;
    private CancellationTokenSource? _pdfDrawingSaveCts;
    private string? _pdfDrawingBookId;
    private int _pdfDrawingRevision;

#if !WINDOWS
    // Render-thread exclusive scratch buffers to avoid allocations and lock contention during GL frames.
    private readonly List<PdfDrawingPoint> _renderActivePointsBuffer = new(256);
    private readonly List<PdfInkStroke> _renderActiveSegmentsBuffer = new(4);
    private readonly SKPaint _skiaInkPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
        IsAntialias = true
    };
#else
    private Microsoft.UI.Xaml.Controls.Canvas? _windowsDrawingCanvas;
    private Microsoft.UI.Xaml.Shapes.Polyline? _windowsLivePolyline;
    private readonly List<Microsoft.UI.Xaml.Shapes.Polyline> _windowsFrozenLivePolylines = [];
    private bool _windowsDrawingSyncQueued;
    private string? _lastWindowsDrawingKey;
#endif

    internal bool IsPdfDrawingMode => _isPdfDrawingMode;
    internal bool IsPdfStrokeInProgress => _isPdfStrokeInProgress;
    internal int ActivePdfStrokePointCount
    {
        get
        {
            lock (_pdfDrawingLock)
            {
                return _activeGesturePointCount;
            }
        }
    }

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

        var dragGripLabel = new Label
        {
            Text = "⋮⋮",
            TextColor = Color.FromArgb("#A99FC8"),
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            VerticalTextAlignment = TextAlignment.Center,
            InputTransparent = true
        };
        _pdfDrawingStatusLabel = new Label
        {
            Text = "Modo lápiz activo",
            TextColor = Color.FromArgb("#E9D5FF"),
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            VerticalTextAlignment = TextAlignment.Center,
            InputTransparent = true
        };
        _pdfDrawingStatusDot = new BoxView
        {
            WidthRequest = 10,
            HeightRequest = 10,
            CornerRadius = 5,
            Color = Color.FromArgb("#C084FC"),
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true
        };
        var statusPill = new Border
        {
            BackgroundColor = Color.FromArgb("#1E272142"),
            Stroke = Color.FromArgb("#3A2F5E"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 11 },
            Padding = new Thickness(9, 6),
            MinimumHeightRequest = 38,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Center,
            Content = new HorizontalStackLayout
            {
                Spacing = 6,
                VerticalOptions = LayoutOptions.Center,
                InputTransparent = true,
                Children = { dragGripLabel, _pdfDrawingStatusDot, _pdfDrawingStatusLabel }
            }
        };
        SemanticProperties.SetDescription(statusPill, "Arrastra para mover el menú de herramientas de dibujo. Doble toque para centrar.");
        ToolTipProperties.SetText(statusPill, "Arrastra para mover el menú (doble clic para centrar)");
        AttachDrawingToolbarDragHandle(statusPill);
        PdfDrawingToolbar.SizeChanged += (_, _) => ClampDrawingToolbarTranslation();

        var wrapItemMargin = new Thickness(0, 0, 6, 4);

        _pdfPencilToolButton = CreateToolButton("Lápiz", "nebula_pencil.png", "Usar herramienta lápiz", (_, _) =>
        {
            _isPdfEraserActive = false;
            SyncPdfDrawingToolbarUi();
        });
        _pdfPencilToolButton.Margin = wrapItemMargin;

        _pdfEraserToolButton = CreateToolButton("Borrador", "nebula_eraser.png", "Usar borrador de trazos", (_, _) =>
        {
            _isPdfEraserActive = true;
            SyncPdfDrawingToolbarUi();
        });
        _pdfEraserToolButton.Margin = wrapItemMargin;

        _pdfUndoDrawingButton = CreateToolButton("", "nebula_undo.png", "Deshacer último trazo (Ctrl+Z)", (_, _) => UndoPdfDrawing());
        _pdfUndoDrawingButton.Margin = wrapItemMargin;

        _pdfRedoDrawingButton = CreateToolButton("", "nebula_redo.png", "Rehacer trazo (Ctrl+Y)", (_, _) => RedoPdfDrawing());
        _pdfRedoDrawingButton.Margin = wrapItemMargin;

        _pdfClearDrawingButton = CreateToolButton("Borrar", "nebula_trash.png", "Eliminar todos los trazos de esta página",
            async (_, _) => await ClearCurrentPageDrawingsAsync());
        _pdfClearDrawingButton.Margin = wrapItemMargin;

        _pdfCollapseDrawingButton = CreateToolButton("▼ Compactar", null, "Compactar menú de herramientas",
            (_, _) => TogglePdfDrawingToolbarCollapsed());

        _pdfExitDrawingButton = CreateToolButton("Salir", "nebula_close.png", "Salir del modo lápiz (Esc)", (_, _) => ExitPdfDrawingMode());
        _pdfExitDrawingButton.BackgroundColor = Color.FromArgb("#7C3AED");
        _pdfExitDrawingButton.BorderColor = Color.FromArgb("#C084FC");

        PdfDrawingStatusHost.Content = statusPill;
        PdfDrawingCollapseHost.Content = _pdfCollapseDrawingButton;
        PdfDrawingExitHost.Content = _pdfExitDrawingButton;

        PdfDrawingHeaderRow.Children.Add(_pdfPencilToolButton);
        PdfDrawingHeaderRow.Children.Add(_pdfEraserToolButton);
        PdfDrawingHeaderRow.Children.Add(_pdfUndoDrawingButton);
        PdfDrawingHeaderRow.Children.Add(_pdfRedoDrawingButton);
        PdfDrawingHeaderRow.Children.Add(_pdfClearDrawingButton);

        for (var i = 0; i < PdfDrawingEngine.Palette.Count; i++)
        {
            var opt = PdfDrawingEngine.Palette[i];
            var isLastColor = i == PdfDrawingEngine.Palette.Count - 1;
            var swatch = new Button
            {
                WidthRequest = 30,
                HeightRequest = 30,
                MinimumWidthRequest = 30,
                MinimumHeightRequest = 30,
                CornerRadius = 15,
                Padding = 0,
                Margin = new Thickness(0, 0, isLastColor ? 10 : 6, 4),
                BackgroundColor = Color.FromArgb(opt.Hex),
                BorderColor = Color.FromArgb("#3A2F5E"),
                BorderWidth = 1.5
            };
            SemanticProperties.SetDescription(swatch, $"Color de lápiz {opt.Label}");
            ToolTipProperties.SetText(swatch, $"Color {opt.Label}");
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
            btn.HeightRequest = 32;
            btn.MinimumHeightRequest = 32;
            btn.Padding = new Thickness(8, 2);
            btn.Margin = wrapItemMargin;
            _pdfInkThicknessButtons[opt.WidthPt] = btn;
            PdfDrawingStyleRow.Children.Add(btn);
        }

        SyncPdfDrawingToolbarUi();
    }

    private void OnPdfDrawingModeClicked(object? sender, EventArgs e)
    {
        if (ViewModel?.SupportsVisualAnnotations != true || ViewModel.IsReadingLocked) return;
        if (_isPdfDrawingMode) ExitPdfDrawingMode();
        else EnterPdfDrawingMode();
    }

    internal void EnterPdfDrawingMode()
    {
        if (ViewModel?.SupportsVisualAnnotations != true || ViewModel.IsReadingLocked) return;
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
        _isPdfDrawingToolbarCollapsed = false;
        PdfDrawingToolbar.IsVisible = true;
        EnsurePageDrawingLoaded(ViewModel.CurrentPageIndex + 1);
        UpdateDrawingToolbarLayout(Width, Height);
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
        _isPdfDrawingToolbarCollapsed = false;
        if (PdfDrawingToolbar != null) PdfDrawingToolbar.IsVisible = false;
        _ = FlushPendingPdfDrawingSavesAsync();
        UpdatePdfOcrControls();
        InvalidateCanvasSurface();
    }

    private void TogglePdfDrawingToolbarCollapsed()
    {
        _isPdfDrawingToolbarCollapsed = !_isPdfDrawingToolbarCollapsed;
        UpdateDrawingToolbarLayout(Width, Height);
        SyncPdfDrawingToolbarUi();
    }

    private void UpdateDrawingToolbarLayout(double viewportWidth, double viewportHeight)
    {
        if (PdfDrawingToolbar == null || PdfDrawingToolsBody == null || PdfDrawingToolbarStack == null)
        {
            return;
        }

#if ANDROID
        var safeLeft = _safeInsets.Left;
        var safeRight = _safeInsets.Right;
        var safeBottom = _safeInsets.Bottom;
#else
        var safeLeft = 0d;
        var safeRight = 0d;
        var safeBottom = 0d;
#endif
        var effectiveWidth = viewportWidth > 0 ? viewportWidth : 420;
        var availableWidth = Math.Max(220, effectiveWidth - safeLeft - safeRight - 20);
        var isNarrow = availableWidth < 460;

        PdfDrawingToolbar.Margin = new Thickness(10 + safeLeft, 0, 10 + safeRight, 12 + safeBottom);
        PdfDrawingToolbar.MaximumWidthRequest = availableWidth;
        PdfDrawingToolsBody.IsVisible = !_isPdfDrawingToolbarCollapsed;

        if (_isPdfDrawingToolbarCollapsed)
        {
            PdfDrawingToolbar.HorizontalOptions = LayoutOptions.Center;
            PdfDrawingToolbar.WidthRequest = -1;
            PdfDrawingToolbar.Padding = new Thickness(10, 6);
            PdfDrawingToolbarStack.Spacing = 0;
        }
        else
        {
            const double maxExpandedWidth = 520;
            if (availableWidth <= maxExpandedWidth)
            {
                PdfDrawingToolbar.HorizontalOptions = LayoutOptions.Fill;
                PdfDrawingToolbar.WidthRequest = -1;
            }
            else
            {
                PdfDrawingToolbar.HorizontalOptions = LayoutOptions.Center;
                PdfDrawingToolbar.WidthRequest = maxExpandedWidth;
            }

            PdfDrawingToolbar.Padding = isNarrow ? new Thickness(8, 7) : new Thickness(10, 8);
            PdfDrawingToolbarStack.Spacing = 6;
        }

        if (_pdfCollapseDrawingButton != null)
        {
            var collapseText = _isPdfDrawingToolbarCollapsed
                ? (isNarrow ? "▲" : "▲ Expandir")
                : (isNarrow ? "▼" : "▼ Compactar");
            var collapseDesc = _isPdfDrawingToolbarCollapsed
                ? "Expandir menú de herramientas de dibujo"
                : "Compactar menú de herramientas de dibujo";
            _pdfCollapseDrawingButton.Text = collapseText;
            _pdfCollapseDrawingButton.WidthRequest = isNarrow ? 40 : -1;
            _pdfCollapseDrawingButton.Padding = isNarrow ? new Thickness(6, 4) : new Thickness(10, 4);
            SemanticProperties.SetDescription(_pdfCollapseDrawingButton, collapseDesc);
            ToolTipProperties.SetText(_pdfCollapseDrawingButton, collapseDesc);
        }

        if (_pdfExitDrawingButton != null)
        {
            _pdfExitDrawingButton.Text = isNarrow ? string.Empty : "Salir";
            _pdfExitDrawingButton.WidthRequest = isNarrow ? 40 : -1;
            _pdfExitDrawingButton.Padding = isNarrow ? new Thickness(8) : new Thickness(9, 4);
        }

        var compactToolPad = isNarrow ? new Thickness(7, 4) : new Thickness(9, 4);
        if (_pdfPencilToolButton != null) _pdfPencilToolButton.Padding = compactToolPad;
        if (_pdfEraserToolButton != null) _pdfEraserToolButton.Padding = compactToolPad;
        if (_pdfClearDrawingButton != null) _pdfClearDrawingButton.Padding = compactToolPad;

        SyncDrawingStatusText(isNarrow);
        ClampDrawingToolbarTranslation();
    }

    private void ResetDrawingToolbarPosition()
    {
        _drawingToolbarTx = 0;
        _drawingToolbarTy = 0;
        ClampDrawingToolbarTranslation();
    }

    private void ClampDrawingToolbarTranslation()
    {
        if (PdfDrawingToolbar == null || Width <= 0 || Height <= 0) return;

#if ANDROID
        var safeLeft = _safeInsets.Left;
        var safeTop = _safeInsets.Top;
        var safeRight = _safeInsets.Right;
        var safeBottom = _safeInsets.Bottom;
#else
        var safeLeft = 0d;
        var safeTop = 0d;
        var safeRight = 0d;
        var safeBottom = 0d;
#endif
        var toolbarW = PdfDrawingToolbar.Width;
        var toolbarH = PdfDrawingToolbar.Height;
        if (toolbarW <= 0 || toolbarH <= 0)
        {
            PdfDrawingToolbar.TranslationX = _drawingToolbarTx;
            PdfDrawingToolbar.TranslationY = _drawingToolbarTy;
            return;
        }

        var (clampedX, clampedY) = PdfDrawingEngine.ClampToolbarTranslation(
            _drawingToolbarTx,
            _drawingToolbarTy,
            Width,
            Height,
            toolbarW,
            toolbarH,
            PdfDrawingToolbar.X,
            PdfDrawingToolbar.Y,
            safeLeft,
            safeTop,
            safeRight,
            safeBottom,
            edgePadding: 8);

        _drawingToolbarTx = clampedX;
        _drawingToolbarTy = clampedY;
        PdfDrawingToolbar.TranslationX = clampedX;
        PdfDrawingToolbar.TranslationY = clampedY;
    }

    private void AttachDrawingToolbarDragHandle(View handle)
    {
        void BindPlatformDrag()
        {
#if WINDOWS
            if (_drawingDragHandleNative != null)
            {
                _drawingDragHandleNative.PointerPressed -= OnWindowsToolbarDragPressed;
                _drawingDragHandleNative.PointerMoved -= OnWindowsToolbarDragMoved;
                _drawingDragHandleNative.PointerReleased -= OnWindowsToolbarDragEnded;
                _drawingDragHandleNative.PointerCanceled -= OnWindowsToolbarDragEnded;
                _drawingDragHandleNative.PointerCaptureLost -= OnWindowsToolbarDragEnded;
                _drawingDragHandleNative = null;
            }
            if (handle.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement uiElement)
            {
                _drawingDragHandleNative = uiElement;
                uiElement.PointerPressed += OnWindowsToolbarDragPressed;
                uiElement.PointerMoved += OnWindowsToolbarDragMoved;
                uiElement.PointerReleased += OnWindowsToolbarDragEnded;
                uiElement.PointerCanceled += OnWindowsToolbarDragEnded;
                uiElement.PointerCaptureLost += OnWindowsToolbarDragEnded;
            }
#elif ANDROID
            if (_drawingDragHandleNative != null)
            {
                _drawingDragHandleNative.Touch -= OnAndroidToolbarDragTouch;
                _drawingDragHandleNative = null;
            }
            if (handle.Handler?.PlatformView is Android.Views.View nativeView)
            {
                _drawingDragHandleNative = nativeView;
                nativeView.Touch += OnAndroidToolbarDragTouch;
            }
#endif
        }

        handle.HandlerChanged += (_, _) => BindPlatformDrag();
        BindPlatformDrag();
    }

#if WINDOWS
    private void OnWindowsToolbarDragPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is not Microsoft.UI.Xaml.UIElement handleElement) return;
        var root = Content?.Handler?.PlatformView as Microsoft.UI.Xaml.UIElement;
        var pt = e.GetCurrentPoint(root);
        if (!pt.Properties.IsLeftButtonPressed && e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
            return;

        _drawingToolbarDragging = true;
        _drawingDragMoved = false;
        _drawingDragPointerId = e.Pointer.PointerId;
        _drawingDragStartX = pt.Position.X;
        _drawingDragStartY = pt.Position.Y;
        _drawingDragOriginTx = _drawingToolbarTx;
        _drawingDragOriginTy = _drawingToolbarTy;
        handleElement.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnWindowsToolbarDragMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_drawingToolbarDragging || (_drawingDragPointerId.HasValue && e.Pointer.PointerId != _drawingDragPointerId.Value))
            return;
        var root = Content?.Handler?.PlatformView as Microsoft.UI.Xaml.UIElement;
        var pt = e.GetCurrentPoint(root);
        var dx = pt.Position.X - _drawingDragStartX;
        var dy = pt.Position.Y - _drawingDragStartY;
        if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4) _drawingDragMoved = true;
        _drawingToolbarTx = _drawingDragOriginTx + dx;
        _drawingToolbarTy = _drawingDragOriginTy + dy;
        ClampDrawingToolbarTranslation();
        e.Handled = true;
    }

    private void OnWindowsToolbarDragEnded(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_drawingToolbarDragging) return;
        _drawingToolbarDragging = false;
        _drawingDragPointerId = null;
        if (sender is Microsoft.UI.Xaml.UIElement handleElement)
            handleElement.ReleasePointerCapture(e.Pointer);
        if (!_drawingDragMoved)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastDrawingHandleTapUtc).TotalMilliseconds < 380)
            {
                _lastDrawingHandleTapUtc = DateTime.MinValue;
                ResetDrawingToolbarPosition();
            }
            else
            {
                _lastDrawingHandleTapUtc = now;
            }
        }
        e.Handled = true;
    }
#elif ANDROID
    private void OnAndroidToolbarDragTouch(object? sender, Android.Views.View.TouchEventArgs e)
    {
        var motion = e.Event;
        if (motion == null) return;
        var density = Math.Max(1f, DipToPixelScale());
        switch (motion.ActionMasked)
        {
            case Android.Views.MotionEventActions.Down:
                _drawingToolbarDragging = true;
                _drawingDragMoved = false;
                _drawingDragStartX = motion.RawX / density;
                _drawingDragStartY = motion.RawY / density;
                _drawingDragOriginTx = _drawingToolbarTx;
                _drawingDragOriginTy = _drawingToolbarTy;
                e.Handled = true;
                break;
            case Android.Views.MotionEventActions.Move:
                if (_drawingToolbarDragging)
                {
                    var dx = motion.RawX / density - _drawingDragStartX;
                    var dy = motion.RawY / density - _drawingDragStartY;
                    if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4) _drawingDragMoved = true;
                    _drawingToolbarTx = _drawingDragOriginTx + dx;
                    _drawingToolbarTy = _drawingDragOriginTy + dy;
                    ClampDrawingToolbarTranslation();
                    e.Handled = true;
                }
                break;
            case Android.Views.MotionEventActions.Up:
            case Android.Views.MotionEventActions.Cancel:
                if (_drawingToolbarDragging && motion.ActionMasked == Android.Views.MotionEventActions.Up && !_drawingDragMoved)
                {
                    var now = DateTime.UtcNow;
                    if ((now - _lastDrawingHandleTapUtc).TotalMilliseconds < 380)
                    {
                        _lastDrawingHandleTapUtc = DateTime.MinValue;
                        ResetDrawingToolbarPosition();
                    }
                    else
                    {
                        _lastDrawingHandleTapUtc = now;
                    }
                }
                _drawingToolbarDragging = false;
                e.Handled = true;
                break;
        }
    }
#endif

    private void SyncDrawingStatusText(bool isNarrow)
    {
        if (_pdfDrawingStatusLabel != null)
        {
            if (_isPdfDrawingToolbarCollapsed || isNarrow)
            {
                _pdfDrawingStatusLabel.Text = _isPdfEraserActive ? "Borrador" : "Lápiz";
            }
            else
            {
                _pdfDrawingStatusLabel.Text = _isPdfEraserActive ? "Borrador activo" : "Modo lápiz activo";
            }
        }

        if (_pdfDrawingStatusDot != null)
        {
            _pdfDrawingStatusDot.Color = _isPdfEraserActive
                ? Color.FromArgb("#C084FC")
                : Color.FromArgb(PdfDrawingEngine.GetColor(_pdfInkColorKey).Hex);
        }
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

        var isNarrow = (Width > 0 ? Width : 420) < 480;
        SyncDrawingStatusText(isNarrow);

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
        lock (_pdfDrawingLock)
        {
            return _pdfDrawingCache.TryGetValue(ViewModel.CurrentPageIndex + 1, out var state) ? state : null;
        }
    }

    private PdfPageDrawingState GetOrCreatePageDrawingState(int pageNumber, double pageWidth, double pageHeight)
    {
        List<PdfPageDrawingState>? evictedDirty = null;
        PdfPageDrawingState result;
        lock (_pdfDrawingLock)
        {
            if (_pdfDrawingCache.TryGetValue(pageNumber, out var existing))
            {
                TouchDrawingLruLocked(pageNumber);
                if (pageWidth > 0 && pageHeight > 0 && existing.Strokes.Count == 0)
                {
                    existing.PageWidth = pageWidth;
                    existing.PageHeight = pageHeight;
                }
                return existing;
            }
            result = new PdfPageDrawingState(pageNumber,
                pageWidth > 0 ? pageWidth : 595.28,
                pageHeight > 0 ? pageHeight : 841.89);
            _pdfDrawingCache[pageNumber] = result;
            TouchDrawingLruLocked(pageNumber);
            evictedDirty = EvictDrawingCacheIfNeededLocked();
        }
        if (evictedDirty != null)
        {
            foreach (var dirty in evictedDirty)
                _ = PersistPageDrawingStateAsync(dirty);
        }
        return result;
    }

    private void TouchDrawingLruLocked(int pageNumber)
    {
        _pdfDrawingLru.Remove(pageNumber);
        _pdfDrawingLru.AddLast(pageNumber);
    }

    private List<PdfPageDrawingState>? EvictDrawingCacheIfNeededLocked()
    {
        List<PdfPageDrawingState>? evictedDirty = null;
        var currentPage = ViewModel != null ? ViewModel.CurrentPageIndex + 1 : -1;
        while (_pdfDrawingCache.Count > PdfDrawingEngine.MaxCachedPages && _pdfDrawingLru.First != null)
        {
            var oldest = _pdfDrawingLru.First.Value;
            if (oldest == currentPage || (_isPdfStrokeInProgress && oldest == _activeStrokePageNumber))
            {
                _pdfDrawingLru.RemoveFirst();
                _pdfDrawingLru.AddLast(oldest);
                break;
            }
            if (_pdfDrawingCache.TryGetValue(oldest, out var state) && state.IsDirty)
            {
                evictedDirty ??= [];
                evictedDirty.Add(state);
            }
            _pdfDrawingLru.RemoveFirst();
            _pdfDrawingCache.Remove(oldest);
        }
        return evictedDirty;
    }

    private void ResetPdfDrawingCacheIfBookChanged()
    {
        var bookId = ViewModel?.SupportsVisualAnnotations == true ? ViewModel.CurrentBook!.Id : null;
        if (string.Equals(_pdfDrawingBookId, bookId, StringComparison.Ordinal)) return;
        _ = FlushPendingPdfDrawingSavesAsync();
        lock (_pdfDrawingLock)
        {
            _pdfDrawingCache.Clear();
            _pdfDrawingLru.Clear();
            _pdfDrawingLoadingPages.Clear();
            _visiblePdfPageRects.Clear();
            _pdfDrawingBookId = bookId;
            _pdfDrawingRevision++;
        }
    }

    private void EnsurePageDrawingLoaded(int pageNumber)
    {
        ResetPdfDrawingCacheIfBookChanged();
        if (_pdfDatabase == null || ViewModel?.CurrentBook is not { } book || !book.Format.IsVisualReaderFormat() || pageNumber < 1)
            return;
        lock (_pdfDrawingLock)
        {
            if (_pdfDrawingCache.TryGetValue(pageNumber, out var existing) && existing.LoadedFromDb)
            {
                TouchDrawingLruLocked(pageNumber);
                return;
            }
            if (!_pdfDrawingLoadingPages.Add(pageNumber)) return;
        }
        var bookId = book.Id;
        _ = LoadPageDrawingAsync(bookId, pageNumber);
    }

    private async Task LoadPageDrawingAsync(string bookId, int pageNumber)
    {
        try
        {
            if (_pdfDatabase == null) return;
            var saved = await _pdfDatabase.GetPdfPageDrawingAsync(bookId, pageNumber).ConfigureAwait(false);
            IReadOnlyList<PdfInkStroke>? deserialized = saved != null
                ? PdfDrawingEngine.DeserializeStrokes(saved.StrokesJson)
                : null;
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                lock (_pdfDrawingLock)
                {
                    _pdfDrawingLoadingPages.Remove(pageNumber);
                }
                if (AppLifetime.IsShuttingDown || !string.Equals(_pdfDrawingBookId, bookId, StringComparison.Ordinal))
                    return;
                var state = GetOrCreatePageDrawingState(pageNumber,
                    saved?.PageWidth ?? (_pdfTextMap?.Width ?? 595.28),
                    saved?.PageHeight ?? (_pdfTextMap?.Height ?? 841.89));
                lock (_pdfDrawingLock)
                {
                    if (!state.IsDirty && saved != null && deserialized != null)
                    {
                        state.PageWidth = saved.PageWidth;
                        state.PageHeight = saved.PageHeight;
                        state.Strokes = [.. deserialized];
                        state.RefreshRenderSnapshot();
                    }
                    state.LoadedFromDb = true;
                    _pdfDrawingRevision++;
                }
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
            MainThread.BeginInvokeOnMainThread(() =>
            {
                lock (_pdfDrawingLock)
                {
                    _pdfDrawingLoadingPages.Remove(pageNumber);
                }
            });
        }
    }

    private (int PageNumber, SKRect Dest, double PageWidth, double PageHeight)? ResolveDrawingTargetAt(float pixelX, float pixelY)
    {
        if (ViewModel?.SupportsVisualAnnotations != true || CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0)
            return null;
        var safeZoom = Math.Max(0.01f, _zoom);
        var worldX = (pixelX - CanvasPixelWidth / 2f - _panX) / safeZoom + CanvasPixelWidth / 2f;
        var worldY = (pixelY - CanvasPixelHeight / 2f - _panY) / safeZoom + CanvasPixelHeight / 2f;

        lock (_pdfDrawingLock)
        {
            foreach (var (pageIndex, rect) in _visiblePdfPageRects)
            {
                if (rect.IsEmpty) continue;
                if (worldX >= rect.Left && worldX <= rect.Right && worldY >= rect.Top && worldY <= rect.Bottom)
                {
                    var pageNumber = pageIndex + 1;
                    var (pw, ph) = ResolvePdfPageMetricsLocked(pageIndex, rect);
                    return (pageNumber, rect, pw, ph);
                }
            }
            if (!_pdfCurrentRect.IsEmpty)
            {
                var idx = ViewModel.CurrentPageIndex;
                var (pw, ph) = ResolvePdfPageMetricsLocked(idx, _pdfCurrentRect);
                return (idx + 1, _pdfCurrentRect, pw, ph);
            }
        }
        return null;
    }

    private (double PageWidth, double PageHeight) ResolvePdfPageMetricsLocked(int pageIndex, SKRect rect)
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
        if (!_isPdfDrawingMode || ViewModel?.SupportsVisualAnnotations != true || ViewModel.IsReadingLocked)
            return false;
        var target = ResolveDrawingTargetAt(pixelX, pixelY);
        if (target == null) return false;

        StopFlingInertia();
        var (pageNumber, dest, pageW, pageH) = target.Value;
        var state = GetOrCreatePageDrawingState(pageNumber, pageW, pageH);
        var isEraser = forceEraser || _isPdfEraserActive;

        double statePageW;
        double statePageH;
        lock (_pdfDrawingLock)
        {
            state.LoadedFromDb = true;
            statePageW = state.PageWidth;
            statePageH = state.PageHeight;
            if (!isEraser && state.Strokes.Count >= PdfDrawingEngine.MaxStrokesPerPage)
            {
                _isPdfStrokeInProgress = false;
                goto LimitReached;
            }
            _activeStrokePageNumber = pageNumber;
            _activeStrokePageWidth = statePageW;
            _activeStrokePageHeight = statePageH;
            _activeGestureIsEraser = isEraser;
            _eraserRecordedUndoForGesture = false;
            _strokeLimitNoticeShownForGesture = false;
            _activeGesturePointCount = 0;
            _activeGestureSegments = null;
            _isPdfStrokeInProgress = true;
        }

        var (pdfX, pdfY) = PdfSelectionGeometry.ScreenToPdf(pixelX, pixelY,
            CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
            dest.Left, dest.Top, dest.Width, dest.Height,
            statePageW, statePageH);

        if (isEraser)
        {
            ApplyPdfEraserAt(state, dest, pdfX, pdfY);
            return true;
        }

        lock (_pdfDrawingLock)
        {
            var points = new List<PdfDrawingPoint>(64);
            if (PdfDrawingEngine.TryAppendPoint(points, pdfX, pdfY, statePageW, statePageH, minDistancePt: 0))
                _activeGesturePointCount = 1;
            _activeStrokePoints = points;
        }
#if WINDOWS
        BeginWindowsLivePolyline(dest, statePageW, statePageH, pdfX, pdfY);
#else
        InvalidateCanvasSurface();
#endif
        return true;

    LimitReached:
        ShowPdfStatus("Límite de trazos alcanzado en esta página.", autoHideSeconds: 3);
        return false;
    }

    internal bool MovePdfDrawingStroke(float pixelX, float pixelY, bool invalidate = true)
    {
        if (!_isPdfStrokeInProgress) return false;
        if (CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0) return false;

        SKRect dest;
        int activePage;
        double pageW;
        double pageH;
        bool isEraser;
        lock (_pdfDrawingLock)
        {
            if (!_isPdfStrokeInProgress) return false;
            activePage = _activeStrokePageNumber;
            pageW = _activeStrokePageWidth;
            pageH = _activeStrokePageHeight;
            isEraser = _activeGestureIsEraser;
            if (!_visiblePdfPageRects.TryGetValue(activePage - 1, out dest) || dest.IsEmpty)
                dest = _pdfCurrentRect;
        }
        if (dest.IsEmpty) return false;

        var (pdfX, pdfY) = PdfSelectionGeometry.ScreenToPdf(pixelX, pixelY,
            CanvasPixelWidth, CanvasPixelHeight, _zoom, _panX, _panY,
            dest.Left, dest.Top, dest.Width, dest.Height,
            pageW, pageH);

        if (isEraser)
        {
            PdfPageDrawingState? eraserState;
            lock (_pdfDrawingLock)
            {
                _pdfDrawingCache.TryGetValue(activePage, out eraserState);
            }
            if (eraserState != null)
                return ApplyPdfEraserAt(eraserState, dest, pdfX, pdfY);
            return false;
        }

        PdfAppendPointStatus status;
        PdfDrawingPoint clampedPt;
#if WINDOWS
        List<PdfDrawingPoint>? simplifiedSnapshot = null;
        PdfDrawingPoint? splitBridgePoint = null;
#endif
        var showLimitNotice = false;

        lock (_pdfDrawingLock)
        {
            if (!_isPdfStrokeInProgress || _activeStrokePoints == null) return false;
            status = PdfDrawingEngine.TryAppendPointWithContinuation(
                _activeStrokePoints, pdfX, pdfY, pageW, pageH, out clampedPt);

            if (status == PdfAppendPointStatus.Ignored)
                return false;

            if (status == PdfAppendPointStatus.Appended)
            {
                _activeGesturePointCount++;
            }
            else if (status == PdfAppendPointStatus.AppendedAfterSimplify)
            {
                _activeGesturePointCount++;
#if WINDOWS
                simplifiedSnapshot = [.. _activeStrokePoints];
#endif
            }
            else if (status == PdfAppendPointStatus.SplitRequired)
            {
                var committedSoFar = (_pdfDrawingCache.TryGetValue(activePage, out var pageState) ? pageState.Strokes.Count : 0)
                    + (_activeGestureSegments?.Count ?? 0);

                if (committedSoFar < PdfDrawingEngine.MaxStrokesPerPage - 1)
                {
                    var lastPoint = _activeStrokePoints[^1];
                    var completedPoints = PdfDrawingEngine.SimplifyPoints(_activeStrokePoints, PdfDrawingEngine.CommitSimplifyEpsilonPt);
                    _activeGestureSegments ??= [];
                    _activeGestureSegments.Add(new PdfInkStroke(_pdfInkColorKey, _pdfInkWidthPt, completedPoints));

                    _activeStrokePoints = new List<PdfDrawingPoint>(64) { lastPoint, clampedPt };
                    _activeGesturePointCount++;
#if WINDOWS
                    splitBridgePoint = lastPoint;
#endif
                }
                else
                {
                    // Page is at MaxStrokesPerPage: adaptively simplify in place so drawing stays responsive and never crashes.
                    var compacted = PdfDrawingEngine.SimplifyPoints(_activeStrokePoints, PdfDrawingEngine.LiveSimplifyEpsilonPt * 2.5);
                    if (compacted.Count >= PdfDrawingEngine.MaxPointsPerStroke)
                    {
                        var halved = new List<PdfDrawingPoint>(compacted.Count / 2 + 2);
                        for (var i = 0; i < compacted.Count - 1; i += 2)
                            halved.Add(compacted[i]);
                        halved.Add(compacted[^1]);
                        compacted = halved;
                    }
                    _activeStrokePoints.Clear();
                    _activeStrokePoints.AddRange(compacted);
                    _activeStrokePoints.Add(clampedPt);
                    _activeGesturePointCount++;
#if WINDOWS
                    simplifiedSnapshot = [.. _activeStrokePoints];
#endif
                    if (!_strokeLimitNoticeShownForGesture)
                    {
                        _strokeLimitNoticeShownForGesture = true;
                        showLimitNotice = true;
                    }
                }
            }
        }

        if (showLimitNotice)
            ShowPdfStatus("Página con muchos trazos: simplificando trazo automáticamente.", autoHideSeconds: 3);

#if WINDOWS
        if (splitBridgePoint != null)
            SplitWindowsLivePolyline(dest, pageW, pageH, splitBridgePoint, clampedPt);
        else if (simplifiedSnapshot != null)
            RebuildWindowsLivePolyline(dest, pageW, pageH, simplifiedSnapshot);
        else
            AppendWindowsLivePolylinePoint(dest, pageW, pageH, clampedPt.X, clampedPt.Y);
#else
        if (invalidate)
            InvalidateCanvasSurface();
#endif
        return true;
    }

    internal void EndPdfDrawingStroke(bool cancel = false)
    {
        if (!_isPdfStrokeInProgress) return;

        bool wasEraser;
        List<PdfDrawingPoint>? points;
        List<PdfInkStroke>? splitSegments;
        int pageNumber;
        string colorKey;
        float widthPt;
        lock (_pdfDrawingLock)
        {
            if (!_isPdfStrokeInProgress) return;
            _isPdfStrokeInProgress = false;
            wasEraser = _activeGestureIsEraser;
            _activeGestureIsEraser = false;
            _eraserRecordedUndoForGesture = false;
            _strokeLimitNoticeShownForGesture = false;
            points = _activeStrokePoints;
            _activeStrokePoints = null;
            splitSegments = _activeGestureSegments;
            _activeGestureSegments = null;
            _activeGesturePointCount = 0;
            pageNumber = _activeStrokePageNumber;
            colorKey = _pdfInkColorKey;
            widthPt = _pdfInkWidthPt;
        }

        if (wasEraser)
        {
            SyncPdfDrawingToolbarUi();
            return;
        }

#if WINDOWS
        ClearWindowsLivePolyline();
#endif
        var committed = false;
        if (!cancel && ((points is { Count: > 0 }) || (splitSegments is { Count: > 0 })))
        {
            lock (_pdfDrawingLock)
            {
                if (_pdfDrawingCache.TryGetValue(pageNumber, out var state))
                {
                    var hasAny = false;
                    var finalPoints = points is { Count: > 0 }
                        ? PdfDrawingEngine.SimplifyPoints(points, PdfDrawingEngine.CommitSimplifyEpsilonPt)
                        : null;
                    if ((splitSegments is { Count: > 0 }) || (finalPoints is { Count: > 0 }))
                    {
                        state.History.RecordBeforeChange(state.Strokes);
                        if (splitSegments != null)
                        {
                            foreach (var seg in splitSegments)
                            {
                                if (state.Strokes.Count >= PdfDrawingEngine.MaxStrokesPerPage) break;
                                state.Strokes.Add(seg);
                                hasAny = true;
                            }
                        }
                        if (finalPoints is { Count: > 0 } && state.Strokes.Count < PdfDrawingEngine.MaxStrokesPerPage)
                        {
                            state.Strokes.Add(new PdfInkStroke(colorKey, widthPt, finalPoints));
                            hasAny = true;
                        }
                        if (hasAny)
                        {
                            state.RefreshRenderSnapshot();
                            state.IsDirty = true;
                            _pdfDrawingRevision++;
                            committed = true;
                        }
                    }
                }
            }
        }
        if (committed)
            ScheduleDebouncedPdfDrawingSave();

        SyncPdfDrawingToolbarUi();
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfDrawings(force: true);
#endif
    }

    private bool ApplyPdfEraserAt(PdfPageDrawingState state, SKRect dest, double pdfX, double pdfY)
    {
        var scale = Math.Max(0.5f, DipToPixelScale());
        var pxPerPt = Math.Max(0.1, dest.Width / Math.Max(1.0, state.PageWidth) * _zoom);
        var radiusPt = Math.Clamp(16.0 * scale / pxPerPt, 6.0, 48.0);
        bool removedAny;
        lock (_pdfDrawingLock)
        {
            var (remaining, removed) = PdfDrawingEngine.EraseAt(state.Strokes, pdfX, pdfY, radiusPt);
            removedAny = removed;
            if (!removedAny) return false;

            if (!_eraserRecordedUndoForGesture)
            {
                state.History.RecordBeforeChange(state.Strokes);
                _eraserRecordedUndoForGesture = true;
            }
            state.Strokes = remaining;
            state.RefreshRenderSnapshot();
            state.IsDirty = true;
            _pdfDrawingRevision++;
        }
        ScheduleDebouncedPdfDrawingSave();
        SyncPdfDrawingToolbarUi();
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfDrawings(force: true);
#endif
        return true;
    }

    internal bool UndoPdfDrawing()
    {
        if (!_isPdfDrawingMode || GetCurrentPageDrawingStateIfLoaded() is not { } state) return false;
        lock (_pdfDrawingLock)
        {
            var previous = state.History.Undo(state.Strokes);
            if (previous == null) return false;
            state.Strokes = previous;
            state.RefreshRenderSnapshot();
            state.IsDirty = true;
            _pdfDrawingRevision++;
        }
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
        lock (_pdfDrawingLock)
        {
            var next = state.History.Redo(state.Strokes);
            if (next == null) return false;
            state.Strokes = next;
            state.RefreshRenderSnapshot();
            state.IsDirty = true;
            _pdfDrawingRevision++;
        }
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
        if (GetCurrentPageDrawingStateIfLoaded() is not { } state) return;
        int strokeCount;
        lock (_pdfDrawingLock)
        {
            strokeCount = state.Strokes.Count;
        }
        if (strokeCount == 0) return;
        if (!await NebulaDialog.ShowConfirmAsync(this, "Borrar dibujos de la página",
                $"¿Eliminar los {strokeCount} trazo(s) de la página {state.PageNumber}?",
                "Eliminar", "Cancelar", isDestructive: true, icon: "nebula_trash.png"))
            return;
        lock (_pdfDrawingLock)
        {
            state.History.RecordBeforeChange(state.Strokes);
            state.Strokes = [];
            state.RefreshRenderSnapshot();
            state.IsDirty = true;
            _pdfDrawingRevision++;
        }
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
        PdfPageDrawingState[] dirtyStates;
        lock (_pdfDrawingLock)
        {
            dirtyStates = _pdfDrawingCache.Values.Where(s => s.IsDirty).ToArray();
        }
        foreach (var state in dirtyStates)
            await PersistPageDrawingStateAsync(state);
    }

    private async Task PersistPageDrawingStateAsync(PdfPageDrawingState state)
    {
        if (_pdfDatabase == null) return;
        string? bookId;
        PdfInkStroke[] strokesSnapshot;
        double pageWidth;
        double pageHeight;
        int pageNumber;
        lock (_pdfDrawingLock)
        {
            bookId = _pdfDrawingBookId;
            if (string.IsNullOrWhiteSpace(bookId)) return;
            state.IsDirty = false;
            strokesSnapshot = state.RenderSnapshot;
            pageWidth = state.PageWidth;
            pageHeight = state.PageHeight;
            pageNumber = state.PageNumber;
        }
        var json = await Task.Run(() => PdfDrawingEngine.SerializeStrokes(strokesSnapshot)).ConfigureAwait(false);
        var model = new PdfPageDrawing
        {
            Id = PdfPageDrawing.CreateId(bookId, pageNumber),
            BookId = bookId,
            PageNumber = pageNumber,
            PageWidth = pageWidth,
            PageHeight = pageHeight,
            StrokeCount = strokesSnapshot.Length,
            StrokesJson = json,
            UpdatedAtUtc = DateTime.UtcNow
        };
        try
        {
            if (strokesSnapshot.Length == 0)
                await _pdfDatabase.DeletePdfPageDrawingAsync(bookId, pageNumber).ConfigureAwait(false);
            else
                await _pdfDatabase.SavePdfPageDrawingAsync(model).ConfigureAwait(false);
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
        lock (_pdfDrawingLock)
        {
            _pdfDrawingCache.Clear();
            _pdfDrawingLru.Clear();
            _pdfDrawingLoadingPages.Clear();
            _pdfDrawingRevision++;
        }
        if (ViewModel?.SupportsVisualAnnotations == true)
            EnsurePageDrawingLoaded(ViewModel.CurrentPageIndex + 1);
        InvalidateCanvasSurface();
#if WINDOWS
        SyncWindowsPdfDrawings(force: true);
#endif
        await Task.CompletedTask;
    }

    private void BeginRenderVisiblePdfPageRects()
    {
        lock (_pdfDrawingLock)
        {
            _visiblePdfPageRects.Clear();
        }
    }

    private void DrawPdfPageStrokes(SKCanvas canvas, int pageIndex, SKRect destination)
    {
        if (ViewModel?.SupportsVisualAnnotations != true) return;
        var pageNumber = pageIndex + 1;
        var needsLoad = false;

#if !WINDOWS
        PdfInkStroke[]? committedStrokes = null;
        double statePageWidth = 0;
        double statePageHeight = 0;
        var hasActiveStroke = false;
        var hasActiveSegments = false;
        double activePageW = 0;
        double activePageH = 0;
        string activeColor = PdfDrawingEngine.DefaultColorKey;
        float activeWidth = PdfDrawingEngine.DefaultWidthPt;

        _renderActivePointsBuffer.Clear();
        _renderActiveSegmentsBuffer.Clear();

        lock (_pdfDrawingLock)
        {
            _visiblePdfPageRects[pageIndex] = destination;
            if (_pdfDrawingCache.TryGetValue(pageNumber, out var state))
            {
                if (!state.LoadedFromDb && !_pdfDrawingLoadingPages.Contains(pageNumber))
                    needsLoad = true;
                if (state.RenderSnapshot.Length > 0)
                {
                    committedStrokes = state.RenderSnapshot;
                    statePageWidth = state.PageWidth;
                    statePageHeight = state.PageHeight;
                }
            }
            else if (!_pdfDrawingLoadingPages.Contains(pageNumber))
            {
                needsLoad = true;
            }

            if (_isPdfStrokeInProgress && !_activeGestureIsEraser && _activeStrokePageNumber == pageNumber)
            {
                activePageW = _activeStrokePageWidth;
                activePageH = _activeStrokePageHeight;
                activeColor = _pdfInkColorKey;
                activeWidth = _pdfInkWidthPt;

                if (_activeGestureSegments is { Count: > 0 })
                {
                    _renderActiveSegmentsBuffer.AddRange(_activeGestureSegments);
                    hasActiveSegments = true;
                }
                if (_activeStrokePoints is { Count: > 0 })
                {
                    _renderActivePointsBuffer.AddRange(_activeStrokePoints);
                    hasActiveStroke = true;
                }
            }
        }

        if (needsLoad && !AppLifetime.IsShuttingDown)
            MainThread.BeginInvokeOnMainThread(() => EnsurePageDrawingLoaded(pageNumber));

        if (committedStrokes != null)
        {
            foreach (var stroke in committedStrokes)
                DrawSkiaInkStroke(canvas, destination, statePageWidth, statePageHeight,
                    stroke.ColorKey, stroke.WidthPt, stroke.Points);
        }
        if (hasActiveSegments)
        {
            foreach (var seg in _renderActiveSegmentsBuffer)
                DrawSkiaInkStroke(canvas, destination, activePageW, activePageH,
                    seg.ColorKey, seg.WidthPt, seg.Points);
        }
        if (hasActiveStroke)
        {
            DrawSkiaInkStroke(canvas, destination, activePageW, activePageH,
                activeColor, activeWidth, _renderActivePointsBuffer);
        }
#else
        lock (_pdfDrawingLock)
        {
            _visiblePdfPageRects[pageIndex] = destination;
            if (!_pdfDrawingCache.TryGetValue(pageNumber, out var state) || !state.LoadedFromDb)
                needsLoad = !_pdfDrawingLoadingPages.Contains(pageNumber);
        }
        if (needsLoad && !AppLifetime.IsShuttingDown)
            MainThread.BeginInvokeOnMainThread(() => EnsurePageDrawingLoaded(pageNumber));
        ScheduleWindowsPdfDrawingSync();
#endif
    }

#if !WINDOWS
    private void DrawSkiaInkStroke(SKCanvas canvas, SKRect dest, double pageWidth, double pageHeight,
        string colorKey, float widthPt, IReadOnlyList<PdfDrawingPoint> points)
    {
        if (points.Count == 0 || pageWidth <= 0 || pageHeight <= 0 || dest.Width <= 0 || dest.Height <= 0)
            return;
        var colorOpt = PdfDrawingEngine.GetColor(colorKey);
        var strokePx = Math.Max(1.2f, (float)(widthPt / pageWidth * dest.Width));
        if (!float.IsFinite(strokePx)) return;

        var paint = _skiaInkPaint;
        paint.Color = new SKColor(colorOpt.R, colorOpt.G, colorOpt.B, 235);
        paint.StrokeWidth = strokePx;

        float ToX(double pdfX) => dest.Left + (float)(pdfX / pageWidth * dest.Width);
        float ToY(double pdfY) => dest.Top + (float)((pageHeight - pdfY) / pageHeight * dest.Height);

        if (points.Count == 1)
        {
            var cx = ToX(points[0].X);
            var cy = ToY(points[0].Y);
            if (!float.IsFinite(cx) || !float.IsFinite(cy)) return;
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawCircle(cx, cy, strokePx * 0.5f, paint);
            paint.Style = SKPaintStyle.Stroke;
            return;
        }

        paint.Style = SKPaintStyle.Stroke;
        using var builder = new SKPathBuilder();
        var x0 = ToX(points[0].X);
        var y0 = ToY(points[0].Y);
        if (!float.IsFinite(x0) || !float.IsFinite(y0)) return;
        builder.MoveTo(x0, y0);
        for (var i = 1; i < points.Count - 1; i++)
        {
            var x1 = ToX(points[i].X);
            var y1 = ToY(points[i].Y);
            var x2 = ToX(points[i + 1].X);
            var y2 = ToY(points[i + 1].Y);
            if (!float.IsFinite(x1) || !float.IsFinite(y1) || !float.IsFinite(x2) || !float.IsFinite(y2))
                continue;
            builder.QuadTo(x1, y1, (x1 + x2) * 0.5f, (y1 + y2) * 0.5f);
        }
        var last = points[^1];
        var lx = ToX(last.X);
        var ly = ToY(last.Y);
        if (float.IsFinite(lx) && float.IsFinite(ly))
            builder.LineTo(lx, ly);
        using var path = builder.Detach();
        if (path != null)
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

    private Microsoft.UI.Xaml.Shapes.Polyline CreateWindowsInkPolyline(SKRect dest, double pageW, string colorKey, float widthPt)
    {
        var colorOpt = PdfDrawingEngine.GetColor(colorKey);
        return new Microsoft.UI.Xaml.Shapes.Polyline
        {
            Stroke = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Windows.UI.Color.FromArgb(235, colorOpt.R, colorOpt.G, colorOpt.B)),
            StrokeThickness = PdfStrokeWidthToWindowsDip(dest, pageW, widthPt),
            StrokeStartLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            StrokeEndLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            StrokeLineJoin = Microsoft.UI.Xaml.Media.PenLineJoin.Round,
            IsHitTestVisible = false
        };
    }

    private void BeginWindowsLivePolyline(SKRect dest, double pageW, double pageH, double pdfX, double pdfY)
    {
        PdfDrawingHost.IsVisible = true;
        var canvas = EnsureWindowsDrawingCanvas();
        if (canvas == null) return;
        ClearWindowsLivePolyline();
        var pt = PdfPointToWindowsDip(dest, pageW, pageH, pdfX, pdfY);
        var poly = CreateWindowsInkPolyline(dest, pageW, _pdfInkColorKey, _pdfInkWidthPt);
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

    private void RebuildWindowsLivePolyline(SKRect dest, double pageW, double pageH, IReadOnlyList<PdfDrawingPoint> points)
    {
        if (_windowsLivePolyline == null) return;
        var collection = _windowsLivePolyline.Points;
        collection.Clear();
        foreach (var p in points)
            collection.Add(PdfPointToWindowsDip(dest, pageW, pageH, p.X, p.Y));
        if (collection.Count == 1)
        {
            var only = collection[0];
            collection.Add(new Windows.Foundation.Point(only.X + 0.2, only.Y + 0.2));
        }
    }

    private void SplitWindowsLivePolyline(SKRect dest, double pageW, double pageH, PdfDrawingPoint bridgePoint, PdfDrawingPoint nextPoint)
    {
        var canvas = EnsureWindowsDrawingCanvas();
        if (canvas == null) return;
        if (_windowsLivePolyline != null)
            _windowsFrozenLivePolylines.Add(_windowsLivePolyline);

        var poly = CreateWindowsInkPolyline(dest, pageW, _pdfInkColorKey, _pdfInkWidthPt);
        poly.Points.Add(PdfPointToWindowsDip(dest, pageW, pageH, bridgePoint.X, bridgePoint.Y));
        poly.Points.Add(PdfPointToWindowsDip(dest, pageW, pageH, nextPoint.X, nextPoint.Y));
        canvas.Children.Add(poly);
        _windowsLivePolyline = poly;
    }

    private void ClearWindowsLivePolyline()
    {
        if (_windowsDrawingCanvas != null)
        {
            if (_windowsLivePolyline != null)
                _windowsDrawingCanvas.Children.Remove(_windowsLivePolyline);
            foreach (var frozen in _windowsFrozenLivePolylines)
                _windowsDrawingCanvas.Children.Remove(frozen);
        }
        _windowsLivePolyline = null;
        _windowsFrozenLivePolylines.Clear();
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
        if (vm?.SupportsVisualAnnotations != true || CanvasPixelWidth <= 0 || CanvasPixelHeight <= 0)
        {
            if (_windowsDrawingCanvas != null && _windowsDrawingCanvas.Children.Count > 0)
                _windowsDrawingCanvas.Children.Clear();
            _windowsLivePolyline = null;
            _windowsFrozenLivePolylines.Clear();
            PdfDrawingHost.IsVisible = false;
            _lastWindowsDrawingKey = null;
            return;
        }

        var hasAnyStrokes = _windowsLivePolyline != null || _windowsFrozenLivePolylines.Count > 0;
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
        var frozenPolys = _windowsFrozenLivePolylines.Count > 0 ? _windowsFrozenLivePolylines.ToArray() : null;
        canvas.Children.Clear();

        foreach (var (pageIndex, rect) in _visiblePdfPageRects)
        {
            if (rect.IsEmpty || !_pdfDrawingCache.TryGetValue(pageIndex + 1, out var state) || state.Strokes.Count == 0)
                continue;
            foreach (var stroke in state.Strokes)
            {
                if (stroke.Points.Count == 0) continue;
                var poly = CreateWindowsInkPolyline(rect, state.PageWidth, stroke.ColorKey, stroke.WidthPt);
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

        if (frozenPolys != null)
        {
            foreach (var frozen in frozenPolys)
                canvas.Children.Add(frozen);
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
        _windowsFrozenLivePolylines.Clear();
        if (PdfDrawingHost != null) PdfDrawingHost.IsVisible = false;
#endif
    }
}
