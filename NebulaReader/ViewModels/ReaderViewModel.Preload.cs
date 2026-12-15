using System.Collections.Concurrent;
using NebulaReader.Models;
using NebulaReader.Services;
using SkiaSharp;

namespace NebulaReader.ViewModels;

/// <summary>
/// Precarga prioritaria de páginas, ventana deslizante con presupuesto de RAM,
/// escaneo de proporciones y decodificación segura de bitmaps SkiaSharp.
/// </summary>
public partial class ReaderViewModel
{
    private const int PhoneMaxDecodeDimensionPx = 2400;
    private const int DesktopMaxDecodeDimensionPx = 3600;
    private const int PdfPhoneMaxDecodeDimensionPx = 1440;
    private const int PdfDesktopMaxDecodeDimensionPx = 2000;
    private const int SpaceProbeLookaheadCount = 12;

    private readonly SemaphoreSlim _preloadSignal = new(0);
    private readonly ConcurrentDictionary<int, float> _pageAspectRatios = new();
    private readonly ConcurrentDictionary<int, SKRect> _smartCropRects = new();
    private readonly object _pageLoadSync = new();
    private readonly HashSet<int> _inFlightPages = new();
    private readonly HashSet<(int PageIndex, int WidthPx)> _inFlightFitBuilds = new();
    private volatile bool _pdfAspectScanStarted;
    private float _defaultPageAspectRatio = 1.414f;
    private int _preferredFitWidthPx;

    public float GetExpectedAspectRatio(int pageIndex)
    {
        return _pageAspectRatios.TryGetValue(pageIndex, out var ratio)
            ? ratio
            : _defaultPageAspectRatio;
    }

    public float? TryGetKnownAspectRatio(int pageIndex) =>
        _pageAspectRatios.TryGetValue(pageIndex, out var ratio) ? ratio : null;

    /// <summary>
    /// Decodifica una página del libro actual a un SKBitmap acotado para OCR local (CBZ, CBR, CB7, CBT o PDF).
    /// </summary>
    public async Task<SKBitmap?> DecodePageForOcrAsync(int pageIndex, int maxDimensionPx, CancellationToken ct = default)
    {
        var source = _bookSource;
        if (source == null || pageIndex < 0 || pageIndex >= source.PageCount)
        {
            return null;
        }

        if (source is PdfBookSource pdfSource)
        {
            return await pdfSource.GetPageBitmapAsync(pageIndex, maxDimensionPx, ct).ConfigureAwait(false);
        }

        await using var stream = await source.GetPageStreamAsync(pageIndex, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return await Task.Run(() => DecodeAndScaleSafe(stream, maxDimensionPx), ct).ConfigureAwait(false);
    }

    public SKRect GetNormalizedSmartCropRect(int pageIndex, SKBitmap bitmap)
    {
        if (!IsSmartCropMarginsEnabled)
        {
            return PageMarginCropper.FullNormalizedRect;
        }

        return _smartCropRects.GetOrAdd(pageIndex, _ => PageMarginCropper.ComputeNormalizedContentRect(bitmap));
    }

    public SKRect? TryGetCachedSmartCropRect(int pageIndex) =>
        IsSmartCropMarginsEnabled && _smartCropRects.TryGetValue(pageIndex, out var rect)
            ? rect
            : null;

    public void SetPreferredFitWidthPx(int fitWidthPx)
    {
        if (fitWidthPx > 64)
        {
            _preferredFitWidthPx = fitWidthPx;
        }
    }

    public bool TryDrawCachedPage(int pageIndex, Action<SKBitmap> drawAction)
    {
        if (CurrentBook == null || (uint)pageIndex >= (uint)TotalPages)
        {
            return false;
        }

        return _pageCacheService.TryDrawBitmap(CurrentBook.Id, pageIndex, drawAction);
    }

    public bool TryDrawCachedPage(int pageIndex, int? preferredFitWidthPx, Action<SKImage?, SKBitmap> drawAction)
    {
        var book = CurrentBook;
        if (book == null || (uint)pageIndex >= (uint)TotalPages)
        {
            return false;
        }

        var drawn = _pageCacheService.TryDrawPage(book.Id, pageIndex, preferredFitWidthPx, (image, bitmap) =>
        {
            drawAction(image, bitmap);

            // Si en modo CPU la imagen origen es mucho mayor al ancho mostrado, generar copia 1:1 en segundo plano
            if (preferredFitWidthPx is > 64 && bitmap.Width > preferredFitWidthPx.Value * 1.15f)
            {
                ScheduleFittedBitmapCreation(book.Id, pageIndex, preferredFitWidthPx.Value);
            }
        });

        return drawn;
    }

    private void ScheduleFittedBitmapCreation(string bookId, int pageIndex, int targetWidthPx)
    {
        if (targetWidthPx <= 64) return;

        var key = (pageIndex, targetWidthPx);
        lock (_pageLoadSync)
        {
            if (_inFlightFitBuilds.Contains(key)) return;
            _inFlightFitBuilds.Add(key);
        }

        _ = Task.Run(() =>
        {
            try
            {
                using var pin = _pageCacheService.TryPinBitmap(bookId, pageIndex, out var pinnedBitmap);
                if (pin == null || pinnedBitmap == null) return;

                var fitted = CreateFittedBitmapSafe(pinnedBitmap, targetWidthPx);
                if (fitted != null)
                {
                    _pageCacheService.SetFittedBitmap(bookId, pageIndex, fitted, targetWidthPx);
                }
            }
            catch
            {
                // Ignorar si la página fue expulsada antes de completar el reescalado
            }
            finally
            {
                lock (_pageLoadSync)
                {
                    _inFlightFitBuilds.Remove(key);
                }
            }
        });
    }

    private static SKBitmap? CreateFittedBitmapSafe(SKBitmap sourceBitmap, int targetWidthPx)
    {
        if (sourceBitmap.Handle == IntPtr.Zero || sourceBitmap.Width <= targetWidthPx * 1.15f)
        {
            return null;
        }

        var scale = targetWidthPx / (double)sourceBitmap.Width;
        var targetHeight = Math.Max(1, (int)Math.Round(sourceBitmap.Height * scale));
        var info = new SKImageInfo(targetWidthPx, targetHeight, sourceBitmap.ColorType, sourceBitmap.AlphaType);
        return sourceBitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    public void RequestPageLoadIfNeeded(int pageIndex)
    {
        var book = CurrentBook;
        if (book == null || _bookSource == null || (uint)pageIndex >= (uint)TotalPages)
        {
            return;
        }

        var (minKeep, maxKeep) = GetKeepWindowRange(CurrentPageIndex);
        if (pageIndex < minKeep || pageIndex > maxKeep)
        {
            return;
        }

        if (_pageCacheService.ContainsPage(book.Id, pageIndex))
        {
            return;
        }

        SignalPreloadWorker();
    }

    private (int Behind, int Ahead) GetWindowBounds()
    {
        var isPhone = IsPhoneDevice();
        if (IsContinuousVertical)
        {
            return isPhone ? (2, 5) : (3, 7);
        }

        if (IsDoublePageActive)
        {
            return isPhone ? (2, 4) : (2, 5);
        }

        return isPhone ? (1, 3) : (2, 4);
    }

    private (int MinKeep, int MaxKeep) GetKeepWindowRange(int center)
    {
        var (behind, ahead) = GetWindowBounds();
        var maxIdx = Math.Max(0, TotalPages - 1);
        return (Math.Max(0, center - behind), Math.Min(maxIdx, center + ahead));
    }

    private void SignalPreloadWorker()
    {
        try
        {
            if (_preloadSignal.CurrentCount == 0)
            {
                _preloadSignal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Señal ya pendiente para procesar el siguiente lote
        }
    }

    private void StartPreloadWorker(BookItem book, IBookSource source, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                var nextBitmapPage = FindNextPageToPreload(book.Id);
                if (nextBitmapPage >= 0)
                {
                    await EnsurePageDecodedAsync(book.Id, source, nextBitmapPage, ct).ConfigureAwait(false);
                }

                // El escaneo completo de proporciones PDF solo hace falta en lectura continua;
                // evitarlo en vista normal/doble elimina contención sobre _renderLock/_renderGate al pasar páginas.
                if (IsContinuousVertical
                    && !_pdfAspectScanStarted
                    && source is ISkiaBookSource skiaSource
                    && AreInitialVisiblePagesCached(book.Id))
                {
                    _pdfAspectScanStarted = true;
                    _ = LoadPdfAspectRatiosAsync(skiaSource, ct);
                }

                if (nextBitmapPage >= 0)
                {
                    continue;
                }

                if (source is not ISkiaBookSource)
                {
                    var probePage = FindNextSpaceToProbe();
                    if (probePage >= 0)
                    {
                        await ProbePageAspectRatioAsync(source, probePage, ct).ConfigureAwait(false);
                        continue;
                    }
                }

                try
                {
                    await _preloadSignal.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }, ct);
    }

    private bool AreInitialVisiblePagesCached(string bookId)
    {
        if (TotalPages <= 0) return true;

        var center = Math.Clamp(CurrentPageIndex, 0, TotalPages - 1);
        if (!_pageCacheService.ContainsPage(bookId, center))
        {
            return false;
        }

        if (IsDoublePageActive && center + 1 < TotalPages && !_pageCacheService.ContainsPage(bookId, center + 1))
        {
            return false;
        }

        return true;
    }

    private async Task LoadPdfAspectRatiosAsync(ISkiaBookSource skiaSource, CancellationToken ct)
    {
        try
        {
            var ratios = await skiaSource.GetPageAspectRatiosAsync(ct).ConfigureAwait(false);
            if (ratios == null || ratios.Length == 0 || ct.IsCancellationRequested)
            {
                return;
            }

            double sum = 0;
            var count = 0;
            for (var i = 0; i < ratios.Length; i++)
            {
                var clamped = Math.Clamp(ratios[i], 0.25f, 4.5f);
                _pageAspectRatios[i] = clamped;
                if (count < 24)
                {
                    sum += clamped;
                    count++;
                }
            }

            if (count > 0)
            {
                _defaultPageAspectRatio = (float)(sum / count);
            }

            RaisePageContentReady();
        }
        catch (OperationCanceledException)
        {
            // Cancelado al cerrar o cambiar libro
        }
        catch
        {
            // Si el PDF no entrega métricas rápidas, se usarán los bitmaps al decodificarse
        }
    }

    private int FindNextPageToPreload(string bookId)
    {
        var total = TotalPages;
        if (total <= 0) return -1;

        var center = Math.Clamp(CurrentPageIndex, 0, total - 1);
        var (minKeep, maxKeep) = GetKeepWindowRange(center);
        var dir = _lastNavigationDirection >= 0 ? 1 : -1;

        if (IsCandidateNeeded(bookId, center)) return center;

        if (IsDoublePageActive && center + 1 <= maxKeep && IsCandidateNeeded(bookId, center + 1))
        {
            return center + 1;
        }

        // Si el presupuesto de RAM del caché está cerca del tope, pausar precarga especulativa
        // para evitar ciclos de expulsión/re-decodificación continua.
        if (_pageCacheService.CurrentCachedBytes >= (_pageCacheService.MaxCachedBytes * 85) / 100)
        {
            return -1;
        }

        // Prioriza los próximos 2 pasos en la dirección de lectura antes de rellenar páginas anteriores.
        var maxStep = Math.Max(center - minKeep, maxKeep - center);
        var forwardLead = Math.Min(maxStep, IsDoublePageActive ? 3 : 2);
        for (var step = 1; step <= forwardLead; step++)
        {
            var forward = center + (step * dir);
            if (forward >= minKeep && forward <= maxKeep && IsCandidateNeeded(bookId, forward))
            {
                return forward;
            }
        }

        for (var step = 1; step <= maxStep; step++)
        {
            var forward = center + (step * dir);
            if (forward >= minKeep && forward <= maxKeep && IsCandidateNeeded(bookId, forward))
            {
                return forward;
            }

            var backward = center - (step * dir);
            if (backward >= minKeep && backward <= maxKeep && IsCandidateNeeded(bookId, backward))
            {
                return backward;
            }
        }

        return -1;
    }

    private int FindNextSpaceToProbe()
    {
        var total = TotalPages;
        if (total <= 0) return -1;

        var center = Math.Clamp(CurrentPageIndex, 0, total - 1);
        var (_, maxKeep) = GetKeepWindowRange(center);
        var start = Math.Min(total - 1, maxKeep + 1);
        var end = Math.Min(total - 1, maxKeep + SpaceProbeLookaheadCount);

        for (var i = start; i <= end; i++)
        {
            if (!_pageAspectRatios.ContainsKey(i))
            {
                return i;
            }
        }

        return -1;
    }

    private bool IsCandidateNeeded(string bookId, int pageIndex)
    {
        if (_pageCacheService.ContainsPage(bookId, pageIndex))
        {
            return false;
        }

        lock (_pageLoadSync)
        {
            return !_inFlightPages.Contains(pageIndex);
        }
    }

    private async Task EnsurePageDecodedAsync(
        string bookId,
        IBookSource source,
        int pageIndex,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested || (uint)pageIndex >= (uint)TotalPages)
        {
            return;
        }

        if (_pageCacheService.ContainsPage(bookId, pageIndex))
        {
            return;
        }

        lock (_pageLoadSync)
        {
            if (!_inFlightPages.Add(pageIndex))
            {
                return;
            }
        }

        try
        {
            var isPdf = source is ISkiaBookSource;
            var maxDim = GetPlatformMaxDecodeDimensionPx(isPdf);
            SKBitmap? bitmap = null;

            if (source is ISkiaBookSource skiaSource)
            {
                bitmap = await skiaSource.GetPageBitmapAsync(pageIndex, maxDim, ct).ConfigureAwait(false);
            }
            else
            {
                await using var stream = await source.GetPageStreamAsync(pageIndex, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                bitmap = DecodeAndScaleSafe(stream, maxDim);
            }

            if (bitmap == null) return;

            RecordAspectRatio(pageIndex, bitmap.Width, bitmap.Height);

            // Crea la copia ajustada mientras este método aún posee de forma exclusiva el bitmap,
            // evitando lecturas concurrentes sobre bitmaps ya expulsados/liberados al cambiar de página.
            var preferredWidth = _preferredFitWidthPx;
            SKBitmap? fitted = null;
            if (preferredWidth > 64 && bitmap.Width > preferredWidth * 1.15f)
            {
                fitted = CreateFittedBitmapSafe(bitmap, preferredWidth);
            }

            var (minKeep, maxKeep) = GetKeepWindowRange(CurrentPageIndex);
            _pageCacheService.StoreBitmapInRange(bookId, pageIndex, bitmap, minKeep, maxKeep);
            if (fitted != null)
            {
                _pageCacheService.SetFittedBitmap(bookId, pageIndex, fitted, preferredWidth);
            }

            RaisePageContentReady();
        }
        catch (OperationCanceledException)
        {
            // Ignorar cancelación al cerrar o cambiar libro
        }
        catch
        {
            // Ignorar errores transitorios de precarga fuera de pantalla
        }
        finally
        {
            lock (_pageLoadSync)
            {
                _inFlightPages.Remove(pageIndex);
            }
        }
    }

    private async Task ProbePageAspectRatioAsync(IBookSource source, int pageIndex, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || (uint)pageIndex >= (uint)TotalPages || _pageAspectRatios.ContainsKey(pageIndex))
        {
            return;
        }

        try
        {
            await using var stream = await source.GetPageStreamAsync(pageIndex, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            if (stream.CanSeek) stream.Position = 0;

            using var codec = SKCodec.Create(stream);
            if (codec != null)
            {
                var info = codec.Info;
                if (info.Width > 0 && info.Height > 0)
                {
                    RecordAspectRatio(pageIndex, info.Width, info.Height);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignorar al cerrar o cambiar libro
        }
        catch
        {
            // Ignorar fallo puntual en lectura de cabecera
        }
    }

    private void RecordAspectRatio(int pageIndex, int width, int height)
    {
        if (width <= 0 || height <= 0) return;

        var ratio = Math.Clamp(height / (float)width, 0.25f, 4.5f);
        var hadRatio = _pageAspectRatios.TryGetValue(pageIndex, out var previousRatio);
        _pageAspectRatios[pageIndex] = ratio;

        if (IsDoublePageActive && (!hadRatio || Math.Abs(previousRatio - ratio) > 0.05f) &&
            Math.Abs(pageIndex - CurrentPageIndex) <= 2)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!AppLifetime.IsShuttingDown) UpdateIndicator();
            });
        }

        if (_pageAspectRatios.Count <= 16)
        {
            double sum = 0;
            var count = 0;
            foreach (var entry in _pageAspectRatios)
            {
                sum += entry.Value;
                count++;
            }

            if (count > 0)
            {
                _defaultPageAspectRatio = (float)(sum / count);
            }
        }
    }

    private static bool IsPhoneDevice()
    {
        try
        {
            return DeviceInfo.Current.Idiom == DeviceIdiom.Phone;
        }
        catch
        {
            return true;
        }
    }

    private static int GetPlatformMaxDecodeDimensionPx(bool isPdf)
    {
        if (isPdf)
        {
            return IsPhoneDevice()
                ? PdfPhoneMaxDecodeDimensionPx
                : PdfDesktopMaxDecodeDimensionPx;
        }

        return IsPhoneDevice()
            ? PhoneMaxDecodeDimensionPx
            : DesktopMaxDecodeDimensionPx;
    }

    private static SKBitmap? DecodeAndScaleSafe(Stream stream, int maxDecodeDimensionPx)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        using var codec = SKCodec.Create(stream);
        if (codec != null)
        {
            var info = codec.Info;
            var maxSide = Math.Max(info.Width, info.Height);
            if (maxSide > 0)
            {
                var scale = maxSide > maxDecodeDimensionPx
                    ? (float)maxDecodeDimensionPx / maxSide
                    : 1.0f;

                var desired = codec.GetScaledDimensions(scale);
                var decodeInfo = new SKImageInfo(desired.Width, desired.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
                var decodedScaled = SKBitmap.Decode(codec, decodeInfo);
                if (decodedScaled != null)
                {
                    return EnsureMaxDimension(decodedScaled, maxDecodeDimensionPx);
                }
            }
        }

        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        var fallback = SKBitmap.Decode(stream);
        return fallback != null ? EnsureMaxDimension(fallback, maxDecodeDimensionPx) : null;
    }

    private static SKBitmap EnsureMaxDimension(SKBitmap bitmap, int maxDecodeDimensionPx)
    {
        var maxSide = Math.Max(bitmap.Width, bitmap.Height);
        if (maxSide <= maxDecodeDimensionPx)
        {
            return bitmap;
        }

        var scale = maxDecodeDimensionPx / (double)maxSide;
        var targetWidth = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        var targetHeight = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        var info = new SKImageInfo(targetWidth, targetHeight, bitmap.ColorType, bitmap.AlphaType);

        var resized = bitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (resized != null)
        {
            bitmap.Dispose();
            return resized;
        }

        return bitmap;
    }
}
