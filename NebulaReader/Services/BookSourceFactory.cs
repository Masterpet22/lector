using NebulaReader.Models;

namespace NebulaReader.Services;

/// <summary>
/// Inspecciona extensión y cabecera (magic bytes) de archivos o URIs para devolver el IBookSource adecuado.
/// </summary>
public partial class BookSourceFactory : IBookSourceFactory
{
    private const int HeaderInspectLength = 1024;
    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();
    private static readonly byte[] RarMagicPrefix = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07];
    private static readonly byte[] SevenZipMagic = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
    private static readonly byte[] TarUstarMagic = "ustar"u8.ToArray();

    public async Task<IBookSource> CreateAsync(string filePathOrUri, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePathOrUri);
        ct.ThrowIfCancellationRequested();

        var (stream, title, extensionHint, isDirectPathOrContentUri) =
            await OpenSourceStreamAsync(filePathOrUri, ct).ConfigureAwait(false);

        try
        {
            var header = new byte[HeaderInspectLength];
            var bytesRead = await ReadHeaderBytesAsync(stream, header, ct).ConfigureAwait(false);
            var format = DetectFormat(header.AsSpan(0, bytesRead), extensionHint);

            if (format == BookFormat.Pdf)
            {
                if (isDirectPathOrContentUri)
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                    return await PdfBookSource.OpenAsync(filePathOrUri, title, ct).ConfigureAwait(false);
                }

                var seekablePdfStream = await EnsureSeekableAsync(stream, header.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                try
                {
                    return await PdfBookSource.OpenAsync(title, seekablePdfStream, ct).ConfigureAwait(false);
                }
                finally
                {
                    await seekablePdfStream.DisposeAsync().ConfigureAwait(false);
                }
            }

            if (format is BookFormat.Cbz or BookFormat.Cbr or BookFormat.Cb7 or BookFormat.Cbt or BookFormat.Epub)
            {
                var seekableStream = await EnsureSeekableAsync(stream, header.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                try
                {
                    return format switch
                    {
                        BookFormat.Cbz => new CbzBookSource(title, seekableStream, leaveOpen: false),
                        BookFormat.Cbr => new CbrBookSource(title, seekableStream, leaveOpen: false),
                        BookFormat.Cb7 => new Cb7BookSource(title, seekableStream, leaveOpen: false),
                        BookFormat.Cbt => new CbtBookSource(title, seekableStream, leaveOpen: false),
                        _ => new EpubBookSource(title, seekableStream)
                    };
                }
                catch
                {
                    await seekableStream.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            await stream.DisposeAsync().ConfigureAwait(false);
            throw new NotSupportedException($"Formato no soportado para '{filePathOrUri}'. Se esperaba CBZ, CBR, CB7, CBT, PDF o EPUB.");
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<BookFormat> DetectFormatAsync(string filePathOrUri, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePathOrUri);
        ct.ThrowIfCancellationRequested();

        var (stream, _, extensionHint, _) = await OpenSourceStreamAsync(filePathOrUri, ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var header = new byte[HeaderInspectLength];
            var bytesRead = await ReadHeaderBytesAsync(stream, header, ct).ConfigureAwait(false);
            return DetectFormat(header.AsSpan(0, bytesRead), extensionHint);
        }
    }

    public async Task<BookMetadata> ExtractMetadataAsync(string filePathOrUri, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePathOrUri);
        ct.ThrowIfCancellationRequested();

        var (stream, title, extensionHint, _) = await OpenSourceStreamAsync(filePathOrUri, ct).ConfigureAwait(false);
        try
        {
            var header = new byte[HeaderInspectLength];
            var bytesRead = await ReadHeaderBytesAsync(stream, header, ct).ConfigureAwait(false);
            var format = DetectFormat(header.AsSpan(0, bytesRead), extensionHint);

            if (format == BookFormat.Unknown)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                return new BookMetadata(null, Array.Empty<string>(), null);
            }

            if (format == BookFormat.Pdf && stream.CanSeek)
            {
                await using (stream.ConfigureAwait(false))
                {
                    return BookMetadataExtractor.ExtractFromStream(stream, format, title);
                }
            }

            var seekableStream = await EnsureSeekableAsync(stream, header.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
            await using (seekableStream.ConfigureAwait(false))
            {
                return BookMetadataExtractor.ExtractFromStream(seekableStream, format, title);
            }
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public BookFormat DetectFormat(ReadOnlySpan<byte> headerBytes, string? fileNameOrExtension = null)
    {
        // 1. Inspección por magic bytes (prevalece frente a extensiones mal renombradas)
        if (IsZipSignature(headerBytes))
        {
            return fileNameOrExtension?.EndsWith(".epub", StringComparison.OrdinalIgnoreCase) == true ||
                headerBytes.IndexOf("application/epub+zip"u8) >= 0 ? BookFormat.Epub : BookFormat.Cbz;
        }

        if (headerBytes.Length >= RarMagicPrefix.Length &&
            headerBytes[..RarMagicPrefix.Length].SequenceEqual(RarMagicPrefix))
        {
            return BookFormat.Cbr;
        }

        if (headerBytes.Length >= SevenZipMagic.Length &&
            headerBytes[..SevenZipMagic.Length].SequenceEqual(SevenZipMagic))
        {
            return BookFormat.Cb7;
        }

        if (headerBytes.Length >= 257 + TarUstarMagic.Length &&
            headerBytes.Slice(257, TarUstarMagic.Length).SequenceEqual(TarUstarMagic))
        {
            return BookFormat.Cbt;
        }

        if (headerBytes.Length >= PdfMagic.Length &&
            headerBytes.IndexOf(PdfMagic) >= 0)
        {
            return BookFormat.Pdf;
        }

        // 2. Respaldo por extensión cuando no fue posible determinar por cabecera
        return DetectFormatByExtension(fileNameOrExtension);
    }

    private static bool IsZipSignature(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0x50 || bytes[1] != 0x4B)
        {
            return false;
        }

        return (bytes[2] == 0x03 && bytes[3] == 0x04)
            || (bytes[2] == 0x05 && bytes[3] == 0x06)
            || (bytes[2] == 0x07 && bytes[3] == 0x08);
    }

    private static BookFormat DetectFormatByExtension(string? fileNameOrExtension)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrExtension))
        {
            return BookFormat.Unknown;
        }

        var ext = fileNameOrExtension.StartsWith('.')
            ? fileNameOrExtension
            : Path.GetExtension(fileNameOrExtension);

        return ext.ToLowerInvariant() switch
        {
            ".cbz" or ".zip" => BookFormat.Cbz,
            ".cbr" or ".rar" => BookFormat.Cbr,
            ".cb7" or ".7z" => BookFormat.Cb7,
            ".cbt" or ".tar" => BookFormat.Cbt,
            ".pdf" => BookFormat.Pdf,
            ".epub" => BookFormat.Epub,
            _ => BookFormat.Unknown
        };
    }

    private async Task<(Stream Stream, string Title, string? ExtensionHint, bool IsDirectPathOrContentUri)> OpenSourceStreamAsync(
        string filePathOrUri,
        CancellationToken ct)
    {
        if (filePathOrUri.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            var localPath = new Uri(filePathOrUri).LocalPath;
            return (File.OpenRead(localPath), Path.GetFileNameWithoutExtension(localPath), Path.GetFileName(localPath), true);
        }

        if (!Uri.TryCreate(filePathOrUri, UriKind.Absolute, out var parsedUri) || parsedUri.IsFile)
        {
            return (File.OpenRead(filePathOrUri), Path.GetFileNameWithoutExtension(filePathOrUri), Path.GetFileName(filePathOrUri), true);
        }

        var (platformStream, title, fileName) = await OpenPlatformUriAsync(filePathOrUri, ct).ConfigureAwait(false);
        return (platformStream, title, fileName, true);
    }

    private static Task<int> ReadHeaderBytesAsync(Stream stream, byte[] buffer, CancellationToken ct) =>
        SeekableStreamBuffer.ReadHeaderBytesAsync(stream, buffer, ct);

    private static Task<Stream> EnsureSeekableAsync(Stream stream, ReadOnlyMemory<byte> prefetchedHeader, CancellationToken ct) =>
        SeekableStreamBuffer.EnsureSeekableAsync(
            stream,
            prefetchedHeader,
            Path.Combine(FileSystem.CacheDirectory, "stream_cache"),
            ct);

    private partial Task<(Stream Stream, string Title, string? FileName)> OpenPlatformUriAsync(string uriString, CancellationToken ct);
}

