using Android.Graphics;
using SkiaSharp;
using Xamarin.Google.MLKit.Vision.Common;
using Xamarin.Google.MLKit.Vision.Text;
using Xamarin.Google.MLKit.Vision.Text.Latin;

namespace NebulaReader.Services;

public sealed partial class PdfOcrService
{
    private partial Task<PdfOcrPixelResult> RecognizePlatformAsync(SKBitmap bitmap,
        string language, CancellationToken ct) => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = encoded.ToArray();
        using var androidBitmap = BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length)
            ?? throw new InvalidOperationException("No se pudo preparar la página para OCR.");
        using var input = InputImage.FromBitmap(androidBitmap, 0);
        using var options = new TextRecognizerOptions.Builder().Build();
        using var recognizer = TextRecognition.GetClient(options);
        var recognized = Android.Gms.Tasks.TasksClass.Await(recognizer.Process(input))
            as Xamarin.Google.MLKit.Vision.Text.Text
            ?? throw new InvalidOperationException("El motor OCR no devolvió un resultado.");
        ct.ThrowIfCancellationRequested();
        var lines = new List<PdfOcrPixelLine>();
        foreach (var block in recognized.TextBlocks)
        foreach (var line in block.Lines)
        {
            var box = line.BoundingBox;
            if (box == null || string.IsNullOrWhiteSpace(line.Text)) continue;
            var words = line.Elements.Where(element => element.BoundingBox != null &&
                    !string.IsNullOrWhiteSpace(element.Text))
                .Select(element =>
                {
                    var bounds = element.BoundingBox!;
                    return new PdfOcrPixelWord(element.Text, bounds.Left, bounds.Top,
                        bounds.Width(), bounds.Height());
                }).ToArray();
            lines.Add(new PdfOcrPixelLine(line.Text, box.Left, box.Top, box.Width(), box.Height(), words));
        }
        return new PdfOcrPixelResult(lines);
    }, ct);
}
