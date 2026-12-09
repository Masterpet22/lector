using System.Globalization;

namespace NebulaReader.Services;

public sealed record CacheUsageSnapshot(long CoversBytes, long OcrBytes, long StreamCacheBytes)
{
    public long TotalBytes => CoversBytes + OcrBytes + StreamCacheBytes;
    public bool HasOcrCache => OcrBytes > 0;

    public string FormatSummary()
    {
        if (TotalBytes <= 0)
        {
            return "Espacio ocupado en caché: 0.0 MB";
        }

        return $"Espacio ocupado: {CacheStorageInspector.FormatSize(TotalBytes)} " +
            $"(Portadas: {CacheStorageInspector.FormatSize(CoversBytes)} · " +
            $"OCR: {CacheStorageInspector.FormatSize(OcrBytes)} · " +
            $"Temporales: {CacheStorageInspector.FormatSize(StreamCacheBytes)})";
    }
}

/// <summary>
/// Mide y limpia de forma controlada los directorios locales de caché (portadas, OCR y streams temporales).
/// </summary>
public static class CacheStorageInspector
{
    public const string CoversFolderName = "covers";
    public const string PdfOcrFolderName = "pdf_ocr";
    public const string StreamCacheFolderName = "stream_cache";

    public static CacheUsageSnapshot Measure(string cacheRootDirectory, string? extraTempStreamDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(cacheRootDirectory))
        {
            return new CacheUsageSnapshot(0, 0, 0);
        }

        var covers = MeasureDirectoryBytes(Path.Combine(cacheRootDirectory, CoversFolderName));
        var ocr = MeasureDirectoryBytes(Path.Combine(cacheRootDirectory, PdfOcrFolderName));
        var streamCache = MeasureDirectoryBytes(Path.Combine(cacheRootDirectory, StreamCacheFolderName));
        if (!string.IsNullOrWhiteSpace(extraTempStreamDirectory))
        {
            streamCache += MeasureDirectoryBytes(extraTempStreamDirectory);
        }

        return new CacheUsageSnapshot(covers, ocr, streamCache);
    }

    public static int ClearDirectoryContents(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return 0;
        }

        var deletedFiles = 0;
        foreach (var file in SafeEnumerateFiles(directoryPath))
        {
            try
            {
                File.Delete(file);
                deletedFiles++;
            }
            catch
            {
                // Ignorar archivos bloqueados temporalmente.
            }
        }

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(directoryPath))
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch
                {
                    // Ignorar subcarpetas en uso.
                }
            }
        }
        catch
        {
            // Ignorar error de enumeración.
        }

        return deletedFiles;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0.0 MB";
        if (bytes < 1024 * 1024)
        {
            var kb = Math.Max(1, (long)Math.Round(bytes / 1024.0));
            return $"{kb} KB";
        }

        var mb = bytes / (1024.0 * 1024.0);
        return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", mb);
    }

    private static long MeasureDirectoryBytes(string path)
    {
        if (!Directory.Exists(path)) return 0;

        long total = 0;
        foreach (var file in SafeEnumerateFiles(path))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch
            {
                // Ignorar archivos borrados concurrentemente.
            }
        }
        return total;
    }

    private static IEnumerable<string> SafeEnumerateFiles(string root)
    {
        try
        {
            return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
