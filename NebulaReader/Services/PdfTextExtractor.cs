using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace NebulaReader.Services;

public sealed record PdfTextElement(string Text, double Left, double Bottom, double Right, double Top);
public sealed record PdfImageElement(byte[] Png, double Left, double Bottom, double Right, double Top);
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
        var text = RejoinDropCaps(ordered.Select(block => new PdfTextElement(block.Text,
            block.BoundingBox.Left, block.BoundingBox.Bottom,
            block.BoundingBox.Right, block.BoundingBox.Top)).ToArray());
        var images = new List<PdfImageElement>();
        var imageBytes = 0;
        if (includeImages)
        {
            foreach (var image in page.GetImages())
            {
                if (images.Count >= 6 || imageBytes >= 8_000_000) break;
                if (image.IsImageMask || (long)image.WidthInSamples * image.HeightInSamples > 8_000_000)
                    continue;
                try
                {
                    if (image.TryGetPng(out var png) && png.Length <= 3_000_000 &&
                        imageBytes + png.Length <= 8_000_000)
                    {
                        images.Add(new PdfImageElement(png, image.BoundingBox.Left, image.BoundingBox.Bottom,
                            image.BoundingBox.Right, image.BoundingBox.Top));
                        imageBytes += png.Length;
                    }
                }
                catch { /* The original page still shows images unsupported by this decoder. */ }
            }
        }
        return new PdfTextPage(pageNumber, page.Width, page.Height, text, images);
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
