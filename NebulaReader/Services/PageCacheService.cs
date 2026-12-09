using SkiaSharp;

namespace NebulaReader.Services;

/// <summary>
/// Implementación Singleton de caché de páginas con ventana deslizante y presupuesto de RAM en bytes.
/// Fija referencias (pinning) antes de pintar para evitar contención de lock durante el rasterizado Skia
/// e invoca Dispose() de forma determinista al liberar el último pin.
/// </summary>
public sealed class PageCacheService : IPageCacheService, IDisposable
{
    public const long DefaultMobileMaxCachedBytes = 150L * 1024 * 1024;
    public const long DefaultDesktopMaxCachedBytes = 350L * 1024 * 1024;

#if ANDROID
    public static long DefaultMaxCachedBytes => DefaultMobileMaxCachedBytes;
    public static bool DefaultCreateGpuImage => true;
#else
    public static long DefaultMaxCachedBytes => DefaultDesktopMaxCachedBytes;
    public static bool DefaultCreateGpuImage => false;
#endif

    private sealed class FittedSlot(SKBitmap bitmap, int widthPx)
    {
        private int _pinCount = 1;

        public SKBitmap Bitmap { get; } = bitmap;
        public int WidthPx { get; } = widthPx;
        public long EstimatedBytes { get; } = Math.Max(0L, bitmap.ByteCount);

        public bool TryPin()
        {
            while (true)
            {
                var current = Volatile.Read(ref _pinCount);
                if (current <= 0) return false;
                if (Interlocked.CompareExchange(ref _pinCount, current + 1, current) == current)
                {
                    return true;
                }
            }
        }

        public void Unpin()
        {
            if (Interlocked.Decrement(ref _pinCount) == 0)
            {
                Bitmap.Dispose();
            }
        }
    }

    private sealed class CacheEntry(SKBitmap bitmap, SKImage? image, long sequenceId)
    {
        private int _pinCount = 1;

        public SKBitmap Bitmap { get; } = bitmap;
        public SKImage? Image { get; } = image;
        public FittedSlot? Fitted { get; set; }
        public long SequenceId { get; set; } = sequenceId;
        public long BaseBytes { get; } = Math.Max(0L, bitmap.ByteCount) + (image != null ? Math.Max(0L, bitmap.ByteCount) : 0L);
        public long EstimatedBytes => BaseBytes + (Fitted?.EstimatedBytes ?? 0L);

        public bool TryPin()
        {
            while (true)
            {
                var current = Volatile.Read(ref _pinCount);
                if (current <= 0) return false;
                if (Interlocked.CompareExchange(ref _pinCount, current + 1, current) == current)
                {
                    return true;
                }
            }
        }

        public void Unpin()
        {
            if (Interlocked.Decrement(ref _pinCount) == 0)
            {
                Fitted?.Unpin();
                Fitted = null;
                Image?.Dispose();
                Bitmap.Dispose();
            }
        }
    }

    private sealed class EntryPin(CacheEntry entry) : IDisposable
    {
        private CacheEntry? _entry = entry;

        public void Dispose()
        {
            Interlocked.Exchange(ref _entry, null)?.Unpin();
        }
    }

    private readonly Dictionary<(string BookId, int PageIndex), CacheEntry> _entries = new();
    private readonly object _syncRoot = new();
    private readonly bool _createGpuImage;
    private long _currentCachedBytes;
    private long _nextSequenceId;

    public PageCacheService()
        : this(DefaultMaxCachedBytes, DefaultCreateGpuImage)
    {
    }

    public PageCacheService(long maxCachedBytes, bool createGpuImage = false)
    {
        if (maxCachedBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCachedBytes), "El presupuesto de memoria debe ser positivo.");
        }

        MaxCachedBytes = maxCachedBytes;
        _createGpuImage = createGpuImage;
    }

    public int MaxCachedPages => 3;
    public long MaxCachedBytes { get; }

    public long CurrentCachedBytes
    {
        get
        {
            lock (_syncRoot)
            {
                return _currentCachedBytes;
            }
        }
    }

    public bool TryDrawBitmap(string bookId, int pageIndex, Action<SKBitmap> drawAction)
    {
        ArgumentNullException.ThrowIfNull(drawAction);
        return TryDrawPage(bookId, pageIndex, preferredFitWidthPx: null, (_, bitmap) => drawAction(bitmap));
    }

    public bool TryDrawPage(string bookId, int pageIndex, int? preferredFitWidthPx, Action<SKImage?, SKBitmap> drawAction)
    {
        ArgumentNullException.ThrowIfNull(drawAction);

        CacheEntry? pinnedEntry = null;
        FittedSlot? pinnedFitted = null;

        lock (_syncRoot)
        {
            if (_entries.TryGetValue((bookId, pageIndex), out var entry) && entry.TryPin())
            {
                pinnedEntry = entry;
                entry.SequenceId = ++_nextSequenceId;

                if (preferredFitWidthPx is > 64
                    && entry.Fitted is { } fitted
                    && Math.Abs(fitted.WidthPx - preferredFitWidthPx.Value) <= 4
                    && fitted.TryPin())
                {
                    pinnedFitted = fitted;
                }
            }
        }

        if (pinnedEntry == null)
        {
            return false;
        }

        try
        {
            drawAction(pinnedEntry.Image, pinnedFitted?.Bitmap ?? pinnedEntry.Bitmap);
            return true;
        }
        finally
        {
            pinnedFitted?.Unpin();
            pinnedEntry.Unpin();
        }
    }

    public IDisposable? TryPinBitmap(string bookId, int pageIndex, out SKBitmap? bitmap)
    {
        lock (_syncRoot)
        {
            if (_entries.TryGetValue((bookId, pageIndex), out var entry) && entry.TryPin())
            {
                entry.SequenceId = ++_nextSequenceId;
                bitmap = entry.Bitmap;
                return new EntryPin(entry);
            }
        }

        bitmap = null;
        return null;
    }

    public void SetFittedBitmap(string bookId, int pageIndex, SKBitmap fittedBitmap, int fittedWidthPx)
    {
        ArgumentNullException.ThrowIfNull(fittedBitmap);

        FittedSlot? staleFitted = null;
        SKBitmap? untrackedBitmap = null;
        List<CacheEntry>? evicted = null;

        lock (_syncRoot)
        {
            if (_entries.TryGetValue((bookId, pageIndex), out var entry))
            {
                if (!ReferenceEquals(entry.Fitted?.Bitmap, fittedBitmap))
                {
                    staleFitted = entry.Fitted;
                    var nextSlot = new FittedSlot(fittedBitmap, fittedWidthPx);
                    _currentCachedBytes = Math.Max(0L, _currentCachedBytes - (staleFitted?.EstimatedBytes ?? 0L)) + nextSlot.EstimatedBytes;
                    entry.Fitted = nextSlot;
                    EnforceMemoryBudgetCore(bookId, pageIndex, ref evicted);
                }
            }
            else
            {
                untrackedBitmap = fittedBitmap;
            }
        }

        staleFitted?.Unpin();
        untrackedBitmap?.Dispose();
        DisposeEntries(evicted);
    }

    public bool ContainsPage(string bookId, int pageIndex)
    {
        lock (_syncRoot)
        {
            return _entries.ContainsKey((bookId, pageIndex));
        }
    }

    public void StoreBitmap(string bookId, int pageIndex, SKBitmap bitmap, int centerPageIndex, int radius = 1)
    {
        StoreBitmapInRange(bookId, pageIndex, bitmap, centerPageIndex - radius, centerPageIndex + radius);
    }

    public void StoreBitmapInRange(string bookId, int pageIndex, SKBitmap bitmap, int minKeepPageIndex, int maxKeepPageIndex)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        bitmap.SetImmutable();
        var image = _createGpuImage ? SKImage.FromBitmap(bitmap) : null;
        var nextEntry = new CacheEntry(bitmap, image, sequenceId: 0);

        SKImage? duplicateImage = null;
        List<CacheEntry>? evicted = null;
        lock (_syncRoot)
        {
            nextEntry.SequenceId = ++_nextSequenceId;
            var key = (bookId, pageIndex);
            if (_entries.TryGetValue(key, out var previous))
            {
                if (ReferenceEquals(previous.Bitmap, bitmap))
                {
                    previous.SequenceId = nextEntry.SequenceId;
                    duplicateImage = image;
                    CollectEvictedOutsideWindowCore(bookId, minKeepPageIndex, maxKeepPageIndex, ref evicted);
                    EnforceMemoryBudgetCore(bookId, pageIndex, ref evicted);
                }
                else
                {
                    _currentCachedBytes = Math.Max(0L, _currentCachedBytes - previous.EstimatedBytes);
                    evicted ??= [];
                    evicted.Add(previous);
                    _entries[key] = nextEntry;
                    _currentCachedBytes += nextEntry.EstimatedBytes;
                    CollectEvictedOutsideWindowCore(bookId, minKeepPageIndex, maxKeepPageIndex, ref evicted);
                    EnforceMemoryBudgetCore(bookId, pageIndex, ref evicted);
                }
            }
            else
            {
                _entries[key] = nextEntry;
                _currentCachedBytes += nextEntry.EstimatedBytes;
                CollectEvictedOutsideWindowCore(bookId, minKeepPageIndex, maxKeepPageIndex, ref evicted);
                EnforceMemoryBudgetCore(bookId, pageIndex, ref evicted);
            }
        }

        duplicateImage?.Dispose();
        DisposeEntries(evicted);
    }

    public void EvictOutsideWindow(string bookId, int centerPageIndex, int radius = 1)
    {
        EvictOutsideRange(bookId, centerPageIndex - radius, centerPageIndex + radius);
    }

    public void EvictOutsideRange(string bookId, int minKeepPageIndex, int maxKeepPageIndex)
    {
        List<CacheEntry>? evicted = null;
        lock (_syncRoot)
        {
            CollectEvictedOutsideWindowCore(bookId, minKeepPageIndex, maxKeepPageIndex, ref evicted);
        }

        DisposeEntries(evicted);
    }

    public void ClearBook(string bookId)
    {
        List<CacheEntry>? removed = null;
        lock (_syncRoot)
        {
            var keysToRemove = _entries.Keys.Where(k => k.BookId == bookId).ToList();
            foreach (var key in keysToRemove)
            {
                if (_entries.Remove(key, out var entry))
                {
                    _currentCachedBytes = Math.Max(0L, _currentCachedBytes - entry.EstimatedBytes);
                    removed ??= [];
                    removed.Add(entry);
                }
            }
        }

        DisposeEntries(removed);
    }

    public void ClearAll()
    {
        List<CacheEntry>? all = null;
        lock (_syncRoot)
        {
            if (_entries.Count > 0)
            {
                all = _entries.Values.ToList();
                _entries.Clear();
            }

            _currentCachedBytes = 0;
        }

        DisposeEntries(all);
    }

    public void Dispose() => ClearAll();

    private void CollectEvictedOutsideWindowCore(
        string bookId,
        int minKeepPageIndex,
        int maxKeepPageIndex,
        ref List<CacheEntry>? evicted)
    {
        var keysToRemove = _entries.Keys
            .Where(k => k.BookId == bookId && (k.PageIndex < minKeepPageIndex || k.PageIndex > maxKeepPageIndex))
            .ToList();

        foreach (var key in keysToRemove)
        {
            if (_entries.Remove(key, out var entry))
            {
                _currentCachedBytes = Math.Max(0L, _currentCachedBytes - entry.EstimatedBytes);
                evicted ??= [];
                evicted.Add(entry);
            }
        }
    }

    private void EnforceMemoryBudgetCore(
        string protectedBookId,
        int protectedPageIndex,
        ref List<CacheEntry>? evicted)
    {
        while (_currentCachedBytes > MaxCachedBytes && _entries.Count > 1)
        {
            var hasVictim = false;
            (string BookId, int PageIndex) victimKey = default;
            var victimOtherBook = false;
            var victimDistance = -1;
            var victimSequence = long.MaxValue;

            foreach (var pair in _entries)
            {
                if (pair.Key.BookId == protectedBookId && pair.Key.PageIndex == protectedPageIndex)
                {
                    continue;
                }

                var otherBook = pair.Key.BookId != protectedBookId;
                var distance = otherBook ? int.MaxValue : Math.Abs(pair.Key.PageIndex - protectedPageIndex);
                var sequence = pair.Value.SequenceId;

                var isBetterVictim = !hasVictim
                    || (otherBook && !victimOtherBook)
                    || (otherBook == victimOtherBook && distance > victimDistance)
                    || (otherBook == victimOtherBook && distance == victimDistance && sequence < victimSequence);

                if (isBetterVictim)
                {
                    hasVictim = true;
                    victimKey = pair.Key;
                    victimOtherBook = otherBook;
                    victimDistance = distance;
                    victimSequence = sequence;
                }
            }

            if (!hasVictim || !_entries.Remove(victimKey, out var entry))
            {
                break;
            }

            _currentCachedBytes = Math.Max(0L, _currentCachedBytes - entry.EstimatedBytes);
            evicted ??= [];
            evicted.Add(entry);
        }
    }

    private static void DisposeEntries(List<CacheEntry>? entries)
    {
        if (entries == null) return;
        foreach (var entry in entries)
        {
            entry.Unpin();
        }
    }
}
