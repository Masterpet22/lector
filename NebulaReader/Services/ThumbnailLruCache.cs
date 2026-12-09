namespace NebulaReader.Services;

/// <summary>
/// Caché LRU hilo-segura acotada por número de entradas y presupuesto de bytes
/// para reutilizar miniaturas JPEG durante la sesión de lectura de un libro.
/// </summary>
public sealed class ThumbnailLruCache
{
    public const int DefaultMaxEntries = 80;
    public const long DefaultMaxBytes = 12L * 1024 * 1024;

    private sealed class Entry(int pageIndex, byte[] bytes)
    {
        public int PageIndex { get; } = pageIndex;
        public byte[] Bytes { get; set; } = bytes;
    }

    private readonly object _syncRoot = new();
    private readonly Dictionary<int, LinkedListNode<Entry>> _map = new();
    private readonly LinkedList<Entry> _lru = new();
    private long _currentBytes;

    public int MaxEntries { get; }
    public long MaxBytes { get; }

    public ThumbnailLruCache(int maxEntries = DefaultMaxEntries, long maxBytes = DefaultMaxBytes)
    {
        if (maxEntries <= 0) throw new ArgumentOutOfRangeException(nameof(maxEntries));
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        MaxEntries = maxEntries;
        MaxBytes = maxBytes;
    }

    public int Count
    {
        get
        {
            lock (_syncRoot) return _map.Count;
        }
    }

    public long CurrentBytes
    {
        get
        {
            lock (_syncRoot) return _currentBytes;
        }
    }

    public bool TryGet(int pageIndex, out byte[] bytes)
    {
        lock (_syncRoot)
        {
            if (_map.TryGetValue(pageIndex, out var node))
            {
                if (!ReferenceEquals(_lru.First, node))
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                }

                bytes = node.Value.Bytes;
                return true;
            }
        }

        bytes = Array.Empty<byte>();
        return false;
    }

    public void Set(int pageIndex, byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0 || bytes.Length > MaxBytes)
        {
            return;
        }

        lock (_syncRoot)
        {
            if (_map.TryGetValue(pageIndex, out var existing))
            {
                _currentBytes = Math.Max(0L, _currentBytes - existing.Value.Bytes.Length) + bytes.Length;
                existing.Value.Bytes = bytes;
                if (!ReferenceEquals(_lru.First, existing))
                {
                    _lru.Remove(existing);
                    _lru.AddFirst(existing);
                }
            }
            else
            {
                var node = new LinkedListNode<Entry>(new Entry(pageIndex, bytes));
                _lru.AddFirst(node);
                _map[pageIndex] = node;
                _currentBytes += bytes.Length;
            }

            while ((_map.Count > MaxEntries || _currentBytes > MaxBytes) && _lru.Last is { } tail)
            {
                _lru.RemoveLast();
                _map.Remove(tail.Value.PageIndex);
                _currentBytes = Math.Max(0L, _currentBytes - tail.Value.Bytes.Length);
            }
        }
    }

    public void Clear()
    {
        lock (_syncRoot)
        {
            _map.Clear();
            _lru.Clear();
            _currentBytes = 0;
        }
    }
}
