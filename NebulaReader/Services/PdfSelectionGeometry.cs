using NebulaReader.Models;

namespace NebulaReader.Services;

public enum PdfSelectionHandle
{
    None = 0,
    Start = 1,
    End = 2
}

public sealed record PdfRectBox(double Left, double Bottom, double Right, double Top);

public sealed record PdfSessionHighlight(
    int PageNumber,
    int Start,
    int Length,
    string Quote,
    IReadOnlyList<PdfRectBox> Boxes);

/// <summary>Pure coordinate mapping, hit-testing, keyboard extension, and floating menu placement for PDF selection.</summary>
public static class PdfSelectionGeometry
{
    public static (double PdfX, double PdfY) ScreenToPdf(
        float pixelX,
        float pixelY,
        float canvasWidth,
        float canvasHeight,
        float zoom,
        float panX,
        float panY,
        float destLeft,
        float destTop,
        float destWidth,
        float destHeight,
        double pageWidth,
        double pageHeight)
    {
        var safeZoom = Math.Max(0.01f, zoom);
        var worldX = (pixelX - canvasWidth / 2f - panX) / safeZoom + canvasWidth / 2f;
        var worldY = (pixelY - canvasHeight / 2f - panY) / safeZoom + canvasHeight / 2f;
        var pdfX = (worldX - destLeft) / Math.Max(1f, destWidth) * pageWidth;
        var pdfY = pageHeight - (worldY - destTop) / Math.Max(1f, destHeight) * pageHeight;
        return (pdfX, pdfY);
    }

    public static (float ScreenX, float ScreenY) PdfToScreen(
        double pdfX,
        double pdfY,
        float canvasWidth,
        float canvasHeight,
        float zoom,
        float panX,
        float panY,
        float destLeft,
        float destTop,
        float destWidth,
        float destHeight,
        double pageWidth,
        double pageHeight)
    {
        var worldX = destLeft + (float)(pdfX / Math.Max(1.0, pageWidth) * destWidth);
        var worldY = destTop + (float)((pageHeight - pdfY) / Math.Max(1.0, pageHeight) * destHeight);
        return ((worldX - canvasWidth / 2f) * zoom + canvasWidth / 2f + panX,
            (worldY - canvasHeight / 2f) * zoom + canvasHeight / 2f + panY);
    }

    /// <summary>Returns a word index only when the point actually falls on or very close to text glyphs.</summary>
    public static int TryHitWord(
        PdfPageTextMap map,
        double pdfX,
        double pdfY,
        double pixelsPerPdfX,
        double pixelsPerPdfY,
        double maxPixelDistance)
    {
        if (map.Words.Count == 0 || map.Width <= 0 || map.Height <= 0) return -1;
        if (pdfX < -24 || pdfX > map.Width + 24 || pdfY < -24 || pdfY > map.Height + 24) return -1;

        var bestIndex = -1;
        var bestDistSq = maxPixelDistance * maxPixelDistance;
        var bestCenterDistSq = double.MaxValue;
        for (var i = 0; i < map.Words.Count; i++)
        {
            var word = map.Words[i];
            var dx = Math.Max(Math.Max(word.Left - pdfX, 0), pdfX - word.Right) * pixelsPerPdfX;
            var dy = Math.Max(Math.Max(word.Bottom - pdfY, 0), pdfY - word.Top) * pixelsPerPdfY;
            var distSq = dx * dx + dy * dy;
            if (distSq > bestDistSq + 1e-6) continue;

            var cdx = ((word.Left + word.Right) * 0.5 - pdfX) * pixelsPerPdfX;
            var cdy = ((word.Bottom + word.Top) * 0.5 - pdfY) * pixelsPerPdfY;
            var centerDistSq = cdx * cdx + cdy * cdy;

            if (bestIndex < 0 || distSq + 1e-6 < bestDistSq ||
                (Math.Abs(distSq - bestDistSq) <= 1e-6 && centerDistSq < bestCenterDistSq))
            {
                bestDistSq = distSq;
                bestCenterDistSq = centerDistSq;
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    public static PdfSelectionHandle HitTestHandle(
        PdfPageTextMap map,
        int selectionStart,
        int selectionEnd,
        float screenX,
        float screenY,
        float canvasWidth,
        float canvasHeight,
        float zoom,
        float panX,
        float panY,
        float destLeft,
        float destTop,
        float destWidth,
        float destHeight,
        float hitRadiusPx)
    {
        if (selectionStart < 0 || selectionEnd < 0 ||
            selectionStart >= map.Words.Count || selectionEnd >= map.Words.Count)
            return PdfSelectionHandle.None;

        var first = map.Words[Math.Min(selectionStart, selectionEnd)];
        var last = map.Words[Math.Max(selectionStart, selectionEnd)];
        var startPt = PdfToScreen(first.Left, first.Bottom, canvasWidth, canvasHeight, zoom, panX, panY,
            destLeft, destTop, destWidth, destHeight, map.Width, map.Height);
        var endPt = PdfToScreen(last.Right, last.Bottom, canvasWidth, canvasHeight, zoom, panX, panY,
            destLeft, destTop, destWidth, destHeight, map.Width, map.Height);

        // Handles sit slightly below the word baseline for thumb clearance.
        var handleOffsetY = hitRadiusPx * 0.35f;
        var startDistSq = DistSq(screenX, screenY, startPt.ScreenX, startPt.ScreenY + handleOffsetY);
        var endDistSq = DistSq(screenX, screenY, endPt.ScreenX, endPt.ScreenY + handleOffsetY);
        var radiusSq = hitRadiusPx * hitRadiusPx;

        if (startDistSq > radiusSq && endDistSq > radiusSq) return PdfSelectionHandle.None;
        return startDistSq <= endDistSq ? PdfSelectionHandle.Start : PdfSelectionHandle.End;
    }

    public static (float Left, float Top, float Right, float Bottom)? GetSelectionScreenBounds(
        PdfPageTextMap map,
        int selectionStart,
        int selectionEnd,
        float canvasWidth,
        float canvasHeight,
        float zoom,
        float panX,
        float panY,
        float destLeft,
        float destTop,
        float destWidth,
        float destHeight)
    {
        if (selectionStart < 0 || selectionEnd < 0 ||
            selectionStart >= map.Words.Count || selectionEnd >= map.Words.Count)
            return null;

        var minIdx = Math.Min(selectionStart, selectionEnd);
        var maxIdx = Math.Max(selectionStart, selectionEnd);
        var minPdfLeft = double.MaxValue;
        var minPdfBottom = double.MaxValue;
        var maxPdfRight = double.MinValue;
        var maxPdfTop = double.MinValue;
        for (var i = minIdx; i <= maxIdx; i++)
        {
            var w = map.Words[i];
            if (w.Left < minPdfLeft) minPdfLeft = w.Left;
            if (w.Bottom < minPdfBottom) minPdfBottom = w.Bottom;
            if (w.Right > maxPdfRight) maxPdfRight = w.Right;
            if (w.Top > maxPdfTop) maxPdfTop = w.Top;
        }
        var topLeft = PdfToScreen(minPdfLeft, maxPdfTop, canvasWidth, canvasHeight, zoom, panX, panY,
            destLeft, destTop, destWidth, destHeight, map.Width, map.Height);
        var bottomRight = PdfToScreen(maxPdfRight, minPdfBottom, canvasWidth, canvasHeight, zoom, panX, panY,
            destLeft, destTop, destWidth, destHeight, map.Width, map.Height);
        return (Math.Min(topLeft.ScreenX, bottomRight.ScreenX),
            Math.Min(topLeft.ScreenY, bottomRight.ScreenY),
            Math.Max(topLeft.ScreenX, bottomRight.ScreenX),
            Math.Max(topLeft.ScreenY, bottomRight.ScreenY));
    }

    public static (double X, double Y) ComputeMenuPosition(
        double selLeft,
        double selTop,
        double selRight,
        double selBottom,
        double viewWidth,
        double viewHeight,
        double menuWidth,
        double menuHeight,
        double safeLeft = 0,
        double safeTop = 0,
        double safeRight = 0,
        double safeBottom = 0)
    {
        const double margin = 10;
        const double aboveGap = 12;
        const double belowGap = 28;

        var minX = safeLeft + margin;
        var maxX = Math.Max(minX, viewWidth - safeRight - menuWidth - margin);
        var x = Math.Clamp((selLeft + selRight) / 2.0 - menuWidth / 2.0, minX, maxX);

        var minY = safeTop + margin;
        var maxY = Math.Max(minY, viewHeight - safeBottom - menuHeight - margin);
        var aboveY = selTop - menuHeight - aboveGap;
        var belowY = selBottom + belowGap;

        double y;
        if (aboveY >= minY)
            y = Math.Min(aboveY, maxY);
        else if (belowY <= maxY)
            y = Math.Max(belowY, minY);
        else
            y = Math.Clamp(aboveY, minY, maxY);

        return (x, y);
    }

    /// <summary>Moves selection vertically to the closest word on an adjacent line (direction: -1 up, +1 down).</summary>
    public static int MoveWordVertical(PdfPageTextMap map, int currentIndex, int direction)
    {
        if (map.Words.Count == 0 || currentIndex < 0 || currentIndex >= map.Words.Count)
            return currentIndex;

        var current = map.Words[currentIndex];
        var currentCenterX = (current.Left + current.Right) / 2.0;
        var currentCenterY = (current.Bottom + current.Top) / 2.0;
        var lineTolerance = Math.Max(4.0, (current.Top - current.Bottom) * 0.55);

        var bestIndex = currentIndex;
        var bestScore = double.MaxValue;
        for (var i = 0; i < map.Words.Count; i++)
        {
            if (i == currentIndex) continue;
            var candidate = map.Words[i];
            var candCenterY = (candidate.Bottom + candidate.Top) / 2.0;
            // PDF Y grows upward: moving "up" (-1) means higher pdfY; moving "down" (+1) means lower pdfY.
            var dy = direction < 0 ? candCenterY - currentCenterY : currentCenterY - candCenterY;
            if (dy <= lineTolerance) continue;
            var candCenterX = (candidate.Left + candidate.Right) / 2.0;
            var score = dy * 2.5 + Math.Abs(candCenterX - currentCenterX);
            if (score < bestScore)
            {
                bestScore = score;
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    /// <summary>Merges consecutive words on the same visual line into continuous bands without inter-word gaps.</summary>
    public static IReadOnlyList<PdfRectBox> MergeLineBoxes(IEnumerable<PdfMappedWord> words)
    {
        var result = new List<PdfRectBox>();
        PdfRectBox? current = null;
        double currentRight = 0;

        foreach (var word in words)
        {
            if (current == null)
            {
                current = new PdfRectBox(word.Left, word.Bottom, word.Right, word.Top);
                currentRight = word.Right;
                continue;
            }

            var curH = Math.Max(current.Top - current.Bottom, 4.0);
            var wordH = Math.Max(word.Top - word.Bottom, 4.0);
            var curW = Math.Max(current.Right - current.Left, 1.0);
            var wordW = Math.Max(word.Right - word.Left, 1.0);
            var minH = Math.Min(curH, wordH);
            var maxH = Math.Max(curH, wordH);
            var vOverlap = Math.Min(current.Top, word.Top) - Math.Max(current.Bottom, word.Bottom);
            var sameLine = vOverlap >= minH * 0.4 ||
                (vOverlap > -2.0 && Math.Abs(current.Bottom - word.Bottom) <= Math.Max(3.5, minH * 0.45));
            var hGap = word.Left - currentRight;
            var contiguousHorizontal = hGap >= -Math.Min(curW, wordW) * 0.25 &&
                hGap <= Math.Max(maxH * 3.5, 42.0);

            if (sameLine && contiguousHorizontal)
            {
                current = new PdfRectBox(
                    Math.Min(current.Left, word.Left),
                    Math.Min(current.Bottom, word.Bottom),
                    Math.Max(current.Right, word.Right),
                    Math.Max(current.Top, word.Top));
                currentRight = Math.Max(currentRight, word.Right);
            }
            else
            {
                result.Add(current);
                current = new PdfRectBox(word.Left, word.Bottom, word.Right, word.Top);
                currentRight = word.Right;
            }
        }

        if (current != null) result.Add(current);
        return result;
    }

    public static bool ToggleHighlight(
        List<PdfSessionHighlight> highlights,
        int pageNumber,
        PdfPageTextMap map,
        int start,
        int length,
        string quote)
    {
        var existingIndex = highlights.FindIndex(h =>
            h.PageNumber == pageNumber &&
            h.Start < start + length &&
            h.Start + h.Length > start);
        if (existingIndex >= 0)
        {
            highlights.RemoveAt(existingIndex);
            return false;
        }
        var boxes = MergeLineBoxes(map.InRange(start, length));
        if (boxes.Count == 0) return false;
        highlights.Add(new PdfSessionHighlight(pageNumber, start, length, quote, boxes));
        return true;
    }

    public static IReadOnlyList<PdfRectBox> ResolveHighlightBoxes(TextHighlight highlight, PdfPageTextMap? map)
    {
        var saved = HighlightColors.DeserializePdfRects(highlight.PdfRectsJson);
        if (saved.Count > 0) return saved;
        if (map != null)
        {
            var located = FragmentCommentAnchor.LocateRange(map.Text, highlight);
            if (located is { Length: > 0 })
            {
                var merged = MergeLineBoxes(map.InRange(located.Value.Offset, located.Value.Length));
                if (merged.Count > 0) return merged;
            }
        }
        if (highlight.PdfRight > highlight.PdfLeft && highlight.PdfTop > highlight.PdfBottom)
            return [new PdfRectBox(highlight.PdfLeft, highlight.PdfBottom, highlight.PdfRight, highlight.PdfTop)];
        return [];
    }

    public static TextHighlight? HitTestHighlight(
        IReadOnlyList<TextHighlight> highlights,
        PdfPageTextMap? map,
        double pdfX,
        double pdfY,
        double pixelsPerPdfX,
        double pixelsPerPdfY,
        double maxPixelDistance)
    {
        if (highlights.Count == 0) return null;
        TextHighlight? best = null;
        var bestDistSq = maxPixelDistance * maxPixelDistance;
        foreach (var highlight in highlights)
        {
            var boxes = ResolveHighlightBoxes(highlight, map);
            foreach (var box in boxes)
            {
                var dx = Math.Max(Math.Max(box.Left - pdfX, 0), pdfX - box.Right) * pixelsPerPdfX;
                var dy = Math.Max(Math.Max(box.Bottom - pdfY, 0), pdfY - box.Top) * pixelsPerPdfY;
                var distSq = dx * dx + dy * dy;
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    best = highlight;
                }
            }
        }
        return best;
    }

    public static (float Left, float Top, float Right, float Bottom)? GetBoxesScreenBounds(
        IReadOnlyList<PdfRectBox> boxes,
        double pageWidth,
        double pageHeight,
        float canvasWidth,
        float canvasHeight,
        float zoom,
        float panX,
        float panY,
        float destLeft,
        float destTop,
        float destWidth,
        float destHeight)
    {
        if (boxes.Count == 0 || pageWidth <= 0 || pageHeight <= 0) return null;
        var minLeft = double.MaxValue;
        var minBottom = double.MaxValue;
        var maxRight = double.MinValue;
        var maxTop = double.MinValue;
        foreach (var box in boxes)
        {
            if (box.Left < minLeft) minLeft = box.Left;
            if (box.Bottom < minBottom) minBottom = box.Bottom;
            if (box.Right > maxRight) maxRight = box.Right;
            if (box.Top > maxTop) maxTop = box.Top;
        }
        var topLeft = PdfToScreen(minLeft, maxTop, canvasWidth, canvasHeight, zoom, panX, panY,
            destLeft, destTop, destWidth, destHeight, pageWidth, pageHeight);
        var bottomRight = PdfToScreen(maxRight, minBottom, canvasWidth, canvasHeight, zoom, panX, panY,
            destLeft, destTop, destWidth, destHeight, pageWidth, pageHeight);
        return (Math.Min(topLeft.ScreenX, bottomRight.ScreenX),
            Math.Min(topLeft.ScreenY, bottomRight.ScreenY),
            Math.Max(topLeft.ScreenX, bottomRight.ScreenX),
            Math.Max(topLeft.ScreenY, bottomRight.ScreenY));
    }

    public static TextHighlight? FindOverlappingHighlight(
        IReadOnlyList<TextHighlight> highlights,
        int pageNumber,
        int start,
        int length,
        string? spinePath = null)
    {
        var end = start + length;
        foreach (var hl in highlights)
        {
            if (spinePath != null)
            {
                if (!string.Equals(hl.SpinePath, spinePath, StringComparison.Ordinal)) continue;
            }
            else if (hl.PageNumber != pageNumber)
            {
                continue;
            }
            var hlEnd = hl.TextOffset + Math.Max(1, hl.AnchorText.Length);
            if (hl.TextOffset < end && hlEnd > start) return hl;
        }
        return null;
    }

    private static float DistSq(float ax, float ay, float bx, float by)
    {
        var dx = ax - bx;
        var dy = ay - by;
        return dx * dx + dy * dy;
    }
}
