namespace NebulaReader.Services;

/// <summary>
/// Caché temporal acotada en disco (LRU por presupuesto de bytes) para extraer entradas
/// secuenciales de archivos comprimidos sólidos (RAR/CBR) evitando descompresión O(N²).
/// </summary>
public sealed class SolidArchiveDiskCache : IDisposable
{
    public const long DefaultMaxCachedBytes = 96L * 1024 * 1024;

    private sealed class CachedEntry(int pageIndex, string filePath, long byteLength)
    {
        public int PageIndex { get; } = pageIndex;
        public string FilePath { get; } = filePath;
        public long ByteLength { get; set; } = byteLength;
    }

    private readonly string _directoryPath;
    private readonly long _maxCachedBytes;
    private readonly Dictionary<int, LinkedListNode<CachedEntry>> _entries = new();
    private readonly LinkedList<CachedEntry> _lru = new();
    private long _currentBytes;
    private bool _disposed;

    public string DirectoryPath => _directoryPath;
    public long MaxCachedBytes => _maxCachedBytes;
    public long CurrentBytes => _currentBytes;
    public int Count => _entries.Count;

    public SolidArchiveDiskCache(long maxCachedBytes = DefaultMaxCachedBytes, string? baseDirectory = null)
    {
        if (maxCachedBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCachedBytes));
        }

        _maxCachedBytes = maxCachedBytes;
        var root = string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(Path.GetTempPath(), "nebula_stream_cache", "cbr_solid")
            : baseDirectory;
        _directoryPath = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directoryPath);
    }

    public bool TryOpenRead(int pageIndex, out MemoryStream? stream)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_entries.TryGetValue(pageIndex, out var node))
        {
            if (File.Exists(node.Value.FilePath))
            {
                Promote(node);
                var bytes = File.ReadAllBytes(node.Value.FilePath);
                stream = new MemoryStream(bytes, writable: false);
                return true;
            }

            RemoveNode(node, deleteFile: false);
        }

        stream = null;
        return false;
    }

    public MemoryStream? Store(int pageIndex, Stream sourceStream, bool returnMemoryCopy)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(sourceStream);

        var filePath = Path.Combine(_directoryPath, $"page_{pageIndex}.bin");
        MemoryStream? memoryCopy = returnMemoryCopy ? new MemoryStream() : null;
        long writtenBytes = 0;

        try
        {
            Directory.CreateDirectory(_directoryPath);
            using (var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = sourceStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    fileStream.Write(buffer, 0, read);
                    memoryCopy?.Write(buffer, 0, read);
                    writtenBytes += read;
                }
            }

            if (writtenBytes > _maxCachedBytes)
            {
                TryDeleteFile(filePath);
            }
            else
            {
                if (_entries.TryGetValue(pageIndex, out var existing))
                {
                    _currentBytes = Math.Max(0L, _currentBytes - existing.Value.ByteLength) + writtenBytes;
                    existing.Value.ByteLength = writtenBytes;
                    Promote(existing);
                }
                else
                {
                    var node = new LinkedListNode<CachedEntry>(new CachedEntry(pageIndex, filePath, writtenBytes));
                    _lru.AddFirst(node);
                    _entries[pageIndex] = node;
                    _currentBytes += writtenBytes;
                }

                EvictIfOverBudget(protectedPageIndex: pageIndex);
            }

            if (memoryCopy != null)
            {
                memoryCopy.Position = 0;
            }

            return memoryCopy;
        }
        catch
        {
            memoryCopy?.Dispose();
            TryDeleteFile(filePath);
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _entries.Clear();
        _lru.Clear();
        _currentBytes = 0;

        try
        {
            if (Directory.Exists(_directoryPath))
            {
                Directory.Delete(_directoryPath, recursive: true);
            }
        }
        catch
        {
            // Ignorar errores de limpieza en carpeta temporal del sistema.
        }
    }

    private void Promote(LinkedListNode<CachedEntry> node)
    {
        if (!ReferenceEquals(_lru.First, node))
        {
            _lru.Remove(node);
            _lru.AddFirst(node);
        }
    }

    private void EvictIfOverBudget(int protectedPageIndex)
    {
        while (_currentBytes > _maxCachedBytes && _entries.Count > 1)
        {
            var cursor = _lru.Last;
            while (cursor != null && cursor.Value.PageIndex == protectedPageIndex)
            {
                cursor = cursor.Previous;
            }

            if (cursor == null)
            {
                break;
            }

            RemoveNode(cursor, deleteFile: true);
        }
    }

    private void RemoveNode(LinkedListNode<CachedEntry> node, bool deleteFile)
    {
        _lru.Remove(node);
        _entries.Remove(node.Value.PageIndex);
        _currentBytes = Math.Max(0L, _currentBytes - node.Value.ByteLength);
        if (deleteFile)
        {
            TryDeleteFile(node.Value.FilePath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignorar bloqueo transitorio al eliminar entrada expulsada.
        }
    }
}
