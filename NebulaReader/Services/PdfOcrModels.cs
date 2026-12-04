namespace NebulaReader.Services;

public sealed record PdfOcrWord(string Text, double Left, double Bottom, double Right, double Top,
    double? Confidence = null);

public sealed record PdfOcrLine(string Text, double Left, double Bottom, double Right, double Top,
    IReadOnlyList<PdfOcrWord> Words);

public sealed record PdfOcrResult(int PageNumber, string Language, string EngineVersion,
    IReadOnlyList<PdfOcrLine> Lines, double? TextAngle = null)
{
    public bool HasText => Lines.Any(line => !string.IsNullOrWhiteSpace(line.Text));
}

public static class PdfOcrPageComposer
{
    public static bool NeedsOcr(PdfTextPage page) =>
        page.Text.Sum(block => block.Text.Count(char.IsLetterOrDigit)) < 40;

    public static PdfTextPage WithRecognizedText(PdfTextPage page, PdfOcrResult result)
    {
        if (result.PageNumber != page.Number) throw new ArgumentException("La página OCR no coincide.", nameof(result));
        if (!result.HasText) return page;
        var sparseIllustratedPage = result.Lines.Count <= 8 &&
            result.Lines.Sum(line => line.Text.Count(char.IsLetterOrDigit)) < 100;
        return page with
        {
            Text = result.Lines.Where(line => !string.IsNullOrWhiteSpace(line.Text))
                .Select(line => new PdfTextElement(line.Text, line.Left, line.Bottom, line.Right, line.Top))
                .ToArray(),
            // Keep a cover or other illustrated page with only a few recognized words.
            // Dense scans use the reflowed text in place of the full-page raster.
            Images = page.Images.Where(image =>
                sparseIllustratedPage ||
                (image.Right - image.Left) * (image.Top - image.Bottom) <
                    page.Width * page.Height * .85).ToArray()
        };
    }

    public static IReadOnlyList<PdfOcrLine> OrderReadingLines(
        IReadOnlyList<PdfOcrLine> lines, double pageWidth)
    {
        var ordinary = lines.Where(line => line.Right - line.Left < pageWidth * .65)
            .OrderBy(line => line.Left).ToArray();
        if (ordinary.Length < 4) return lines;
        var gapIndex = -1;
        var largestGap = pageWidth * .2;
        for (var i = 0; i < ordinary.Length - 1; i++)
        {
            var gap = ordinary[i + 1].Left - ordinary[i].Left;
            if (gap <= largestGap) continue;
            largestGap = gap;
            gapIndex = i;
        }
        if (gapIndex < 1 || gapIndex > ordinary.Length - 3) return lines;
        var left = ordinary[..(gapIndex + 1)];
        var right = ordinary[(gapIndex + 1)..];
        if (right.Min(line => line.Left) - left.Max(line => line.Right) < pageWidth * .04)
            return lines;
        var overlap = Math.Min(left.Max(line => line.Top), right.Max(line => line.Top)) -
            Math.Max(left.Min(line => line.Bottom), right.Min(line => line.Bottom));
        var shorterColumn = Math.Min(left.Max(line => line.Top) - left.Min(line => line.Bottom),
            right.Max(line => line.Top) - right.Min(line => line.Bottom));
        if (overlap < shorterColumn * .4) return lines;

        var bodyTop = Math.Max(left.Max(line => line.Top), right.Max(line => line.Top));
        var wide = lines.Except(ordinary).ToArray();
        return wide.Where(line => line.Bottom >= bodyTop)
            .OrderByDescending(line => line.Top)
            .Concat(left.OrderByDescending(line => line.Top))
            .Concat(right.OrderByDescending(line => line.Top))
            .Concat(wide.Where(line => line.Bottom < bodyTop).OrderByDescending(line => line.Top))
            .ToArray();
    }

    public static (double Left, double Bottom, double Right, double Top)? BoundsForRange(
        PdfOcrResult result, int start, int length)
    {
        if (start < 0 || length <= 0) return null;
        var matched = new List<PdfOcrWord>();
        var lineStart = 0;
        foreach (var line in result.Lines)
        {
            var from = 0;
            foreach (var word in line.Words)
            {
                var index = line.Text.IndexOf(word.Text, from, StringComparison.OrdinalIgnoreCase);
                if (index < 0) continue;
                var absolute = lineStart + index;
                if (absolute < start + length && absolute + word.Text.Length > start)
                    matched.Add(word);
                from = index + word.Text.Length;
            }
            lineStart += line.Text.Length;
        }
        if (matched.Count == 0) return null;
        return (matched.Min(word => word.Left), matched.Min(word => word.Bottom),
            matched.Max(word => word.Right), matched.Max(word => word.Top));
    }

    public static (double Left, double Bottom, double Right, double Top) ToPdfBox(
        double x, double y, double width, double height, int pixelWidth, int pixelHeight,
        double pageWidth, double pageHeight)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(pixelWidth));
        var left = Math.Clamp(x / pixelWidth * pageWidth, 0, pageWidth);
        var right = Math.Clamp((x + width) / pixelWidth * pageWidth, 0, pageWidth);
        var top = Math.Clamp((pixelHeight - y) / pixelHeight * pageHeight, 0, pageHeight);
        var bottom = Math.Clamp((pixelHeight - y - height) / pixelHeight * pageHeight, 0, pageHeight);
        return (Math.Min(left, right), Math.Min(bottom, top), Math.Max(left, right), Math.Max(bottom, top));
    }
}
