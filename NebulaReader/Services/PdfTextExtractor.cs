using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Content;
using SkiaSharp;

namespace NebulaReader.Services;

public sealed record PdfTextElement(string Text, double Left, double Bottom, double Right, double Top);
public sealed record PdfImageElement(byte[] Data, double Left, double Bottom, double Right, double Top,
    string MimeType = "image/png");
public sealed record PdfTextPage(int Number, double Width, double Height,
    IReadOnlyList<PdfTextElement> Text, IReadOnlyList<PdfImageElement> Images)
{
    public bool HasText => Text.Any(item => !string.IsNullOrWhiteSpace(item.Text));
}

/// <summary>Extracts one PDF page at a time. Coordinates use PDF points from the lower left.</summary>
public sealed class PdfTextExtractor : IDisposable
{
    private readonly Stream _stream;
    private readonly PdfDocument _document;
    private readonly string? _temporaryPath;
    private bool _disposed;
    public int PageCount => _document.NumberOfPages;

    private PdfTextExtractor(Stream stream, string? temporaryPath)
    {
        _stream = stream;
        _temporaryPath = temporaryPath;
        try { _document = PdfDocument.Open(stream); }
        catch { stream.Dispose(); if (temporaryPath != null) File.Delete(temporaryPath); throw; }
    }

    public static PdfTextExtractor Open(Stream stream) => new(stream, null);

    public static async Task<PdfTextExtractor> OpenAsync(string pathOrUri, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrUri);
#if ANDROID
        if (pathOrUri.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            var source = Android.App.Application.Context.ContentResolver?.OpenInputStream(Android.Net.Uri.Parse(pathOrUri)!)
                ?? throw new FileNotFoundException("No se pudo abrir el PDF.", pathOrUri);
            var tempPath = Path.Combine(FileSystem.CacheDirectory, $"pdf_text_{Guid.NewGuid():N}.tmp");
            try
            {
                await using (source)
                await using (var target = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 81920, FileOptions.Asynchronous))
                    await source.CopyToAsync(target, ct).ConfigureAwait(false);
                return new PdfTextExtractor(File.OpenRead(tempPath), tempPath);
            }
            catch { File.Delete(tempPath); throw; }
        }
#endif
        ct.ThrowIfCancellationRequested();
        var path = pathOrUri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
            ? new Uri(pathOrUri).LocalPath : pathOrUri;
        return new PdfTextExtractor(File.OpenRead(path), null);
    }

    public PdfTextPage ExtractPage(int pageNumber, bool includeImages = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pageNumber < 1 || pageNumber > PageCount) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        var page = _document.GetPage(pageNumber);
        var words = page.GetWords(NearestNeighbourWordExtractor.Instance).ToArray();
        var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
        var ordered = new UnsupervisedReadingOrderDetector(5,
            UnsupervisedReadingOrderDetector.SpatialReasoningRules.ColumnWise,
            useRenderingOrder: false).Get(blocks);
        var images = new List<PdfImageElement>();
        var imageBytes = 0;
        if (includeImages)
        {
            foreach (var image in page.GetImages())
            {
                if (images.Count >= 16 || imageBytes >= 8_000_000) break;
                if (image.IsImageMask || image.WidthInSamples <= 0 || image.HeightInSamples <= 0 ||
                    (long)image.WidthInSamples * image.HeightInSamples > 8_000_000)
                    continue;
                try
                {
                    if (!TryGetDisplayImage(image, out var data, out var mimeType) ||
                        data.Length > 3_000_000 || imageBytes + data.Length > 8_000_000) continue;
                    var bounds = image.BoundingBox;
                    if (images.Any(existing => Math.Abs(existing.Left - bounds.Left) < 0.5 &&
                        Math.Abs(existing.Bottom - bounds.Bottom) < 0.5 &&
                        Math.Abs(existing.Right - bounds.Right) < 0.5 &&
                        Math.Abs(existing.Top - bounds.Top) < 0.5 &&
                        existing.Data.AsSpan().SequenceEqual(data))) continue;
                    images.Add(new PdfImageElement(data, bounds.Left, bounds.Bottom,
                        bounds.Right, bounds.Top, mimeType));
                    imageBytes += data.Length;
                }
                catch { /* The original page still shows images unsupported by this decoder. */ }
            }
        }
        var text = RejoinDropCaps(ordered.SelectMany(block =>
        {
            var bounds = block.BoundingBox;
            var whole = new PdfTextElement(block.Text, bounds.Left, bounds.Bottom, bounds.Right, bounds.Top);
            if (images.Count == 0 || block.TextLines.Count < 2) return [whole];
            var lines = block.TextLines.Select(line => new PdfTextElement(line.Text,
                line.BoundingBox.Left, line.BoundingBox.Bottom,
                line.BoundingBox.Right, line.BoundingBox.Top)).ToArray();
            var parts = new List<PdfTextElement>();
            var start = 0;
            for (var i = 0; i < lines.Length - 1; i++)
            {
                var upper = lines[i];
                var lower = lines[i + 1];
                if (!images.Any(image => image.Top <= upper.Bottom + 2 &&
                    image.Bottom >= lower.Top - 2 &&
                    Math.Min(bounds.Right, image.Right) > Math.Max(bounds.Left, image.Left))) continue;
                parts.Add(MergeLines(lines, start, i));
                start = i + 1;
            }
            if (start == 0) return [whole];
            parts.Add(MergeLines(lines, start, lines.Length - 1));
            return parts;
        }).ToArray());
        return new PdfTextPage(pageNumber, page.Width, page.Height, text, images);
    }

    public PdfPageTextMap ExtractTextMap(int pageNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pageNumber < 1 || pageNumber > PageCount) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        var page = _document.GetPage(pageNumber);
        var words = page.GetWords(NearestNeighbourWordExtractor.Instance).ToArray();
        var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
        var ordered = new UnsupervisedReadingOrderDetector(5,
            UnsupervisedReadingOrderDetector.SpatialReasoningRules.ColumnWise,
            useRenderingOrder: false).Get(blocks);
        var mapped = ordered.SelectMany(block => block.TextLines)
            .SelectMany(line => line.Words)
            .Select(word => (word.Text, word.BoundingBox.Left, word.BoundingBox.Bottom,
                word.BoundingBox.Right, word.BoundingBox.Top)).ToArray();
        return new PdfPageTextMap(page.Width, page.Height, mapped);
    }

    private static PdfTextElement MergeLines(IReadOnlyList<PdfTextElement> lines, int start, int end)
    {
        var slice = lines.Skip(start).Take(end - start + 1).ToArray();
        return new PdfTextElement(string.Join('\n', slice.Select(line => line.Text)),
            slice.Min(line => line.Left), slice.Min(line => line.Bottom),
            slice.Max(line => line.Right), slice.Max(line => line.Top));
    }

    private static bool TryGetDisplayImage(IPdfImage image, out byte[] data, out string mimeType)
    {
        data = [];
        mimeType = "image/png";
        if (image.TryGetPng(out var png)) data = png;
        else
        {
            // PdfPig deliberately does not transcode JPEG. Its DCT bytes can be shown by WebView.
            var raw = image.RawBytes;
            if (raw.Length < 4 || raw[0] != 0xFF || raw[1] != 0xD8 ||
                raw[^2] != 0xFF || raw[^1] != 0xD9) return false;
            data = raw.ToArray();
            mimeType = "image/jpeg";
        }
        if (data.Length > 3_000_000 || image.MaskImage is not { } mask) return data.Length <= 3_000_000;

        // A PDF soft mask is stored separately from the picture. Preserve its alpha in the
        // reflowed copy; the original page remains available if a mask cannot be decoded.
        byte[] maskData;
        if (mask.TryGetPng(out var maskPng)) maskData = maskPng;
        else
        {
            var rawMask = mask.RawBytes;
            if (rawMask.Length > 3_000_000) return false;
            maskData = rawMask.ToArray();
        }
        using var picture = SKBitmap.Decode(data);
        using var alpha = SKBitmap.Decode(maskData);
        if (picture == null || alpha == null || picture.Width != alpha.Width ||
            picture.Height != alpha.Height) return false;
        for (var y = 0; y < picture.Height; y++)
        for (var x = 0; x < picture.Width; x++)
        {
            var color = picture.GetPixel(x, y);
            var maskValue = alpha.GetPixel(x, y).Red;
            picture.SetPixel(x, y, color.WithAlpha((byte)(color.Alpha * maskValue / 255)));
        }
        using var encoded = picture.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded == null) return false;
        data = encoded.ToArray();
        mimeType = "image/png";
        return data.Length <= 3_000_000;
    }

    internal static PdfTextElement[] RejoinDropCaps(IReadOnlyList<PdfTextElement> blocks)
    {
        var result = blocks.ToArray();
        var removed = new bool[result.Length];
        for (var index = 0; index < result.Length; index++)
        {
            var initial = result[index];
            var letter = initial.Text.Trim();
            if (letter.Length != 1 || !char.IsUpper(letter[0])) continue;
            var height = initial.Top - initial.Bottom;
            if (height <= 0) continue;

            var target = -1;
            var closest = double.MaxValue;
            for (var candidate = 0; candidate < result.Length; candidate++)
            {
                if (candidate == index || removed[candidate]) continue;
                var body = result[candidate];
                var bodyText = body.Text.TrimStart();
                if (bodyText.Length == 0 || !char.IsLower(bodyText[0]) ||
                    Math.Abs(body.Left - initial.Left) > Math.Max(8, height * 0.5) ||
                    body.Right <= initial.Right || body.Bottom >= initial.Bottom ||
                    initial.Top < body.Top || initial.Top - body.Top > height * 0.6 ||
                    body.Top - initial.Bottom > height * 1.2)
                    continue;
                var distance = Math.Abs(body.Top - initial.Top) + Math.Abs(body.Left - initial.Left);
                if (distance >= closest) continue;
                closest = distance;
                target = candidate;
            }
            if (target < 0) continue;
            var paragraph = result[target];
            result[target] = paragraph with
            {
                Text = letter + paragraph.Text.TrimStart(),
                Left = Math.Min(initial.Left, paragraph.Left),
                Top = Math.Max(initial.Top, paragraph.Top)
            };
            removed[index] = true;
        }
        return result.Where((_, index) => !removed[index]).ToArray();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _document.Dispose();
        _stream.Dispose();
        if (_temporaryPath != null) File.Delete(_temporaryPath);
    }
}
