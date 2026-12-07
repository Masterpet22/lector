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
        var orderedLines = OrderReadingLines(result.Lines, page.Width);
        var sparseIllustratedPage = orderedLines.Count <= 8 &&
            orderedLines.Sum(line => line.Text.Count(char.IsLetterOrDigit)) < 100;
        return page with
        {
            Text = orderedLines.Where(line => !string.IsNullOrWhiteSpace(line.Text))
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
        if (lines.Count <= 1) return lines.Select(NormalizeLineWords).ToArray();

        var ordinary = lines.Where(line => line.Right - line.Left < pageWidth * .65)
            .OrderBy(line => line.Left).ToArray();
        if (ordinary.Length < 4) return SortLinesInReadingOrder(lines);
        var gapIndex = -1;
        var largestGap = pageWidth * .2;
        for (var i = 0; i < ordinary.Length - 1; i++)
        {
            var gap = ordinary[i + 1].Left - ordinary[i].Left;
            if (gap <= largestGap) continue;
            largestGap = gap;
            gapIndex = i;
        }
        if (gapIndex < 1 || gapIndex > ordinary.Length - 3) return SortLinesInReadingOrder(lines);
        var left = ordinary[..(gapIndex + 1)];
        var right = ordinary[(gapIndex + 1)..];
        if (right.Min(line => line.Left) - left.Max(line => line.Right) < pageWidth * .04)
            return SortLinesInReadingOrder(lines);
        var overlap = Math.Min(left.Max(line => line.Top), right.Max(line => line.Top)) -
            Math.Max(left.Min(line => line.Bottom), right.Min(line => line.Bottom));
        var shorterColumn = Math.Min(left.Max(line => line.Top) - left.Min(line => line.Bottom),
            right.Max(line => line.Top) - right.Min(line => line.Bottom));
        if (overlap < shorterColumn * .4) return SortLinesInReadingOrder(lines);

        var bodyTop = Math.Max(left.Max(line => line.Top), right.Max(line => line.Top));
        var wide = lines.Except(ordinary).ToArray();
        return SortLinesInReadingOrder(wide.Where(line => line.Bottom >= bodyTop).ToArray())
            .Concat(SortLinesInReadingOrder(left))
            .Concat(SortLinesInReadingOrder(right))
            .Concat(SortLinesInReadingOrder(wide.Where(line => line.Bottom < bodyTop).ToArray()))
            .ToArray();
    }

    private static IReadOnlyList<PdfOcrLine> SortLinesInReadingOrder(IReadOnlyList<PdfOcrLine> lines)
    {
        if (lines.Count == 0) return [];
        if (lines.Count == 1) return [NormalizeLineWords(lines[0])];

        // Start in strict top-to-bottom order by vertical center (PDF Y grows upward).
        var byY = lines
            .OrderByDescending(line => (line.Top + line.Bottom) * 0.5)
            .ThenByDescending(line => line.Top)
            .ThenBy(line => line.Left)
            .ToArray();

        // Cluster horizontally disjoint, vertically aligned fragments into the same visual row
        // so side-by-side fragments sort left-to-right while vertically stacked lines stay top-to-bottom.
        var rows = new List<List<PdfOcrLine>>();
        var rowBounds = new List<(double Bottom, double Top)>();

        foreach (var line in byY)
        {
            var placed = false;
            var lineHeight = Math.Max(1.0, line.Top - line.Bottom);
            var lineWidth = Math.Max(1.0, line.Right - line.Left);

            for (var r = rows.Count - 1; r >= 0; r--)
            {
                var (rowBottom, rowTop) = rowBounds[r];
                var rowHeight = Math.Max(1.0, rowTop - rowBottom);
                var vOverlap = Math.Min(rowTop, line.Top) - Math.Max(rowBottom, line.Bottom);
                if (vOverlap < Math.Min(rowHeight, lineHeight) * 0.45)
                {
                    // Because byY is sorted descending by CenterY, older rows are even higher up.
                    if (line.Top < rowBottom) break;
                    continue;
                }

                // Stacked lines (e.g., "EL" nestled above "SEÑOR") overlap horizontally and must stay separate rows.
                var overlapsHorizontally = rows[r].Any(existing =>
                {
                    var existingWidth = Math.Max(1.0, existing.Right - existing.Left);
                    var hOverlap = Math.Min(existing.Right, line.Right) - Math.Max(existing.Left, line.Left);
                    return hOverlap > Math.Min(existingWidth, lineWidth) * 0.25;
                });
                if (overlapsHorizontally) continue;

                rows[r].Add(line);
                rowBounds[r] = (Math.Min(rowBottom, line.Bottom), Math.Max(rowTop, line.Top));
                placed = true;
                break;
            }

            if (!placed)
            {
                rows.Add([line]);
                rowBounds.Add((line.Bottom, line.Top));
            }
        }

        var ordered = new List<PdfOcrLine>(lines.Count);
        foreach (var row in rows)
        {
            row.Sort((a, b) => a.Left.CompareTo(b.Left));
            foreach (var line in row)
                ordered.Add(NormalizeLineWords(line));
        }
        return ordered;
    }

    private static PdfOcrLine NormalizeLineWords(PdfOcrLine line)
    {
        if (line.Words.Count <= 1) return line;
        for (var i = 1; i < line.Words.Count; i++)
        {
            if (line.Words[i].Left < line.Words[i - 1].Left)
                return line with { Words = line.Words.OrderBy(w => w.Left).ToArray() };
        }
        return line;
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
