using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Readers;

namespace NebulaReader.Services;

/// <summary>
/// Implementación de IBookSource para cómics en formato CBR / RAR usando SharpCompress.
/// En archivos RAR sólidos utiliza extracción secuencial en caché temporal acotada para evitar O(N²).
/// </summary>
public sealed class CbrBookSource : IBookSource
{
    private readonly Stream _archiveStream;
    private readonly bool _leaveOpen;
    private readonly IRarArchive _archive;
    private readonly IReadOnlyList<IArchiveEntry> _pages;
    private readonly Dictionary<string, int>? _solidPageIndexByKey;
    private readonly object _syncRoot = new();
    private SolidArchiveDiskCache? _solidCache;
    private IReader? _solidReader;
    private bool _disposed;
    private int? _coverPageIndex;

    public string Title { get; }
    public int PageCount => _pages.Count;
    public bool IsSolidArchive => _archive.IsSolid;

    public CbrBookSource(string filePath)
        : this(Path.GetFileNameWithoutExtension(filePath), File.OpenRead(filePath))
    {
    }

    public CbrBookSource(string title, Stream archiveStream, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(archiveStream);

        Title = string.IsNullOrWhiteSpace(title) ? "Sin título" : title;
        _archiveStream = archiveStream;
        _leaveOpen = leaveOpen;
        _archive = RarArchive.OpenArchive(archiveStream, new ReaderOptions { LeaveStreamOpen = true });
        _pages = _archive.Entries
            .Where(entry => !entry.IsDirectory && ComicArchiveEntryFilter.IsValidImageEntry(entry.Key))
            .OrderBy(entry => entry.Key ?? string.Empty, NaturalSortComparer.Instance)
            .Cast<IArchiveEntry>()
            .ToArray();

        if (_archive.IsSolid && _pages.Count > 1)
        {
            _solidPageIndexByKey = new Dictionary<string, int>(_pages.Count, StringComparer.Ordinal);
            for (var i = 0; i < _pages.Count; i++)
            {
                var key = _pages[i].Key;
                if (!string.IsNullOrEmpty(key))
                {
                    _solidPageIndexByKey.TryAdd(key, i);
                }
            }
        }
    }

    public Task<Stream> GetPageStreamAsync(int pageIndex, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)pageIndex >= (uint)_pages.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(pageIndex), pageIndex, $"El índice de página debe estar entre 0 y {Math.Max(0, _pages.Count - 1)}.");
        }

        ct.ThrowIfCancellationRequested();

        return Task.Run<Stream>(() =>
        {
            ct.ThrowIfCancellationRequested();
            lock (_syncRoot)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if (_solidPageIndexByKey != null)
                {
                    var solidStream = ReadSolidPageLocked(pageIndex, ct);
                    if (solidStream != null)
                    {
                        return solidStream;
                    }
                }

                var memoryStream = new MemoryStream();
                using var entryStream = _pages[pageIndex].OpenEntryStream();
                entryStream.CopyTo(memoryStream);
                memoryStream.Position = 0;
                return memoryStream;
            }
        }, ct);
    }

    public Task<Stream> GetCoverThumbnailAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pages.Count == 0)
        {
            return Task.FromResult<Stream>(new MemoryStream());
        }

        int index;
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            index = _coverPageIndex ??= ComicCoverDetector.FindCoverPage(
                _pages.Select(page => page.Key ?? string.Empty).ToArray(), () => _archive.Entries
                    .Where(entry => !entry.IsDirectory && ComicCoverDetector.IsComicInfoEntry(entry.Key) &&
                        entry.Size <= ComicCoverDetector.MaxComicInfoBytes)
                    .OrderBy(entry => (entry.Key ?? string.Empty).Replace('\\', '/').Count(c => c == '/'))
                    .ThenBy(entry => entry.Key ?? string.Empty, NaturalSortComparer.Instance)
                    .FirstOrDefault()?.OpenEntryStream());
        }
        return GetPageStreamAsync(index);
    }

    public void Dispose()
    {
        if (_disposed) return;
        lock (_syncRoot)
        {
            if (_disposed) return;
            _disposed = true;
            _solidReader?.Dispose();
            _solidReader = null;
            _solidCache?.Dispose();
            _solidCache = null;
            _archive.Dispose();
            if (!_leaveOpen)
            {
                _archiveStream.Dispose();
            }
        }
    }

    private MemoryStream? ReadSolidPageLocked(int targetPageIndex, CancellationToken ct)
    {
        _solidCache ??= new SolidArchiveDiskCache();
        if (_solidCache.TryOpenRead(targetPageIndex, out var cached))
        {
            return cached;
        }

        // Intenta avanzar el lector secuencial actual; si ya pasó la página solicitada y fue expulsada,
        // reinicia una sola vez el flujo sólido desde el comienzo.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var startedFresh = false;
            if (_solidReader == null)
            {
                _solidReader = _archive.ExtractAllEntries();
                startedFresh = true;
            }

            while (_solidReader.MoveToNextEntry())
            {
                ct.ThrowIfCancellationRequested();
                var entry = _solidReader.Entry;
                if (entry.IsDirectory) continue;

                var key = entry.Key;
                if (string.IsNullOrEmpty(key) || !_solidPageIndexByKey!.TryGetValue(key, out var entryPageIndex))
                {
                    continue;
                }

                using var entryStream = _solidReader.OpenEntryStream();
                var result = _solidCache.Store(entryPageIndex, entryStream, returnMemoryCopy: entryPageIndex == targetPageIndex);
                if (entryPageIndex == targetPageIndex && result != null)
                {
                    return result;
                }
            }

            _solidReader.Dispose();
            _solidReader = null;
            if (startedFresh)
            {
                break;
            }
        }

        return null;
    }
}
