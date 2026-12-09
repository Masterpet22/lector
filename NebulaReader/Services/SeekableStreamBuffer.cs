namespace NebulaReader.Services;

/// <summary>
/// Helpers for inspecting stream headers and materializing non-seekable streams (e.g. Android SAF)
/// onto a DeleteOnClose disk cache without losing prefetched header bytes.
/// </summary>
public static class SeekableStreamBuffer
{
    public static async Task<int> ReadHeaderBytesAsync(Stream stream, byte[] buffer, CancellationToken ct = default)
    {
        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), ct).ConfigureAwait(false);
            if (read == 0) break;
            totalRead += read;
        }

        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        return totalRead;
    }

    public static async Task<Stream> EnsureSeekableAsync(
        Stream stream,
        ReadOnlyMemory<byte> prefetchedHeader,
        string tempDirectory,
        CancellationToken ct = default)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
            return stream;
        }

        Directory.CreateDirectory(tempDirectory);
        var tempPath = Path.Combine(tempDirectory, $"nebula_{Guid.NewGuid():N}.tmp");

        var backingStream = new FileStream(
            tempPath,
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);

        try
        {
            if (!prefetchedHeader.IsEmpty)
            {
                await backingStream.WriteAsync(prefetchedHeader, ct).ConfigureAwait(false);
            }

            await stream.CopyToAsync(backingStream, 81920, ct).ConfigureAwait(false);
            await stream.DisposeAsync().ConfigureAwait(false);
            backingStream.Position = 0;
            return backingStream;
        }
        catch
        {
            await backingStream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
