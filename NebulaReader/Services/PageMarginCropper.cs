using SkiaSharp;

namespace NebulaReader.Services;

/// <summary>
/// Calcula en SkiaSharp el rectángulo útil de una página recortando márgenes blancos o claros uniformes
/// (Smart Crop) con margen de seguridad y sin modificar ni duplicar el bitmap original.
/// </summary>
public static class PageMarginCropper
{
    public static readonly SKRect FullNormalizedRect = new(0f, 0f, 1f, 1f);

    /// <summary>
    /// Analiza un bitmap muestreado y devuelve las coordenadas normalizadas [0..1] del contenido útil.
    /// Si la página no tiene márgenes significativos o es uniforme, devuelve <see cref="FullNormalizedRect"/>.
    /// </summary>
    public static SKRect ComputeNormalizedContentRect(
        SKBitmap bitmap,
        int maxSamplesPerAxis = 180,
        byte brightnessThreshold = 236,
        float safetyMarginFraction = 0.015f,
        float maxCropFractionPerEdge = 0.28f)
    {
        if (bitmap == null || bitmap.Handle == IntPtr.Zero || bitmap.Width < 32 || bitmap.Height < 32)
        {
            return FullNormalizedRect;
        }

        var bounds = ComputeContentBounds(bitmap, maxSamplesPerAxis, brightnessThreshold, safetyMarginFraction, maxCropFractionPerEdge);
        return ToNormalizedRect(bounds, bitmap.Width, bitmap.Height);
    }

    public static SKRectI ComputeContentBounds(
        SKBitmap bitmap,
        int maxSamplesPerAxis = 180,
        byte brightnessThreshold = 236,
        float safetyMarginFraction = 0.015f,
        float maxCropFractionPerEdge = 0.28f)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var full = new SKRectI(0, 0, width, height);
        if (width < 32 || height < 32)
        {
            return full;
        }

        var stepX = Math.Max(1, width / Math.Max(16, maxSamplesPerAxis));
        var stepY = Math.Max(1, height / Math.Max(16, maxSamplesPerAxis));
        var sampleCols = (width + stepX - 1) / stepX;
        var sampleRows = (height + stepY - 1) / stepY;

        var rowNoiseBudget = Math.Max(0, (int)Math.Floor(sampleCols * 0.015));
        var colNoiseBudget = Math.Max(0, (int)Math.Floor(sampleRows * 0.015));

        var maxLeft = (int)Math.Floor(width * maxCropFractionPerEdge);
        var maxRight = width - 1 - maxLeft;
        var maxTop = (int)Math.Floor(height * maxCropFractionPerEdge);
        var maxBottom = height - 1 - maxTop;

        bool IsMarginPixel(SKColor c) =>
            c.Alpha < 16 || (c.Red >= brightnessThreshold && c.Green >= brightnessThreshold && c.Blue >= brightnessThreshold);

        bool RowHasContent(int y)
        {
            var nonMargin = 0;
            for (var x = 0; x < width; x += stepX)
            {
                if (!IsMarginPixel(bitmap.GetPixel(x, y)))
                {
                    nonMargin++;
                    if (nonMargin > rowNoiseBudget) return true;
                }
            }
            return false;
        }

        bool ColHasContent(int x, int yStart, int yEnd)
        {
            var nonMargin = 0;
            for (var y = yStart; y <= yEnd; y += stepY)
            {
                if (!IsMarginPixel(bitmap.GetPixel(x, y)))
                {
                    nonMargin++;
                    if (nonMargin > colNoiseBudget) return true;
                }
            }
            return false;
        }

        // 1. Borde superior
        var top = 0;
        var foundTop = false;
        for (var y = 0; y < height; y += stepY)
        {
            if (RowHasContent(y))
            {
                top = y;
                foundTop = true;
                break;
            }
        }
        if (!foundTop)
        {
            // Página completamente blanca/vacía: no recortar.
            return full;
        }

        // 2. Borde inferior
        var bottom = height - 1;
        for (var y = height - 1; y >= top; y -= stepY)
        {
            if (RowHasContent(y))
            {
                bottom = y;
                break;
            }
        }

        // 3. Borde izquierdo (limitado al rango vertical con contenido)
        var left = 0;
        for (var x = 0; x < width; x += stepX)
        {
            if (ColHasContent(x, top, bottom))
            {
                left = x;
                break;
            }
        }

        // 4. Borde derecho
        var right = width - 1;
        for (var x = width - 1; x >= left; x -= stepX)
        {
            if (ColHasContent(x, top, bottom))
            {
                right = x;
                break;
            }
        }

        // Aplicar margen de seguridad para no cortar nunca bordes de viñetas ni texto.
        var padX = Math.Max(2, (int)Math.Ceiling(width * safetyMarginFraction) + stepX);
        var padY = Math.Max(2, (int)Math.Ceiling(height * safetyMarginFraction) + stepY);

        var safeLeft = Math.Clamp(left - padX, 0, maxLeft);
        var safeTop = Math.Clamp(top - padY, 0, maxTop);
        var safeRight = Math.Clamp(right + padX + 1, maxRight + 1, width);
        var safeBottom = Math.Clamp(bottom + padY + 1, maxBottom + 1, height);

        if (safeRight - safeLeft < width * 0.4f || safeBottom - safeTop < height * 0.4f)
        {
            return full;
        }

        var croppedAreaRatio = ((double)(safeRight - safeLeft) * (safeBottom - safeTop)) / ((double)width * height);
        // Ignorar recortes insignificantes (< 2.5 % del área total).
        if (croppedAreaRatio > 0.975)
        {
            return full;
        }

        return new SKRectI(safeLeft, safeTop, safeRight, safeBottom);
    }

    public static SKRect ToNormalizedRect(SKRectI bounds, int width, int height)
    {
        if (width <= 0 || height <= 0) return FullNormalizedRect;
        var l = Math.Clamp(bounds.Left / (float)width, 0f, 1f);
        var t = Math.Clamp(bounds.Top / (float)height, 0f, 1f);
        var r = Math.Clamp(bounds.Right / (float)width, 0f, 1f);
        var b = Math.Clamp(bounds.Bottom / (float)height, 0f, 1f);
        if (r - l < 0.1f || b - t < 0.1f) return FullNormalizedRect;
        return new SKRect(l, t, r, b);
    }

    public static SKRect ToPixelRect(SKRect normalized, int bitmapWidth, int bitmapHeight)
    {
        if (bitmapWidth <= 0 || bitmapHeight <= 0)
            return SKRect.Empty;

        return new SKRect(
            Math.Clamp(normalized.Left * bitmapWidth, 0f, bitmapWidth),
            Math.Clamp(normalized.Top * bitmapHeight, 0f, bitmapHeight),
            Math.Clamp(normalized.Right * bitmapWidth, 0f, bitmapWidth),
            Math.Clamp(normalized.Bottom * bitmapHeight, 0f, bitmapHeight));
    }

    /// <summary>
    /// Dada el área de destino donde se dibuja el recorte normalizado, reconstruye el rectángulo
    /// que ocuparía la página completa para mantener alineados los overlays de texto/dibujo PDF.
    /// </summary>
    public static SKRect ExpandDestinationToFullPage(SKRect croppedDestination, SKRect normalizedCrop)
    {
        var wFrac = Math.Max(0.05f, normalizedCrop.Width);
        var hFrac = Math.Max(0.05f, normalizedCrop.Height);
        var fullWidth = croppedDestination.Width / wFrac;
        var fullHeight = croppedDestination.Height / hFrac;
        var fullLeft = croppedDestination.Left - (normalizedCrop.Left * fullWidth);
        var fullTop = croppedDestination.Top - (normalizedCrop.Top * fullHeight);
        return new SKRect(fullLeft, fullTop, fullLeft + fullWidth, fullTop + fullHeight);
    }
}
