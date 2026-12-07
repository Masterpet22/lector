using NebulaReader.Services;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace NebulaReader.Tests;

public sealed class PdfPageTextMapTests
{
    [Fact]
    public void NativePdfKeepsSearchOffsetsAndBoxesInReadingOrder()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(600, 800);
        page.AddText("RIGHT END", 12, new PdfPoint(330, 690), font);
        page.AddText("LEFT FIRST", 12, new PdfPoint(35, 690), font);
        page.AddText("LEFT SECOND", 12, new PdfPoint(35, 660), font);
        using var extractor = PdfTextExtractor.Open(new MemoryStream(builder.Build()));

        var map = extractor.ExtractTextMap(1);
        Assert.True(map.Text.IndexOf("LEFT FIRST", StringComparison.Ordinal) <
            map.Text.IndexOf("RIGHT END", StringComparison.Ordinal));
        var hits = DocumentTextSearch.FindMatches(map.Text, "LEFT SECOND", 0);
        var hit = Assert.Single(hits);
        Assert.Equal("LEFT SECOND", map.Text.Substring(hit.TextOffset, hit.Length));
        var words = map.InRange(hit.TextOffset, hit.Length).ToArray();
        Assert.Equal(2, words.Length);
        Assert.All(words, word => Assert.True(word.Right > word.Left && word.Top > word.Bottom));
    }

    [Fact]
    public void OcrSelectionAcrossLinesPreservesExactTextAndIndividualBoxes()
    {
        var ocr = new PdfOcrResult(2, "es", PdfOcrCache.CacheVersion,
        [
            new PdfOcrLine("primera línea", 20, 700, 150, 720,
            [new PdfOcrWord("primera", 20, 700, 85, 720),
                new PdfOcrWord("línea", 95, 700, 150, 720)]),
            new PdfOcrLine("segunda línea", 20, 670, 165, 690,
            [new PdfOcrWord("segunda", 20, 670, 90, 690),
                new PdfOcrWord("línea", 100, 670, 165, 690)])
        ]);
        var map = PdfPageTextMap.FromOcr(600, 800, ocr);

        var selection = map.Selection(1, 2);
        Assert.NotNull(selection);
        Assert.Equal("línea segunda", selection.Value.Text);
        Assert.Equal(["línea", "segunda"],
            map.InRange(selection.Value.Start, selection.Value.Length).Select(word => word.Text));
        Assert.Equal(2, map.ClosestWord(45, 680));
        Assert.Single(DocumentTextSearch.FindMatches(map.Text, "linea segunda", 1));
    }

    [Fact]
    public void ScreenAndPdfMappingStaysAlignedAcrossZoomPanAndViewportRotation()
    {
        var map = new PdfPageTextMap(600, 800,
        [
            ("Hola", 60, 700, 120, 718),
            ("mundo", 130, 700, 210, 718),
            ("segunda", 60, 670, 150, 688),
            ("línea", 160, 670, 220, 688)
        ]);

        // Test both portrait and landscape (rotated) canvases with zoom and pan.
        (float W, float H, float Zoom, float PanX, float PanY, float DestL, float DestT, float DestW, float DestH)[] viewports =
        [
            (1080, 2400, 1.0f, 0f, 0f, 90, 560, 900, 1200),
            (1080, 2400, 2.5f, -140f, 220f, 90, 560, 900, 1200),
            (2400, 1080, 1.8f, 180f, -95f, 840, 60, 720, 960)
        ];

        foreach (var vp in viewports)
        {
            var (sx, sy) = PdfSelectionGeometry.PdfToScreen(170, 709, vp.W, vp.H, vp.Zoom, vp.PanX, vp.PanY,
                vp.DestL, vp.DestT, vp.DestW, vp.DestH, map.Width, map.Height);
            var (rx, ry) = PdfSelectionGeometry.ScreenToPdf(sx, sy, vp.W, vp.H, vp.Zoom, vp.PanX, vp.PanY,
                vp.DestL, vp.DestT, vp.DestW, vp.DestH, map.Width, map.Height);
            Assert.InRange(Math.Abs(rx - 170), 0, 0.2);
            Assert.InRange(Math.Abs(ry - 709), 0, 0.2);

            var scaleX = vp.DestW / map.Width * vp.Zoom;
            var scaleY = vp.DestH / map.Height * vp.Zoom;
            Assert.Equal(1, PdfSelectionGeometry.TryHitWord(map, rx, ry, scaleX, scaleY, 16));

            // Empty margin far from text should not start direct selection.
            var (emptyX, emptyY) = PdfSelectionGeometry.ScreenToPdf(vp.DestL + 5, vp.DestT + vp.DestH - 5,
                vp.W, vp.H, vp.Zoom, vp.PanX, vp.PanY,
                vp.DestL, vp.DestT, vp.DestW, vp.DestH, map.Width, map.Height);
            Assert.Equal(-1, PdfSelectionGeometry.TryHitWord(map, emptyX, emptyY, scaleX, scaleY, 12));

            // Start and end touch handles hit accurately after zoom/pan/rotation.
            var startPt = PdfSelectionGeometry.PdfToScreen(60, 700, vp.W, vp.H, vp.Zoom, vp.PanX, vp.PanY,
                vp.DestL, vp.DestT, vp.DestW, vp.DestH, map.Width, map.Height);
            var endPt = PdfSelectionGeometry.PdfToScreen(220, 670, vp.W, vp.H, vp.Zoom, vp.PanX, vp.PanY,
                vp.DestL, vp.DestT, vp.DestW, vp.DestH, map.Width, map.Height);
            Assert.Equal(PdfSelectionHandle.Start, PdfSelectionGeometry.HitTestHandle(
                map, 0, 3, startPt.ScreenX, startPt.ScreenY + 8, vp.W, vp.H, vp.Zoom, vp.PanX, vp.PanY,
                vp.DestL, vp.DestT, vp.DestW, vp.DestH, 36));
            Assert.Equal(PdfSelectionHandle.End, PdfSelectionGeometry.HitTestHandle(
                map, 0, 3, endPt.ScreenX, endPt.ScreenY + 8, vp.W, vp.H, vp.Zoom, vp.PanX, vp.PanY,
                vp.DestL, vp.DestT, vp.DestW, vp.DestH, 36));
        }
    }

    [Fact]
    public void ComputesCompactMenuPositionAboveOrBelowWithinSafeBounds()
    {
        // Standard mid-page selection: menu appears centered above the selection.
        var (x1, y1) = PdfSelectionGeometry.ComputeMenuPosition(
            selLeft: 120, selTop: 300, selRight: 280, selBottom: 340,
            viewWidth: 420, viewHeight: 800, menuWidth: 300, menuHeight: 48,
            safeLeft: 0, safeTop: 32, safeRight: 0, safeBottom: 24);
        Assert.Equal(50, x1);
        Assert.Equal(240, y1);

        // Selection near the top safe area: flips cleanly below the selection.
        var (x2, y2) = PdfSelectionGeometry.ComputeMenuPosition(
            selLeft: 10, selTop: 48, selRight: 90, selBottom: 72,
            viewWidth: 420, viewHeight: 800, menuWidth: 300, menuHeight: 48,
            safeLeft: 8, safeTop: 36, safeRight: 8, safeBottom: 24);
        Assert.Equal(18, x2); // clamped to safeLeft + margin (8 + 10)
        Assert.Equal(100, y2); // selBottom + belowGap (72 + 28)

        // Selection near the right edge: clamped within viewWidth - safeRight - menuWidth - margin.
        var (x3, _) = PdfSelectionGeometry.ComputeMenuPosition(
            selLeft: 350, selTop: 400, selRight: 410, selBottom: 424,
            viewWidth: 420, viewHeight: 800, menuWidth: 300, menuHeight: 48,
            safeLeft: 0, safeTop: 24, safeRight: 10, safeBottom: 24);
        Assert.Equal(100, x3);
    }

    [Fact]
    public void MovesKeyboardSelectionAcrossLinesAndTogglesSessionHighlights()
    {
        var ocr = new PdfOcrResult(3, "es", PdfOcrCache.CacheVersion,
        [
            new PdfOcrLine("uno dos", 40, 700, 180, 716,
            [
                new PdfOcrWord("uno", 40, 700, 100, 716),
                new PdfOcrWord("dos", 110, 700, 180, 716)
            ]),
            new PdfOcrLine("tres cuatro", 40, 672, 200, 688,
            [
                new PdfOcrWord("tres", 40, 672, 100, 688),
                new PdfOcrWord("cuatro", 110, 672, 200, 688)
            ])
        ]);
        var map = PdfPageTextMap.FromOcr(600, 800, ocr);

        Assert.Equal(3, PdfSelectionGeometry.MoveWordVertical(map, 1, +1));
        Assert.Equal(0, PdfSelectionGeometry.MoveWordVertical(map, 2, -1));

        var selection = map.Selection(1, 2);
        Assert.NotNull(selection);
        var highlights = new List<PdfSessionHighlight>();
        Assert.True(PdfSelectionGeometry.ToggleHighlight(highlights, 3, map,
            selection.Value.Start, selection.Value.Length, selection.Value.Text));
        var stored = Assert.Single(highlights);
        Assert.Equal("dos tres", stored.Quote);
        Assert.Equal(2, stored.Boxes.Count);

        // Toggling overlapping selection removes the highlight cleanly.
        Assert.False(PdfSelectionGeometry.ToggleHighlight(highlights, 3, map,
            selection.Value.Start, selection.Value.Length, selection.Value.Text));
        Assert.Empty(highlights);
    }

    [Fact]
    public void MergesSameLineWordBoxesIntoContinuousStripsWithoutBridgingLinesOrColumns()
    {
        var map = new PdfPageTextMap(600, 800,
        [
            ("Reyes", 100, 700, 145, 714),
            ("Elfos", 151, 700, 190, 715),
            ("bajo", 196, 698, 228, 715),
            ("Siete", 60, 678, 98, 692),
            ("para", 104, 676, 138, 690),
            ("Col2", 340, 678, 390, 692)
        ]);

        var boxes = PdfSelectionGeometry.MergeLineBoxes(map.Words);
        Assert.Equal(3, boxes.Count);

        // Line 1: "Reyes Elfos bajo" merged into one continuous band with unified height.
        Assert.Equal(100, boxes[0].Left);
        Assert.Equal(228, boxes[0].Right);
        Assert.Equal(698, boxes[0].Bottom);
        Assert.Equal(715, boxes[0].Top);

        // Line 2 (left column): "Siete para" merged into one continuous band.
        Assert.Equal(60, boxes[1].Left);
        Assert.Equal(138, boxes[1].Right);
        Assert.Equal(676, boxes[1].Bottom);
        Assert.Equal(692, boxes[1].Top);

        // Column 2 word across a wide gutter stays separate.
        Assert.Equal(340, boxes[2].Left);
        Assert.Equal(390, boxes[2].Right);
    }

    [Fact]
    public void KeepsStackedCoverLinesSeparateAndHitsSmallerOverlappingWordPrecisely()
    {
        var map = new PdfPageTextMap(600, 842,
        [
            ("EL", 205, 585, 265, 618),
            ("SEÑOR", 115, 480, 480, 602),
            ("DE", 195, 455, 260, 488),
            ("LOS", 275, 455, 365, 488),
            ("ANILLOS", 85, 360, 510, 452)
        ]);

        // "SEÑOR" and "DE" overlap slightly vertically, yet must NOT merge into one giant box.
        // "DE" and "LOS" sit side-by-side on their own row and merge into one tight "DE LOS" band.
        var boxes = PdfSelectionGeometry.MergeLineBoxes(map.Words);
        Assert.Equal(4, boxes.Count);
        Assert.Equal(115, boxes[1].Left); // SEÑOR
        Assert.Equal(195, boxes[2].Left); // DE LOS
        Assert.Equal(365, boxes[2].Right);
        Assert.Equal(85, boxes[3].Left);  // ANILLOS

        // Touching inside the overlap of "SEÑOR" and "DE" hits "DE" (closer center), not "SEÑOR".
        Assert.Equal(2, PdfSelectionGeometry.TryHitWord(map, 225, 482, 1.8, 1.8, 24));
        Assert.Equal(2, map.ClosestWord(225, 482));
        // Touching "LOS" hits "LOS" separately from "DE".
        Assert.Equal(3, PdfSelectionGeometry.TryHitWord(map, 320, 472, 1.8, 1.8, 24));
    }
}
