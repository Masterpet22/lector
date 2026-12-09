using System.IO.Compression;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public sealed class SeekableStreamBufferTests
{
    private sealed class NonSeekableWrapperStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task NonSeekableStreamPreservesPrefetchedHeaderBytesInFullArchive()
    {
        // Build a valid > 2 KB ZIP archive (CBZ-like) so header read (1024 bytes) splits the archive.
        using var zipBytes = new MemoryStream();
        using (var archive = new ZipArchive(zipBytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("001.bin", CompressionLevel.NoCompression);
            using var entryStream = entry.Open();
            var payload = new byte[4096];
            for (var i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 31 & 0xFF);
            entryStream.Write(payload, 0, payload.Length);
        }
        var expected = zipBytes.ToArray();
        Assert.True(expected.Length > 2048);

        var tempDir = Path.Combine(Path.GetTempPath(), $"nebula_seek_test_{Guid.NewGuid():N}");
        try
        {
            using var nonSeekable = new NonSeekableWrapperStream(new MemoryStream(expected));
            var header = new byte[1024];
            var read = await SeekableStreamBuffer.ReadHeaderBytesAsync(nonSeekable, header);
            Assert.Equal(1024, read);
            Assert.Equal((byte)'P', header[0]);
            Assert.Equal((byte)'K', header[1]);

            await using var seekable = await SeekableStreamBuffer.EnsureSeekableAsync(
                nonSeekable, header.AsMemory(0, read), tempDir);
            Assert.True(seekable.CanSeek);
            Assert.Equal(0, seekable.Position);
            Assert.Equal(expected.Length, seekable.Length);

            using var actual = new MemoryStream();
            await seekable.CopyToAsync(actual);
            Assert.Equal(expected, actual.ToArray());

            // Verify ZIP opens cleanly without header corruption.
            seekable.Position = 0;
            using var reopened = new ZipArchive(seekable, ZipArchiveMode.Read, leaveOpen: true);
            Assert.Single(reopened.Entries);
            Assert.Equal("001.bin", reopened.Entries[0].FullName);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SeekableStreamRewindsWithoutCreatingTempFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"nebula_seek_noop_{Guid.NewGuid():N}");
        var data = "%PDF-1.7\n1 0 obj\n<<>>\nendobj\n"u8.ToArray();
        using var mem = new MemoryStream(data);
        var header = new byte[1024];
        var read = await SeekableStreamBuffer.ReadHeaderBytesAsync(mem, header);
        Assert.Equal(data.Length, read);
        Assert.Equal(0, mem.Position);

        var result = await SeekableStreamBuffer.EnsureSeekableAsync(mem, header.AsMemory(0, read), tempDir);
        Assert.Same(mem, result);
        Assert.Equal(0, result.Position);
        Assert.False(Directory.Exists(tempDir));
    }
}
