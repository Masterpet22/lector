using System.Globalization;
using System.Net;
using System.Text;
using NebulaReader.Models;

namespace NebulaReader.Services;

public static class PdfAdaptiveHtmlBuilder
{
    private sealed record ColumnBand(int StartBlock, int EndBlock, double Left, double Bottom, double Right, double Top,
        bool IsFullWidth);

    private sealed record ColumnLayout(IReadOnlyList<ColumnBand> Bands, bool HasMultipleColumns)
    {
        public ColumnBand? BandForBlock(int blockIndex)
        {
            for (var i = 0; i < Bands.Count; i++)
            {
                var band = Bands[i];
                if (blockIndex >= band.StartBlock && blockIndex <= band.EndBlock) return band;
            }
            return null;
        }
    }

    private sealed record InlinePlacement(PdfImageElement Image, int BlockIndex, int CharOffset,
        double EmHeight, double BaselineShiftEm);
    private sealed record BlockLinkSpan(int Start, int End, string Href);

    private sealed class ImageRow
    {
        public List<PdfImageElement> Images { get; } = [];
        public double Bottom { get; set; }
        public double Top { get; set; }
        public double Baseline { get; set; }
        public double AverageHeight { get; set; }

        public bool CanContain(PdfImageElement candidate)
        {
            var candHeight = Math.Max(candidate.Top - candidate.Bottom, 1.0);
            var refHeight = Math.Max(AverageHeight, 1.0);
            var minH = Math.Min(candHeight, refHeight);
            var vOverlap = Math.Min(Top, candidate.Top) - Math.Max(Bottom, candidate.Bottom);
            var sameBand = vOverlap >= minH * 0.5 ||
                (vOverlap > 0 && Math.Abs(candidate.Bottom - Baseline) <= Math.Max(4.0, minH * 0.35));
            if (!sameBand) return false;
            var candWidth = Math.Max(candidate.Right - candidate.Left, 1.0);
            return !Images.Any(existing =>
            {
                var existWidth = Math.Max(existing.Right - existing.Left, 1.0);
                var hOverlap = Math.Min(existing.Right, candidate.Right) - Math.Max(existing.Left, candidate.Left);
                return hOverlap > Math.Min(candWidth, existWidth) * 0.5;
            });
        }

        public void Add(PdfImageElement image)
        {
            var height = Math.Max(image.Top - image.Bottom, 1.0);
            if (Images.Count == 0)
            {
                Bottom = image.Bottom;
                Top = image.Top;
                Baseline = image.Bottom;
                AverageHeight = height;
            }
            else
            {
                Bottom = Math.Min(Bottom, image.Bottom);
                Top = Math.Max(Top, image.Top);
                AverageHeight = (AverageHeight * Images.Count + height) / (Images.Count + 1);
            }
            Images.Add(image);
        }
    }

    public static string Build(PdfTextPage page, BookReaderPreferences preferences)
    {
        var output = new StringBuilder();
        AppendDocumentHead(output, preferences);
        output.Append(page.HasText ? "</style></head><body>" : "</style></head><body class='image-only'>");
        AppendPageBodyContent(output, page);
        output.Append("</body></html>");
        return output.ToString();
    }

    /// <summary>
    /// Construye el documento HTML inicial para lectura continua vertical (múltiples páginas en flujo continuo).
    /// </summary>
    public static string BuildContinuousDocument(IReadOnlyList<PdfTextPage> pages, BookReaderPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var output = new StringBuilder();
        AppendDocumentHead(output, preferences);
        output.Append("</style></head><body class='continuous'><div id='nebula-stream'>");
        foreach (var page in pages)
        {
            AppendPageSection(output, page);
        }
        output.Append("</div></body></html>");
        return output.ToString();
    }

    /// <summary>
    /// Construye el fragmento HTML (separador + sección con data-page) de una página para inserción dinámica en el flujo continuo.
    /// </summary>
    public static string BuildContinuousPageFragment(PdfTextPage page)
    {
        var output = new StringBuilder();
        AppendPageSection(output, page);
        return output.ToString();
    }

    private static void AppendDocumentHead(StringBuilder output, BookReaderPreferences preferences)
    {
        output.Append("<!doctype html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1,maximum-scale=5'>");
        output.Append("<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; img-src data:; font-src data:; style-src 'unsafe-inline'; script-src 'none'; connect-src 'none'\">");
        output.Append("<style>html{background:#fff;}body{max-width:50rem;margin:auto;padding:1.2rem 1.4rem 4rem;line-height:1.65;overflow-wrap:break-word;}p{margin:0 0 1em;white-space:pre-line;}img{max-width:100%;height:auto;display:block;margin:1em auto;}");
        output.Append("img.pdf-inline-img{display:inline-block;width:auto;max-width:100%;margin:0 .16em;vertical-align:-0.08em;}");
        output.Append(".pdf-image-row{display:flex;flex-wrap:wrap;justify-content:center;align-items:center;gap:.6em;margin:1em 0;}.pdf-image-row img{margin:0;}");
        output.Append("body.image-only{max-width:none;padding:.5rem .5rem 4rem;}body.image-only img{width:100%;margin:0 auto 1rem;}");
        output.Append(".nebula-pdf-page[data-image-only='true'] img{width:100%;margin:0 auto 1rem;}");
        output.Append(".nebula-page-divider{display:flex;align-items:center;gap:.75rem;margin:1.8rem 0 1.2rem;opacity:.55;font-size:.75rem;letter-spacing:.08em;text-transform:uppercase;-webkit-user-select:none !important;user-select:none !important;}");
        output.Append(".nebula-page-divider::before,.nebula-page-divider::after{content:'';flex:1;height:1px;background:currentColor;opacity:.28;}");
        output.Append("</style><style id='nebula-font-face'>");
        output.Append(ReadingTextStyle.BuildFontFaceCss(preferences));
        output.Append("</style><style id='nebula-reader-style'>");
        output.Append(ReadingTextStyle.BuildThemeAndTypeCss(preferences));
    }

    private static void AppendPageSection(StringBuilder output, PdfTextPage page)
    {
        if (page.Number > 1)
        {
            output.Append("<div class='nebula-page-divider' data-divider-page='")
                .Append(page.Number)
                .Append("'>Página ")
                .Append(page.Number)
                .Append("</div>");
        }
        output.Append("<section class='nebula-pdf-page' data-page='")
            .Append(page.Number)
            .Append("' data-image-only='")
            .Append(page.HasText ? "false" : "true")
            .Append("'>");
        AppendPageBodyContent(output, page);
        output.Append("</section>");
    }

    private static void AppendPageBodyContent(StringBuilder output, PdfTextPage page)
    {
        var columns = BuildColumns(page.Text);
        var blockLines = page.Text.Select(GetLines).ToArray();
        var inlineByBlock = new Dictionary<int, List<InlinePlacement>>();
        var blockImages = new List<(PdfImageElement Image, int After)>();

        foreach (var image in page.Images)
        {
            var inline = TryFindInlinePlacement(page, blockLines, columns, image);
            if (inline != null)
            {
                if (!inlineByBlock.TryGetValue(inline.BlockIndex, out var list))
                {
                    list = [];
                    inlineByBlock[inline.BlockIndex] = list;
                }
                list.Add(inline);
            }
            else
            {
                blockImages.Add((image, FindInsertionIndex(page.Text, image, columns)));
            }
        }

        for (var i = -1; i < page.Text.Count; i++)
        {
            if (i >= 0)
            {
                output.Append("<p data-block='").Append(i).Append("'>");
                var blockLinks = BuildBlockLinkSpans(page.Text[i], blockLines[i], page.Links);
                if (inlineByBlock.TryGetValue(i, out var inlineList) && inlineList.Count > 0)
                    AppendBlockWithInlineImages(output, page.Text[i].Text, inlineList, blockLinks);
                else
                    AppendTextSegmentWithLinks(output, page.Text[i].Text, 0, page.Text[i].Text.Length, blockLinks);
                output.Append("</p>");
            }

            var slotImages = blockImages.Where(item => item.After == i).Select(item => item.Image).ToArray();
            if (slotImages.Length == 0) continue;
            AppendBlockImages(output, slotImages, page);
        }
    }

    internal static int FindInsertionIndex(IReadOnlyList<PdfTextElement> blocks, PdfImageElement image) =>
        FindInsertionIndex(blocks, image, BuildColumns(blocks));

    private static int FindInsertionIndex(IReadOnlyList<PdfTextElement> blocks, PdfImageElement image,
        ColumnLayout columns)
    {
        if (blocks.Count == 0) return -1;
        if (IsFullPageCoverWithSparseText(blocks, image)) return -1;

        var matching = SelectMatchingBlocks(blocks, image, columns);

        // First check blocks in the matched column that vertically overlap this image.
        var bestOverlapBlock = -1;
        var bestOverlapAmount = 0.0;
        var bestOverlapDistance = double.MaxValue;
        var imageMidY = (image.Top + image.Bottom) / 2;
        foreach (var i in matching)
        {
            var block = blocks[i];
            var vOverlap = Math.Min(block.Top, image.Top) - Math.Max(block.Bottom, image.Bottom);
            if (vOverlap <= 2) continue;
            var centerDistance = Math.Abs((block.Top + block.Bottom) / 2 - imageMidY);
            if (vOverlap > bestOverlapAmount + 0.5 ||
                (Math.Abs(vOverlap - bestOverlapAmount) <= 0.5 && centerDistance < bestOverlapDistance))
            {
                bestOverlapAmount = vOverlap;
                bestOverlapDistance = centerDistance;
                bestOverlapBlock = i;
            }
        }
        if (bestOverlapBlock >= 0)
        {
            var block = blocks[bestOverlapBlock];
            var blockHeight = Math.Max(block.Top - block.Bottom, 1.0);
            var imageHeight = Math.Max(image.Top - image.Bottom, 1.0);
            if (image.Left >= block.Right - 2 && imageHeight <= blockHeight * 2.5)
                return bestOverlapBlock;
            if (image.Right <= block.Left + 2 && imageHeight <= blockHeight * 2.5)
                return bestOverlapBlock - 1;
            return (block.Top + block.Bottom) / 2 >= imageMidY ? bestOverlapBlock : bestOverlapBlock - 1;
        }

        var preceding = -1;
        var following = blocks.Count;
        var aboveDistance = double.MaxValue;
        var belowDistance = double.MaxValue;
        foreach (var i in matching)
        {
            var block = blocks[i];
            var above = block.Bottom - image.Top;
            if (above >= -2 && above < aboveDistance)
            {
                aboveDistance = above;
                preceding = i;
            }
            var below = image.Bottom - block.Top;
            if (below >= -2 && below < belowDistance)
            {
                belowDistance = below;
                following = i;
            }
        }
        if (preceding >= 0 && (following == blocks.Count || preceding < following)) return preceding;
        if (following < blocks.Count) return following - 1;

        var closest = double.MaxValue;
        var selected = -1;
        foreach (var i in matching)
        {
            var block = blocks[i];
            var distance = Math.Abs((block.Top + block.Bottom) - (image.Top + image.Bottom));
            if (distance >= closest) continue;
            closest = distance;
            selected = (block.Top + block.Bottom) / 2 >= imageMidY ? i : i - 1;
        }
        return selected;
    }

    private static bool IsFullPageCoverWithSparseText(IReadOnlyList<PdfTextElement> blocks, PdfImageElement image) =>
        blocks.Count <= 8 && blocks.Sum(block => block.Text.Count(char.IsLetterOrDigit)) < 100 &&
        image.Left <= 1 && image.Bottom <= 1 &&
        image.Right > blocks.Max(block => block.Right) &&
        image.Top > blocks.Max(block => block.Top);

    private static ColumnLayout BuildColumns(IReadOnlyList<PdfTextElement> blocks)
    {
        if (blocks.Count == 0) return new ColumnLayout([], false);

        var breakIndices = new List<int>();
        for (var i = 1; i < blocks.Count; i++)
        {
            if (blocks[i].Bottom > blocks[i - 1].Top + 2 &&
                blocks[i].Left >= blocks[i - 1].Right - 4)
                breakIndices.Add(i);
        }

        if (breakIndices.Count == 0)
        {
            return new ColumnLayout([CreateBand(blocks, 0, blocks.Count - 1, isFullWidth: true)], false);
        }

        var bands = new List<ColumnBand>();
        var segmentStarts = new List<int> { 0 };
        segmentStarts.AddRange(breakIndices);
        segmentStarts.Add(blocks.Count);

        for (var s = 0; s < segmentStarts.Count - 1; s++)
        {
            var start = segmentStarts[s];
            var end = segmentStarts[s + 1] - 1;

            // Split off full-width headers sitting above the next column.
            if (s < segmentStarts.Count - 2)
            {
                var nextStart = segmentStarts[s + 1];
                var nextTop = blocks[nextStart].Top;
                var nextLeft = blocks[nextStart].Left;
                var headerEnd = start - 1;
                while (headerEnd + 1 < end &&
                    blocks[headerEnd + 1].Bottom >= nextTop - 2 &&
                    blocks[headerEnd + 1].Right > nextLeft)
                    headerEnd++;
                if (headerEnd >= start)
                {
                    bands.Add(CreateBand(blocks, start, headerEnd, isFullWidth: true));
                    start = headerEnd + 1;
                }
            }

            // Split off full-width footers sitting below the preceding column.
            var footerStart = end + 1;
            if (s > 0 && bands.Count > 0)
            {
                var prevBand = bands[^1];
                while (footerStart - 1 > start &&
                    blocks[footerStart - 1].Top <= prevBand.Bottom + 2 &&
                    blocks[footerStart - 1].Left < prevBand.Right - 4)
                    footerStart--;
            }

            var colEnd = footerStart - 1;
            if (colEnd >= start)
                bands.Add(CreateBand(blocks, start, colEnd, isFullWidth: false));
            if (footerStart <= end)
                bands.Add(CreateBand(blocks, footerStart, end, isFullWidth: true));
        }

        var narrowCount = bands.Count(band => !band.IsFullWidth);
        return new ColumnLayout(bands, narrowCount >= 2);
    }

    private static ColumnBand CreateBand(IReadOnlyList<PdfTextElement> blocks, int start, int end, bool isFullWidth)
    {
        var left = double.MaxValue;
        var bottom = double.MaxValue;
        var right = double.MinValue;
        var top = double.MinValue;
        for (var i = start; i <= end; i++)
        {
            var b = blocks[i];
            if (b.Left < left) left = b.Left;
            if (b.Bottom < bottom) bottom = b.Bottom;
            if (b.Right > right) right = b.Right;
            if (b.Top > top) top = b.Top;
        }
        return new ColumnBand(start, end, left, bottom, right, top, isFullWidth);
    }

    private static int[] SelectMatchingBlocks(IReadOnlyList<PdfTextElement> blocks, PdfImageElement image,
        ColumnLayout columns)
    {
        if (!columns.HasMultipleColumns)
            return Enumerable.Range(0, blocks.Count).ToArray();

        var overlappingNarrow = columns.Bands
            .Where(band => !band.IsFullWidth && HorizontalOverlap(band.Left, band.Right, image.Left, image.Right) > 0)
            .ToArray();

        if (overlappingNarrow.Length == 1)
        {
            var target = overlappingNarrow[0];
            // Include full-width headers/footers only if the image actually sits above all narrow
            // columns or below all narrow columns; otherwise keep it anchored to its narrow column.
            var narrowMaxTop = columns.Bands.Where(b => !b.IsFullWidth).Max(b => b.Top);
            var narrowMinBottom = columns.Bands.Where(b => !b.IsFullWidth).Min(b => b.Bottom);
            var result = new List<int>();
            foreach (var band in columns.Bands)
            {
                if (ReferenceEquals(band, target))
                {
                    for (var i = band.StartBlock; i <= band.EndBlock; i++) result.Add(i);
                }
                else if (band.IsFullWidth &&
                    ((band.Bottom >= narrowMaxTop - 2 && image.Bottom >= band.Bottom - 2) ||
                     (band.Top <= narrowMinBottom + 2 && image.Top <= band.Top + 2)))
                {
                    for (var i = band.StartBlock; i <= band.EndBlock; i++) result.Add(i);
                }
            }
            if (result.Count > 0) return result.ToArray();
        }

        if (overlappingNarrow.Length > 1)
            return Enumerable.Range(0, blocks.Count).ToArray();

        // Image overlaps no narrow column directly: pick the narrow column closest horizontally,
        // or all blocks if it lies strictly in a full-width header/footer zone.
        var matchingBlocks = Enumerable.Range(0, blocks.Count)
            .Where(i => HorizontalOverlap(blocks[i].Left, blocks[i].Right, image.Left, image.Right) > 0)
            .ToArray();
        if (matchingBlocks.Length > 0) return matchingBlocks;

        var closestBand = columns.Bands
            .OrderBy(band => HorizontalGap(band.Left, band.Right, image.Left, image.Right))
            .First();
        return Enumerable.Range(closestBand.StartBlock, closestBand.EndBlock - closestBand.StartBlock + 1).ToArray();
    }

    private static IReadOnlyList<PdfTextLineElement> GetLines(PdfTextElement block)
    {
        if (block.Lines is { Count: > 0 } lines) return lines;
        if (!block.Text.Contains('\n'))
        {
            return [new PdfTextLineElement(block.Text, 0, block.Text.Length,
                block.Left, block.Bottom, block.Right, block.Top)];
        }
        var parts = block.Text.Split('\n');
        var step = Math.Max((block.Top - block.Bottom) / parts.Length, 1.0);
        var synthetic = new PdfTextLineElement[parts.Length];
        var offset = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var top = block.Top - i * step;
            var bottom = i == parts.Length - 1 ? block.Bottom : Math.Max(block.Bottom, top - step);
            synthetic[i] = new PdfTextLineElement(parts[i], offset, parts[i].Length,
                block.Left, bottom, block.Right, top);
            offset += parts[i].Length + 1;
        }
        return synthetic;
    }

    private static InlinePlacement? TryFindInlinePlacement(
        PdfTextPage page,
        IReadOnlyList<IReadOnlyList<PdfTextLineElement>> blockLines,
        ColumnLayout columns,
        PdfImageElement image)
    {
        if (page.Text.Count == 0 || IsFullPageCoverWithSparseText(page.Text, image)) return null;

        var imgW = image.Right - image.Left;
        var imgH = image.Top - image.Bottom;
        if (imgW <= 0 || imgH <= 0) return null;
        if (page.Width > 0 && imgW > page.Width * 0.35) return null;
        if (page.Height > 0 && imgH > page.Height * 0.12) return null;

        var imgMidY = (image.Top + image.Bottom) / 2;
        var bestBlock = -1;
        var bestLine = -1;
        var bestHorizontalGap = double.MaxValue;
        var bestVerticalScore = double.MaxValue;

        for (var bi = 0; bi < blockLines.Count; bi++)
        {
            var lines = blockLines[bi];
            if (lines.Count == 0) continue;

            // Reject images that span multiple distinct vertical lines in this block (side floats).
            var overlappedLineCount = 0;
            for (var li = 0; li < lines.Count; li++)
            {
                var l = lines[li];
                var lh = Math.Max(l.Top - l.Bottom, 6.0);
                var vo = Math.Min(image.Top, l.Top) - Math.Max(image.Bottom, l.Bottom);
                if (vo > lh * 0.35) overlappedLineCount++;
            }
            if (overlappedLineCount >= 2) continue;

            var lineBand = columns.HasMultipleColumns ? columns.BandForBlock(bi) : null;

            for (var li = 0; li < lines.Count; li++)
            {
                var line = lines[li];
                if (string.IsNullOrWhiteSpace(line.Text)) continue;
                var lineH = Math.Max(line.Top - line.Bottom, 6.0);
                if (imgH > Math.Max(lineH * 2.4, 26.0) || imgW > Math.Max(lineH * 8.0, 120.0)) continue;

                var vOverlap = Math.Min(image.Top, line.Top) - Math.Max(image.Bottom, line.Bottom);
                var minH = Math.Min(imgH, lineH);
                var verticallyAligned = vOverlap >= minH * 0.45 ||
                    (vOverlap > 0 && Math.Abs(image.Bottom - line.Bottom) <= Math.Max(3.5, lineH * 0.35));
                if (!verticallyAligned) continue;

                var hGap = HorizontalGap(line.Left, line.Right, image.Left, image.Right);
                if (hGap > Math.Max(lineH * 4.0, 44.0)) continue;

                // Do not attach a small image sitting in another column to this column's line.
                if (columns.HasMultipleColumns && lineBand is { IsFullWidth: false } &&
                    hGap > Math.Max(lineH * 1.5, 18.0) &&
                    HorizontalOverlap(lineBand.Left, lineBand.Right, image.Left, image.Right) <= 0 &&
                    columns.Bands.Any(other => !other.IsFullWidth && !ReferenceEquals(other, lineBand) &&
                        HorizontalOverlap(other.Left, other.Right, image.Left, image.Right) > 0))
                    continue;

                var lineMidY = (line.Top + line.Bottom) / 2;
                var verticalScore = Math.Abs(imgMidY - lineMidY) + Math.Abs(image.Bottom - line.Bottom);
                if (hGap < bestHorizontalGap - 0.5 ||
                    (Math.Abs(hGap - bestHorizontalGap) <= 0.5 && verticalScore < bestVerticalScore))
                {
                    bestHorizontalGap = hGap;
                    bestVerticalScore = verticalScore;
                    bestBlock = bi;
                    bestLine = li;
                }
            }
        }

        if (bestBlock < 0) return null;

        var matchedLine = blockLines[bestBlock][bestLine];
        var matchedLineHeight = Math.Max(matchedLine.Top - matchedLine.Bottom, 6.0);
        var charOffset = FindInlineCharOffset(matchedLine, image);
        var emHeight = Math.Clamp(imgH / matchedLineHeight, 0.75, 2.2);
        var baselineShift = Math.Clamp((image.Bottom - matchedLine.Bottom) / matchedLineHeight - 0.08, -0.35, 0.35);
        return new InlinePlacement(image, bestBlock, charOffset, emHeight, baselineShift);
    }

    private static int FindInlineCharOffset(PdfTextLineElement line, PdfImageElement image)
    {
        var imgCenterX = (image.Left + image.Right) / 2;
        if (line.Words is { Count: > 0 } words)
        {
            var lastBefore = -1;
            for (var i = 0; i < words.Count; i++)
            {
                var word = words[i];
                var wordCenterX = (word.Left + word.Right) / 2;
                if (wordCenterX <= imgCenterX)
                    lastBefore = i;
                else
                    break;
            }
            if (lastBefore < 0)
                return words[0].StartIndex;
            if (lastBefore == words.Count - 1)
                return words[lastBefore].StartIndex + words[lastBefore].Length;

            var nextWord = words[lastBefore + 1];
            if (StartsWithClosingPunctuation(nextWord.Text))
                return nextWord.StartIndex;
            return words[lastBefore].StartIndex + words[lastBefore].Length;
        }

        var lineWidth = Math.Max(line.Right - line.Left, 1.0);
        if (imgCenterX <= line.Left + lineWidth * 0.15)
            return line.StartIndex;
        if (imgCenterX >= line.Right - lineWidth * 0.15)
            return line.StartIndex + line.Length;

        var approx = (int)Math.Round(Math.Clamp((imgCenterX - line.Left) / lineWidth, 0, 1) * line.Text.Length);
        var bestBoundary = approx;
        var bestDist = int.MaxValue;
        for (var i = 0; i <= line.Text.Length; i++)
        {
            var isBoundary = i == 0 || i == line.Text.Length ||
                (i < line.Text.Length && char.IsWhiteSpace(line.Text[i])) ||
                (i > 0 && char.IsWhiteSpace(line.Text[i - 1]));
            if (!isBoundary) continue;
            var dist = Math.Abs(i - approx);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestBoundary = i;
            }
        }
        return line.StartIndex + bestBoundary;
    }

    private static bool StartsWithClosingPunctuation(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return text[0] is '.' or ',' or ';' or ':' or '!' or '?' or ')' or ']' or '}' or '»' or '”' or '’';
    }

    private static IReadOnlyList<BlockLinkSpan> BuildBlockLinkSpans(
        PdfTextElement block,
        IReadOnlyList<PdfTextLineElement> lines,
        IReadOnlyList<PdfDocumentLink>? pageLinks)
    {
        var text = block.Text;
        if (string.IsNullOrEmpty(text)) return [];
        var spans = new List<BlockLinkSpan>();

        if (pageLinks is { Count: > 0 })
        {
            foreach (var link in pageLinks)
            {
                var href = link.Kind == PdfLinkKind.InternalPage && link.TargetPageNumber is { } targetPage
                    ? DocumentLinkHelper.BuildPdfPageHref(targetPage)
                    : link.Url;
                if (string.IsNullOrWhiteSpace(href)) continue;
                if (!DocumentLinkHelper.Overlaps(link, block.Left - 2, block.Bottom - 2, block.Right + 2, block.Top + 2))
                    continue;

                var start = int.MaxValue;
                var end = -1;
                foreach (var line in lines)
                {
                    if (!DocumentLinkHelper.Overlaps(link, line.Left - 2, line.Bottom - 2, line.Right + 2, line.Top + 2))
                        continue;

                    if (line.Words is { Count: > 0 })
                    {
                        foreach (var word in line.Words)
                        {
                            var midX = (word.Left + word.Right) * 0.5;
                            var midY = (word.Bottom + word.Top) * 0.5;
                            var centerInside = midX >= link.Left - 2 && midX <= link.Right + 2 &&
                                               midY >= link.Bottom - 2 && midY <= link.Top + 2;
                            if (!centerInside) continue;
                            var ws = Math.Clamp(word.StartIndex, 0, text.Length);
                            var we = Math.Clamp(word.StartIndex + word.Length, ws, text.Length);
                            if (we > ws)
                            {
                                start = Math.Min(start, ws);
                                end = Math.Max(end, we);
                            }
                        }
                    }
                    else
                    {
                        var ls = Math.Clamp(line.StartIndex, 0, text.Length);
                        var le = Math.Clamp(line.StartIndex + line.Length, ls, text.Length);
                        if (le > ls)
                        {
                            start = Math.Min(start, ls);
                            end = Math.Max(end, le);
                        }
                    }
                }

                if (end > start && start < text.Length)
                    spans.Add(new BlockLinkSpan(start, end, href));
            }
        }

        // Respaldo para URLs en texto plano dentro del bloque.
        foreach (var match in DocumentLinkHelper.FindPlainTextUrls(text))
        {
            var ms = Math.Clamp(match.Start, 0, text.Length);
            var me = Math.Clamp(match.Start + match.Length, ms, text.Length);
            if (me > ms)
                spans.Add(new BlockLinkSpan(ms, me, match.NormalizedUrl));
        }

        if (spans.Count <= 1) return spans;

        // Ordena y elimina solapamientos conservando la primera coincidencia (anotaciones explícitas primero).
        spans.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
        var merged = new List<BlockLinkSpan>(spans.Count);
        foreach (var span in spans)
        {
            if (merged.Count > 0 && span.Start < merged[^1].End) continue;
            merged.Add(span);
        }
        return merged;
    }

    private static void AppendBlockWithInlineImages(StringBuilder output, string text,
        IReadOnlyList<InlinePlacement> placements, IReadOnlyList<BlockLinkSpan> links)
    {
        var ordered = placements
            .OrderBy(p => Math.Clamp(p.CharOffset, 0, text.Length))
            .ThenBy(p => p.Image.Left)
            .ToArray();
        var cursor = 0;
        foreach (var item in ordered)
        {
            var pos = Math.Clamp(item.CharOffset, 0, text.Length);
            if (pos > cursor)
            {
                AppendTextSegmentWithLinks(output, text, cursor, pos, links);
                cursor = pos;
            }
            AppendInlineImageTag(output, item);
        }
        if (cursor < text.Length)
            AppendTextSegmentWithLinks(output, text, cursor, text.Length, links);
    }

    private static void AppendTextSegmentWithLinks(StringBuilder output, string text, int segStart, int segEnd,
        IReadOnlyList<BlockLinkSpan> links)
    {
        if (segEnd <= segStart) return;
        if (links.Count == 0)
        {
            output.Append(WebUtility.HtmlEncode(text[segStart..segEnd]));
            return;
        }

        var cursor = segStart;
        foreach (var link in links)
        {
            if (link.End <= cursor) continue;
            if (link.Start >= segEnd) break;

            var s = Math.Max(cursor, link.Start);
            var e = Math.Min(segEnd, link.End);
            if (s > cursor)
                output.Append(WebUtility.HtmlEncode(text[cursor..s]));
            if (e > s)
            {
                output.Append("<a class='pdf-link' href='")
                    .Append(WebUtility.HtmlEncode(link.Href))
                    .Append("'>")
                    .Append(WebUtility.HtmlEncode(text[s..e]))
                    .Append("</a>");
                cursor = e;
            }
        }
        if (cursor < segEnd)
            output.Append(WebUtility.HtmlEncode(text[cursor..segEnd]));
    }

    private static void AppendInlineImageTag(StringBuilder output, InlinePlacement placement)
    {
        var height = placement.EmHeight.ToString("0.##", CultureInfo.InvariantCulture);
        var shift = placement.BaselineShiftEm.ToString("0.##", CultureInfo.InvariantCulture);
        output.Append("<img class='pdf-inline-img' style='height:")
            .Append(height).Append("em;vertical-align:").Append(shift)
            .Append("em' alt='Símbolo de la página' src='data:")
            .Append(placement.Image.MimeType).Append(";base64,")
            .Append(Convert.ToBase64String(placement.Image.Data)).Append("'>");
    }

    private static void AppendBlockImages(StringBuilder output, IReadOnlyList<PdfImageElement> images, PdfTextPage page)
    {
        var rows = GroupVisualRows(images);
        foreach (var row in rows)
        {
            var ordered = row.Images.OrderBy(img => img.Left).ToArray();
            var renderAsRow = page.HasText && ordered.Length > 1 && ordered.All(img =>
            {
                var w = img.Right - img.Left;
                var h = img.Top - img.Bottom;
                return h <= 80 && (page.Width <= 0 || w <= page.Width * 0.45);
            });
            if (renderAsRow) output.Append("<div class='pdf-image-row'>");
            foreach (var image in ordered)
            {
                output.Append("<img alt='Ilustración de la página' src='data:")
                    .Append(image.MimeType).Append(";base64,")
                    .Append(Convert.ToBase64String(image.Data)).Append("'>");
            }
            if (renderAsRow) output.Append("</div>");
        }
    }

    private static List<ImageRow> GroupVisualRows(IReadOnlyList<PdfImageElement> images)
    {
        var rows = new List<ImageRow>();
        foreach (var image in images.OrderByDescending(img => img.Top).ThenBy(img => img.Left))
        {
            var row = rows.FirstOrDefault(existing => existing.CanContain(image));
            if (row == null)
            {
                row = new ImageRow();
                rows.Add(row);
            }
            row.Add(image);
        }
        return rows.OrderByDescending(row => row.Top).ThenBy(row => row.Images.Min(img => img.Left)).ToList();
    }

    private static double HorizontalOverlap(double leftA, double rightA, double leftB, double rightB) =>
        Math.Min(rightA, rightB) - Math.Max(leftA, leftB);

    private static double HorizontalGap(double leftA, double rightA, double leftB, double rightB) =>
        leftB > rightA ? leftB - rightA : (rightB < leftA ? leftA - rightB : 0);
}
