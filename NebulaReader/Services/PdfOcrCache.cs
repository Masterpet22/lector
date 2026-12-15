using System.Security.Cryptography;
using System.Text.Json;

namespace NebulaReader.Services;

/// <summary>Private, rebuildable OCR data. Never included in the library backup.</summary>
public sealed class PdfOcrCache
{
    public const string CacheVersion = "pdf-ocr-v2";
    private const long MaxCacheBytes = 32_000_000;
    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PdfOcrCache(string directory) => _directory = directory;

    public bool HasAnyEntries()
    {
        try
        {
            return Directory.Exists(_directory) &&
                Directory.EnumerateFiles(_directory, "pdf-ocr-*.json").Any();
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task<string> FingerprintAsync(Stream pdf, CancellationToken ct = default)
    {
        var hash = await SHA256.HashDataAsync(pdf, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task<PdfOcrResult?> ReadAsync(string documentHash, int pageNumber, string language,
        CancellationToken ct = default)
    {
        var path = PathFor(documentHash, pageNumber, language);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path)) return null;
            await using var stream = File.OpenRead(path);
            var result = await JsonSerializer.DeserializeAsync<PdfOcrResult>(stream, cancellationToken: ct)
                .ConfigureAwait(false);
            if (result?.PageNumber != pageNumber || result.Language != language ||
                result.EngineVersion != CacheVersion || !result.HasText) return null;
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return result;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally { _gate.Release(); }
    }

    public async Task WriteAsync(string documentHash, PdfOcrResult result, CancellationToken ct = default)
    {
        if (!result.HasText || result.EngineVersion != CacheVersion) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_directory);
            var path = PathFor(documentHash, result.PageNumber, result.Language);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var stream = File.Create(temporary))
                    await JsonSerializer.SerializeAsync(stream, result, cancellationToken: ct).ConfigureAwait(false);
                File.Move(temporary, path, overwrite: true);
                Prune();
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { _gate.Release(); }
    }

    private string PathFor(string hash, int page, string language)
    {
        if (hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c)) || page < 1 ||
            language is not ("es" or "en" or "auto"))
            throw new ArgumentException("Clave OCR no válida.");
        return Path.Combine(_directory, $"{CacheVersion}_{hash}_{page}_{language}.json");
    }

    private void Prune()
    {
        var files = new DirectoryInfo(_directory).EnumerateFiles("pdf-ocr-*.json")
            .OrderByDescending(file => file.LastWriteTimeUtc).ToArray();
        long bytes = 0;
        foreach (var file in files)
        {
            bytes += file.Length;
            if (bytes <= MaxCacheBytes) continue;
            try { file.Delete(); }
            catch (IOException) { }
        }
    }
}
