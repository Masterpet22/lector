using SkiaSharp;

namespace NebulaReader.Services;

internal sealed record PdfOcrPixelWord(string Text, double X, double Y, double Width, double Height,
    double? Confidence = null);
internal sealed record PdfOcrPixelLine(string Text, double X, double Y, double Width, double Height,
    IReadOnlyList<PdfOcrPixelWord> Words);
internal sealed record PdfOcrPixelResult(IReadOnlyList<PdfOcrPixelLine> Lines, double? TextAngle = null);

/// <summary>Recognizes a single bounded bitmap at a time, entirely on the device.</summary>
public sealed partial class PdfOcrService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Task<PdfOcrResult> RecognizeAsync(SKBitmap bitmap, PdfTextPage page,
        string language, CancellationToken ct = default) =>
        RecognizeAsync(bitmap, page.Number, page.Width, page.Height, language, ct);

    public async Task<PdfOcrResult> RecognizeAsync(SKBitmap bitmap, int pageNumber,
        double pageWidth, double pageHeight, string language, CancellationToken ct = default)
    {
        if (language is not ("es" or "en" or "auto")) throw new ArgumentException("Idioma OCR no válido.");
        if (pageNumber < 1) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        if (pageWidth <= 0 || pageHeight <= 0) throw new ArgumentOutOfRangeException(nameof(pageWidth));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var pixels = await RecognizePlatformAsync(bitmap, language, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var lines = pixels.Lines.Where(line => !string.IsNullOrWhiteSpace(line.Text))
                .Select(line =>
                {
                    var rect = PdfOcrPageComposer.ToPdfBox(line.X, line.Y, line.Width, line.Height,
                        bitmap.Width, bitmap.Height, pageWidth, pageHeight);
                    var words = line.Words.Where(word => !string.IsNullOrWhiteSpace(word.Text))
                        .Select(word =>
                        {
                            var box = PdfOcrPageComposer.ToPdfBox(word.X, word.Y, word.Width, word.Height,
                                bitmap.Width, bitmap.Height, pageWidth, pageHeight);
                            return new PdfOcrWord(word.Text, box.Left, box.Bottom, box.Right, box.Top,
                                word.Confidence);
                        }).ToArray();
                    return new PdfOcrLine(line.Text, rect.Left, rect.Bottom, rect.Right, rect.Top, words);
                }).ToArray();
            return new PdfOcrResult(pageNumber, language, PdfOcrCache.CacheVersion,
                PdfOcrPageComposer.OrderReadingLines(lines, pageWidth),
                pixels.TextAngle);
        }
        finally { _gate.Release(); }
    }

    private partial Task<PdfOcrPixelResult> RecognizePlatformAsync(SKBitmap bitmap,
        string language, CancellationToken ct);
}
