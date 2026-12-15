using System.Collections.Concurrent;
using SkiaSharp;

namespace NebulaReader.Services;

/// <summary>
/// Caché asíncrono por página de los rectángulos normalizados [0..1] de imágenes incrustadas en un PDF.
/// Permite dibujar las páginas con filtro oscuro/atenuado conservando intactos los colores de fotos e ilustraciones
/// sin bloquear el hilo de renderizado ni decodificar los bytes de cada imagen.
/// </summary>
public sealed class PdfImageRegionCache : IDisposable
{
    private readonly ConcurrentDictionary<int, IReadOnlyList<SKRect>> _cache = new();
    private readonly ConcurrentDictionary<int, byte> _inFlight = new();
    private readonly SemaphoreSlim _extractorGate = new(1, 1);
    private readonly object _sessionLock = new();

    private CancellationTokenSource? _sessionCts;
    private PdfTextExtractor? _extractor;
    private string? _pdfPathOrUri;
    private Action? _onRegionsLoaded;
    private long _sessionId;
    private bool _disposed;

    public void Configure(string? pdfPathOrUri, Action? onRegionsLoaded)
    {
        PdfTextExtractor? oldExtractor;
        CancellationTokenSource? oldCts;
        lock (_sessionLock)
        {
            if (_disposed) return;
            if (string.Equals(_pdfPathOrUri, pdfPathOrUri, StringComparison.Ordinal))
            {
                _onRegionsLoaded = onRegionsLoaded;
                return;
            }

            _sessionId++;
            _pdfPathOrUri = pdfPathOrUri;
            _onRegionsLoaded = onRegionsLoaded;
            oldCts = _sessionCts;
            _sessionCts = string.IsNullOrWhiteSpace(pdfPathOrUri) ? null : new CancellationTokenSource();
            oldExtractor = _extractor;
            _extractor = null;
        }

        _cache.Clear();
        _inFlight.Clear();
        CancelAndDispose(oldCts, oldExtractor);
    }

    public void Clear() => Configure(null, null);

    public bool TryGetImageRegions(int pageIndex, out IReadOnlyList<SKRect> regions)
    {
        if (pageIndex < 0)
        {
            regions = Array.Empty<SKRect>();
            return true;
        }

        if (_cache.TryGetValue(pageIndex, out var cached))
        {
            regions = cached;
            return true;
        }

        regions = Array.Empty<SKRect>();
        ScheduleLoad(pageIndex);
        return false;
    }

    /// <summary>
    /// Convierte una región normalizada [0..1] (origen arriba-izquierda) al rectángulo origen en píxeles del bitmap
    /// y su rectángulo destino en el lienzo, respetando un recorte opcional (Smart Crop).
    /// </summary>
    public static bool TryMapImageRegion(
        SKRect normalizedRegion,
        int bitmapWidth,
        int bitmapHeight,
        SKRect? cropSourceRect,
        SKRect fullPageCanvasDest,
        out SKRect sourceRect,
        out SKRect destinationRect)
    {
        sourceRect = SKRect.Empty;
        destinationRect = SKRect.Empty;
        if (bitmapWidth <= 0 || bitmapHeight <= 0 || fullPageCanvasDest.Width <= 0f || fullPageCanvasDest.Height <= 0f)
        {
            return false;
        }

        var rawSource = new SKRect(
            normalizedRegion.Left * bitmapWidth,
            normalizedRegion.Top * bitmapHeight,
            normalizedRegion.Right * bitmapWidth,
            normalizedRegion.Bottom * bitmapHeight);

        var clippedSource = cropSourceRect is { } crop
            ? SKRect.Intersect(rawSource, crop)
            : SKRect.Intersect(rawSource, new SKRect(0f, 0f, bitmapWidth, bitmapHeight));

        if (clippedSource.IsEmpty || clippedSource.Width < 1f || clippedSource.Height < 1f)
        {
            return false;
        }

        var scaleX = fullPageCanvasDest.Width / bitmapWidth;
        var scaleY = fullPageCanvasDest.Height / bitmapHeight;
        destinationRect = new SKRect(
            fullPageCanvasDest.Left + clippedSource.Left * scaleX,
            fullPageCanvasDest.Top + clippedSource.Top * scaleY,
            fullPageCanvasDest.Left + clippedSource.Right * scaleX,
            fullPageCanvasDest.Top + clippedSource.Bottom * scaleY);
        sourceRect = clippedSource;
        return destinationRect.Width >= 1f && destinationRect.Height >= 1f;
    }

    private void ScheduleLoad(int pageIndex)
    {
        string? path;
        long sessionId;
        CancellationToken ct;
        Action? callback;

        lock (_sessionLock)
        {
            if (_disposed || string.IsNullOrWhiteSpace(_pdfPathOrUri) || _sessionCts == null)
            {
                return;
            }
            path = _pdfPathOrUri;
            sessionId = _sessionId;
            ct = _sessionCts.Token;
            callback = _onRegionsLoaded;
        }

        if (!_inFlight.TryAdd(pageIndex, 0))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var bounds = await ExtractPageAsync(path, pageIndex, sessionId, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || sessionId != Volatile.Read(ref _sessionId))
                {
                    return;
                }

                _cache[pageIndex] = bounds;
                if (bounds.Count > 0)
                {
                    callback?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
                // Cambio de documento o cierre del lector.
            }
            catch
            {
                if (sessionId == Volatile.Read(ref _sessionId))
                {
                    _cache[pageIndex] = Array.Empty<SKRect>();
                }
            }
            finally
            {
                _inFlight.TryRemove(pageIndex, out _);
            }
        }, CancellationToken.None);
    }

    private async Task<IReadOnlyList<SKRect>> ExtractPageAsync(string path, int pageIndex, long sessionId, CancellationToken ct)
    {
        await _extractorGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (sessionId != Volatile.Read(ref _sessionId))
            {
                return Array.Empty<SKRect>();
            }

            if (_extractor == null)
            {
                var opened = await PdfTextExtractor.OpenAsync(path, ct).ConfigureAwait(false);
                lock (_sessionLock)
                {
                    if (_disposed || sessionId != _sessionId)
                    {
                        opened.Dispose();
                        return Array.Empty<SKRect>();
                    }
                    _extractor = opened;
                }
            }

            var pageNumber = pageIndex + 1;
            if (pageNumber < 1 || pageNumber > _extractor.PageCount)
            {
                return Array.Empty<SKRect>();
            }

            return _extractor.ExtractNormalizedImageBounds(pageNumber);
        }
        finally
        {
            _extractorGate.Release();
        }
    }

    private void CancelAndDispose(CancellationTokenSource? cts, PdfTextExtractor? extractor)
    {
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
        if (extractor != null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _extractorGate.WaitAsync().ConfigureAwait(false);
                    try { extractor.Dispose(); }
                    finally { _extractorGate.Release(); }
                }
                catch
                {
                    try { extractor.Dispose(); } catch { }
                }
            });
        }
    }

    public void Dispose()
    {
        PdfTextExtractor? oldExtractor;
        CancellationTokenSource? oldCts;
        lock (_sessionLock)
        {
            if (_disposed) return;
            _disposed = true;
            _sessionId++;
            _pdfPathOrUri = null;
            _onRegionsLoaded = null;
            oldCts = _sessionCts;
            _sessionCts = null;
            oldExtractor = _extractor;
            _extractor = null;
        }

        _cache.Clear();
        _inFlight.Clear();
        CancelAndDispose(oldCts, oldExtractor);
    }
}
