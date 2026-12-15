using NebulaReader.Models;
using NebulaReader.Services;
using NebulaReader.ViewModels;
using SkiaSharp;
using SkiaSharp.Views.Maui;

namespace NebulaReader.Views;

/// <summary>
/// Renderizado SkiaSharp de páginas (simple, doble página, desplazamiento vertical continuo),
/// filtros visuales reutilizables, placeholders y resaltado OCR sobre el lienzo.
/// </summary>
public partial class ReaderPage
{
    private const float PageGapPx = 16.0f;
    private static readonly SKSamplingOptions HighQualitySampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);
    private static readonly SKSamplingOptions FastGestureSampling = new(SKFilterMode.Linear, SKMipmapMode.None);
    private static readonly float[] AdaptiveDarkThemeMatrix = ReadingTextStyle.BuildDarkPageColorMatrix();
    private static readonly float[] SepiaMatrix =
    [
        0.393f, 0.769f, 0.189f, 0.00f, -0.04f,
        0.349f, 0.686f, 0.168f, 0.00f, -0.05f,
        0.272f, 0.534f, 0.131f, 0.00f, -0.08f,
        0.000f, 0.000f, 0.000f, 1.00f,  0.00f
    ];
    // Atenuador nocturno cálido OLED: reduce brillo y luz azul de páginas blancas sin invertir colores.
    private static readonly float[] OledWarmDimMatrix =
    [
        0.76f, 0.00f, 0.00f, 0.00f, 0.00f,
        0.00f, 0.70f, 0.00f, 0.00f, 0.00f,
        0.00f, 0.00f, 0.60f, 0.00f, 0.00f,
        0.00f, 0.00f, 0.00f, 1.00f, 0.00f
    ];

    // Instancias reutilizables para evitar asignaciones GC por frame
    private static readonly SKPaint NightInvertPaint = new()
    {
        ColorFilter = SKColorFilter.CreateColorMatrix(AdaptiveDarkThemeMatrix)
    };
    private static readonly SKPaint SepiaPaint = new()
    {
        ColorFilter = SKColorFilter.CreateColorMatrix(SepiaMatrix)
    };
    private static readonly SKPaint OledWarmDimPaint = new()
    {
        ColorFilter = SKColorFilter.CreateColorMatrix(OledWarmDimMatrix)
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
#if !WINDOWS
    private static readonly SKPaint OcrHighlightFillPaint = new()
    {
        Color = new SKColor(255, 212, 67, 88),
        Style = SKPaintStyle.Fill
    };
    private static readonly SKPaint OcrHighlightBorderPaint = new()
    {
        Color = new SKColor(255, 198, 40, 220),
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 2f,
        IsAntialias = true
    };
#endif

    private float _lastCurrentPageFittedHeight;
    private float _lastPrevPageFittedHeight;
    private SKRect _activeContentBounds;
    private PdfOcrResult? _ocrHighlight;
    private int _ocrHighlightOffset;
    private int _ocrHighlightLength;
    private double _ocrHighlightPageWidth;
    private double _ocrHighlightPageHeight;

    private SKSamplingOptions CurrentSampling => _isActivelyInteracting ? FastGestureSampling : HighQualitySampling;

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
        var rectangle = new SKRect(left, top, right, bottom);
        canvas.DrawRect(rectangle, OcrHighlightFillPaint);
        canvas.DrawRect(rectangle, OcrHighlightBorderPaint);
#endif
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

        var backgroundColor = vm?.VisualFilter switch
        {
            ReaderVisualFilter.NightInvert => new SKColor(
                ReadingTextStyle.DarkCanvasR,
                ReadingTextStyle.DarkCanvasG,
                ReadingTextStyle.DarkCanvasB),
            ReaderVisualFilter.OledWarmDim => new SKColor(0x08, 0x07, 0x0E),
            _ => new SKColor(0x12, 0x10, 0x1E)
        };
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

        // En PDF original, Modo oscuro aplica el tema oscuro (#121018 / #EAE5F1) preservando el matiz;
        // si "No aplicar filtro a imágenes" está activo, las ilustraciones del PDF se restauran sin filtro
        // y en cómic/manga (páginas que son imágenes) se omite el filtro sobre las páginas.
        var filterPaint = vm.CurrentBook?.Format == BookFormat.Pdf
            ? vm.VisualFilter switch
            {
                ReaderVisualFilter.OledWarmDim => OledWarmDimPaint,
                ReaderVisualFilter.NightInvert => NightInvertPaint,
                _ => null
            }
            : (vm.IsPreserveImagesInFilterEnabled ? null : GetCachedFilterPaint(vm.VisualFilter));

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

        if (vm.IsDoublePageActive)
        {
            var spread = vm.GetCurrentSpread();
            if (spread.SecondaryPageIndex is { } secondIndex)
            {
                var gap = GetSpreadGapPx(canvasWidth);
                var halfWidth = (canvasWidth - gap) / 2f;
                var leftIndex = vm.IsRightToLeftManga ? secondIndex : spread.PrimaryPageIndex;
                var rightIndex = vm.IsRightToLeftManga ? spread.PrimaryPageIndex : secondIndex;
                var leftAspect = vm.GetExpectedAspectRatio(leftIndex);
                var rightAspect = vm.GetExpectedAspectRatio(rightIndex);
                var leftAligned = CalculateSpreadHalfRect(1000f, 1000f * leftAspect, 0f, halfWidth, canvasHeight, vm.PageFitMode, alignRightToSpine: true);
                var rightAligned = CalculateSpreadHalfRect(1000f, 1000f * rightAspect, halfWidth + gap, halfWidth, canvasHeight, vm.PageFitMode, alignRightToSpine: false);
                _activeContentBounds = SKRect.Union(leftAligned, rightAligned);
                return;
            }

            var soloAspect = vm.GetExpectedAspectRatio(spread.PrimaryPageIndex);
            _activeContentBounds = CalculateFittedRect(1000f, 1000f * soloAspect, 0, 0, canvasWidth, canvasHeight, vm.PageFitMode);
            return;
        }

        var aspect = vm.GetExpectedAspectRatio(vm.CurrentPageIndex);
        _activeContentBounds = CalculateFittedRect(1000f, 1000f * aspect, 0, 0, canvasWidth, canvasHeight, vm.PageFitMode);
    }

    private static SKPaint? GetCachedFilterPaint(ReaderVisualFilter filter)
    {
        return filter switch
        {
            ReaderVisualFilter.OledWarmDim => OledWarmDimPaint,
            ReaderVisualFilter.NightInvert => NightInvertPaint,
            ReaderVisualFilter.Sepia => SepiaPaint,
            _ => null
        };
    }

    private void DrawSurfaceBitmapOrImage(SKCanvas canvas, SKImage? image, SKBitmap bitmap, SKRect dest, SKPaint? paint, SKRect? sourceRect = null)
    {
        if (sourceRect is { } src)
        {
#if ANDROID
            if (image != null)
            {
                canvas.DrawImage(image, src, dest, CurrentSampling, paint);
                return;
            }
#endif
            canvas.DrawBitmap(bitmap, src, dest, CurrentSampling, paint);
            return;
        }

#if ANDROID
        if (image != null)
        {
            canvas.DrawImage(image, dest, CurrentSampling, paint);
            return;
        }
#endif
        canvas.DrawBitmap(bitmap, dest, CurrentSampling, paint);
    }

    private void DrawPreservedPdfImages(
        SKCanvas canvas,
        ReaderViewModel vm,
        int pageIndex,
        SKImage? image,
        SKBitmap bitmap,
        SKPaint? appliedFilterPaint,
        SKRect? cropSourceRect,
        SKRect fullPageOverlayDest)
    {
        if (appliedFilterPaint == null ||
            !vm.IsPreserveImagesInFilterEnabled ||
            vm.CurrentBook?.Format != BookFormat.Pdf)
        {
            return;
        }

        if (!vm.TryGetPdfImageRegions(pageIndex, out var regions) || regions.Count == 0)
        {
            return;
        }

        for (var i = 0; i < regions.Count; i++)
        {
            if (PdfImageRegionCache.TryMapImageRegion(
                regions[i],
                bitmap.Width,
                bitmap.Height,
                cropSourceRect,
                fullPageOverlayDest,
                out var imgSrc,
                out var imgDest))
            {
                DrawSurfaceBitmapOrImage(canvas, image, bitmap, imgDest, paint: null, sourceRect: imgSrc);
            }
        }
    }

    private void DrawSinglePage(SKCanvas canvas, ReaderViewModel vm, int pageIndex, float canvasWidth, float canvasHeight, SKPaint? paint)
    {
        vm.RequestPageLoadIfNeeded(pageIndex);

        if (!vm.TryDrawCachedPage(pageIndex, preferredFitWidthPx: null, (image, bitmap) =>
        {
            var normCrop = vm.GetNormalizedSmartCropRect(pageIndex, bitmap);
            var hasCrop = vm.IsSmartCropMarginsEnabled && normCrop != PageMarginCropper.FullNormalizedRect;
            var srcRect = hasCrop ? PageMarginCropper.ToPixelRect(normCrop, bitmap.Width, bitmap.Height) : (SKRect?)null;
            var fitW = srcRect?.Width ?? bitmap.Width;
            var fitH = srcRect?.Height ?? bitmap.Height;
            var dest = CalculateFittedRect(fitW, fitH, 0, 0, canvasWidth, canvasHeight, vm.PageFitMode);
            _activeContentBounds = dest;
            DrawSurfaceBitmapOrImage(canvas, image, bitmap, dest, paint, srcRect);
            var overlayDest = hasCrop ? PageMarginCropper.ExpandDestinationToFullPage(dest, normCrop) : dest;
            DrawPreservedPdfImages(canvas, vm, pageIndex, image, bitmap, paint, srcRect, overlayDest);
            DrawOcrHighlight(canvas, pageIndex, overlayDest);
            DrawPdfTextOverlays(canvas, pageIndex, overlayDest);
        }))
        {
            var fallbackRect = CalculateFittedRect(1000f, 1000f * vm.GetExpectedAspectRatio(pageIndex), 0, 0, canvasWidth, canvasHeight, vm.PageFitMode);
            _activeContentBounds = fallbackRect;
            DrawPlaceholderCard(canvas, pageIndex, fallbackRect.Left, fallbackRect.Top, fallbackRect.Width, fallbackRect.Height);
        }
    }

    private void DrawDoublePageSpread(SKCanvas canvas, ReaderViewModel vm, float canvasWidth, float canvasHeight, SKPaint? paint)
    {
        var spread = vm.GetCurrentSpread();
        var currentIndex = spread.PrimaryPageIndex;
        var nextIndex = spread.SecondaryPageIndex ?? -1;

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
            var normCrop = vm.GetNormalizedSmartCropRect(pageIndex, bitmap);
            var hasCrop = vm.IsSmartCropMarginsEnabled && normCrop != PageMarginCropper.FullNormalizedRect;
            var srcRect = hasCrop ? PageMarginCropper.ToPixelRect(normCrop, bitmap.Width, bitmap.Height) : (SKRect?)null;
            var fitW = srcRect?.Width ?? bitmap.Width;
            var fitH = srcRect?.Height ?? bitmap.Height;
            result = CalculateSpreadHalfRect(fitW, fitH, slotX, slotWidth, canvasHeight, vm.PageFitMode, alignRightToSpine);
            DrawSurfaceBitmapOrImage(canvas, image, bitmap, result, paint, srcRect);
            var overlayDest = hasCrop ? PageMarginCropper.ExpandDestinationToFullPage(result, normCrop) : result;
            DrawPreservedPdfImages(canvas, vm, pageIndex, image, bitmap, paint, srcRect, overlayDest);
            DrawOcrHighlight(canvas, pageIndex, overlayDest);
            DrawPdfTextOverlays(canvas, pageIndex, overlayDest);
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
                    var normCrop = vm.GetNormalizedSmartCropRect(pageIdx, bitmap);
                    var hasCrop = vm.IsSmartCropMarginsEnabled && normCrop != PageMarginCropper.FullNormalizedRect;
                    var srcRect = hasCrop ? PageMarginCropper.ToPixelRect(normCrop, bitmap.Width, bitmap.Height) : (SKRect?)null;
                    var fitW = srcRect?.Width ?? bitmap.Width;
                    var fitH = srcRect?.Height ?? bitmap.Height;
                    var aspect = fitH / Math.Max(1f, fitW);
                    var actualSize = GetContinuousPageSize(vm, pageIdx, canvasWidth, canvasHeight, aspect);
                    currentSlotWidth = actualSize.Width;
                    currentSlotHeight = actualSize.Height;
                    widestPageWidth = Math.Max(widestPageWidth, currentSlotWidth);

                    if (pageIdx == current)
                    {
                        _lastCurrentPageFittedHeight = currentSlotHeight;
                    }

                    var x = (canvasWidth - currentSlotWidth) / 2f;
                    var dest = new SKRect(x, currentY, x + currentSlotWidth, currentY + currentSlotHeight);
                    DrawSurfaceBitmapOrImage(canvas, image, bitmap, dest, paint, srcRect);
                    var overlayDest = hasCrop ? PageMarginCropper.ExpandDestinationToFullPage(dest, normCrop) : dest;
                    DrawPreservedPdfImages(canvas, vm, pageIdx, image, bitmap, paint, srcRect, overlayDest);
                    DrawOcrHighlight(canvas, pageIdx, overlayDest);
                    DrawPdfTextOverlays(canvas, pageIdx, overlayDest);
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
                var normCrop = vm.GetNormalizedSmartCropRect(prevIdx, prevBitmap);
                var hasCrop = vm.IsSmartCropMarginsEnabled && normCrop != PageMarginCropper.FullNormalizedRect;
                var srcRect = hasCrop ? PageMarginCropper.ToPixelRect(normCrop, prevBitmap.Width, prevBitmap.Height) : (SKRect?)null;
                var fitW = srcRect?.Width ?? prevBitmap.Width;
                var fitH = srcRect?.Height ?? prevBitmap.Height;
                var aspect = fitH / Math.Max(1f, fitW);
                var actualSize = GetContinuousPageSize(vm, prevIdx, canvasWidth, canvasHeight, aspect);
                drawnWidth = actualSize.Width;
                drawnHeight = actualSize.Height;
                widestPageWidth = Math.Max(widestPageWidth, drawnWidth);

                var prevTopY = bottomY - drawnHeight;
                if (bottomY >= 0 && prevTopY <= canvasHeight)
                {
                    var x = (canvasWidth - drawnWidth) / 2f;
                    var prevDest = new SKRect(x, prevTopY, x + drawnWidth, bottomY);
                    DrawSurfaceBitmapOrImage(canvas, image, prevBitmap, prevDest, paint, srcRect);
                    var overlayDest = hasCrop ? PageMarginCropper.ExpandDestinationToFullPage(prevDest, normCrop) : prevDest;
                    DrawPreservedPdfImages(canvas, vm, prevIdx, image, prevBitmap, paint, srcRect, overlayDest);
                    DrawOcrHighlight(canvas, prevIdx, overlayDest);
                    DrawPdfTextOverlays(canvas, prevIdx, overlayDest);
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
}
