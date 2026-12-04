using SkiaSharp;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace NebulaReader.Services;

public sealed partial class PdfOcrService
{
    private async partial Task<PdfOcrPixelResult> RecognizePlatformAsync(SKBitmap bitmap,
        string language, CancellationToken ct)
    {
        var installedLanguage = language == "auto" ? null :
            OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(candidate =>
                candidate.LanguageTag.Equals(language, StringComparison.OrdinalIgnoreCase) ||
                candidate.LanguageTag.StartsWith(language + "-", StringComparison.OrdinalIgnoreCase));
        var engine = language == "auto"
            ? OcrEngine.TryCreateFromUserProfileLanguages()
            : installedLanguage == null ? null : OcrEngine.TryCreateFromLanguage(installedLanguage);
        if (engine == null)
            throw new NotSupportedException($"El idioma OCR {language} no está instalado en Windows. Instálalo en Idioma y región o elige otro idioma.");

        var imageBytes = await Task.Run(() =>
        {
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }, ct).ConfigureAwait(false);
        using var buffer = new MemoryStream(imageBytes);
        using var source = buffer.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(source).AsTask(ct).ConfigureAwait(false);
        using var software = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore).AsTask(ct).ConfigureAwait(false);
        var recognized = await engine.RecognizeAsync(software).AsTask(ct).ConfigureAwait(false);
        var lines = recognized.Lines.Where(line => !string.IsNullOrWhiteSpace(line.Text) &&
                line.Words.Count > 0)
            .Select(line =>
            {
                var words = line.Words.Select(word =>
                {
                    var box = word.BoundingRect;
                    return new PdfOcrPixelWord(word.Text, box.X, box.Y, box.Width, box.Height);
                }).ToArray();
                var left = words.Min(word => word.X);
                var top = words.Min(word => word.Y);
                var right = words.Max(word => word.X + word.Width);
                var bottom = words.Max(word => word.Y + word.Height);
                return new PdfOcrPixelLine(line.Text, left, top, right - left, bottom - top, words);
            }).ToArray();
        return new PdfOcrPixelResult(lines, recognized.TextAngle);
    }
}
