using System.Text.Json.Nodes;
using NebulaReader.Models;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public class PdfDrawingTests
{
    [Fact]
    public async Task DrawingsSurviveReopenUpdateBackupRestoreDeleteAndLegacyImport()
    {
        var sourcePath = Path.Combine(Path.GetTempPath(), $"nebula_draw_{Guid.NewGuid():N}.db3");
        var targetPath = Path.Combine(Path.GetTempPath(), $"nebula_draw_{Guid.NewGuid():N}.db3");
        var legacyPath = Path.Combine(Path.GetTempPath(), $"nebula_draw_{Guid.NewGuid():N}.db3");
        LibraryDatabase? source = null;
        LibraryDatabase? reopened = null;
        LibraryDatabase? target = null;
        LibraryDatabase? legacyDb = null;
        try
        {
            source = new LibraryDatabase(sourcePath);
            var pdf = new BookItem { Title = "Manual", FilePath = "manual.pdf", Format = BookFormat.Pdf, TotalPages = 10 };
            await source.SaveBookAsync(pdf);

            var strokesPage2 = new List<PdfInkStroke>
            {
                new("red", 3.0f, [new(50, 700), new(120, 680), new(220, 675)]),
                new("blue", 1.6f, [new(300, 400), new(340, 420)])
            };
            var strokesPage5 = new List<PdfInkStroke>
            {
                new("green", 5.2f, [new(100, 200)])
            };
            await source.SavePdfPageDrawingAsync(new PdfPageDrawing
            {
                BookId = pdf.Id,
                PageNumber = 2,
                PageWidth = 595.28,
                PageHeight = 841.89,
                StrokesJson = PdfDrawingEngine.SerializeStrokes(strokesPage2),
                UpdatedAtUtc = DateTime.UtcNow
            });
            await source.SavePdfPageDrawingAsync(new PdfPageDrawing
            {
                BookId = pdf.Id,
                PageNumber = 5,
                PageWidth = 595.28,
                PageHeight = 841.89,
                StrokesJson = PdfDrawingEngine.SerializeStrokes(strokesPage5),
                UpdatedAtUtc = DateTime.UtcNow
            });

            // Reopen database from disk.
            await source.CloseAsync();
            source = null;
            reopened = new LibraryDatabase(sourcePath);
            var loaded = await reopened.GetPdfDrawingsAsync(pdf.Id);
            Assert.Equal(2, loaded.Count);
            Assert.Equal(2, loaded[0].PageNumber);
            Assert.Equal(2, loaded[0].StrokeCount);
            var parsedP2 = PdfDrawingEngine.DeserializeStrokes(loaded[0].StrokesJson);
            Assert.Equal(2, parsedP2.Count);
            Assert.Equal("red", parsedP2[0].ColorKey);
            Assert.Equal(3, parsedP2[0].Points.Count);
            Assert.Equal(220, parsedP2[0].Points[2].X);

            // Export backup & restore into fresh database.
            using var backupStream = new MemoryStream();
            await new LibraryBackupService(reopened).ExportAsync(backupStream);
            backupStream.Position = 0;

            target = new LibraryDatabase(targetPath);
            await new LibraryBackupService(target).ImportAsync(backupStream);
            var restored = await target.GetPdfDrawingsAsync(pdf.Id);
            Assert.Equal(2, restored.Count);
            Assert.Equal(2, restored[0].StrokeCount);
            Assert.Equal(1, restored[1].StrokeCount);

            // Idempotent re-import.
            backupStream.Position = 0;
            await new LibraryBackupService(target).ImportAsync(backupStream);
            Assert.Equal(2, (await target.GetPdfDrawingsAsync(pdf.Id)).Count);

            // Deleting empty strokes removes the page row cleanly.
            await target.SavePdfPageDrawingAsync(new PdfPageDrawing
            {
                BookId = pdf.Id, PageNumber = 5, PageWidth = 595.28, PageHeight = 841.89,
                StrokesJson = "[]"
            });
            Assert.Single(await target.GetPdfDrawingsAsync(pdf.Id));

            // Deleting book cascades to drawings.
            await target.DeleteBookAsync(pdf.Id);
            Assert.Empty(await target.GetPdfDrawingsAsync(pdf.Id));

            // Legacy backup without "pdfDrawings" imports cleanly.
            backupStream.Position = 0;
            var legacyJson = JsonNode.Parse(backupStream)!.AsObject();
            foreach (var b in legacyJson["books"]!.AsArray()) b!.AsObject().Remove("pdfDrawings");
            using var legacyStream = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(legacyJson));
            legacyDb = new LibraryDatabase(legacyPath);
            await new LibraryBackupService(legacyDb).ImportAsync(legacyStream);
            Assert.Empty(await legacyDb.GetPdfDrawingsAsync(pdf.Id));

            // Malformed strokes JSON in backup is rejected.
            backupStream.Position = 0;
            var invalidJson = JsonNode.Parse(backupStream)!.AsObject();
            invalidJson["books"]![0]!["pdfDrawings"]![0]!["strokesJson"] = "[{\"c\":\"bad\",\"w\":3,\"p\":[1,2]}]";
            using var invalidStream = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(invalidJson));
            await Assert.ThrowsAsync<InvalidDataException>(() => new LibraryBackupService(legacyDb).ImportAsync(invalidStream));
        }
        finally
        {
            if (source != null) await source.CloseAsync();
            if (reopened != null) await reopened.CloseAsync();
            if (target != null) await target.CloseAsync();
            if (legacyDb != null) await legacyDb.CloseAsync();
            File.Delete(sourcePath);
            File.Delete(targetPath);
            File.Delete(legacyPath);
        }
    }

    [Fact]
    public void DecimationEraserAndUndoRedoWorkDeterministically()
    {
        var pts = new List<PdfDrawingPoint>();
        Assert.True(PdfDrawingEngine.TryAppendPoint(pts, 100, 200, 595, 842));
        // Point too close is decimated.
        Assert.False(PdfDrawingEngine.TryAppendPoint(pts, 100.3, 200.4, 595, 842));
        // Point outside page is clamped.
        Assert.True(PdfDrawingEngine.TryAppendPoint(pts, 700, -20, 595, 842));
        Assert.Equal(595, pts[^1].X);
        Assert.Equal(0, pts[^1].Y);

        var history = new PdfDrawingHistory();
        var strokes = new List<PdfInkStroke>();

        var s1 = new PdfInkStroke("red", 3.0f, [new(50, 500), new(200, 500)]);
        var s2 = new PdfInkStroke("blue", 3.0f, [new(50, 300), new(200, 300)]);
        history.RecordBeforeChange(strokes);
        strokes.Add(s1);
        history.RecordBeforeChange(strokes);
        strokes.Add(s2);
        Assert.Equal(2, strokes.Count);

        // Erase near s1 removes only s1.
        var (afterErase, removed) = PdfDrawingEngine.EraseAt(strokes, 125, 504, eraserRadiusPt: 10);
        Assert.True(removed);
        Assert.Single(afterErase);
        Assert.Equal("blue", afterErase[0].ColorKey);

        history.RecordBeforeChange(strokes);
        strokes = afterErase;

        // Undo restores s1; Redo re-applies erase.
        strokes = history.Undo(strokes)!;
        Assert.Equal(2, strokes.Count);
        Assert.True(history.CanRedo);
        strokes = history.Redo(strokes)!;
        Assert.Single(strokes);
        Assert.Equal("blue", strokes[0].ColorKey);

        // Undo back to empty page.
        strokes = history.Undo(strokes)!;
        strokes = history.Undo(strokes)!;
        strokes = history.Undo(strokes)!;
        Assert.Empty(strokes);
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void StrokeCoordinatesRemainAlignedAcrossZoomPanAndRotation()
    {
        const double pageW = 595.28;
        const double pageH = 841.89;
        // Portrait screen at 2.5x zoom with pan.
        var (pdfX, pdfY) = PdfSelectionGeometry.ScreenToPdf(
            pixelX: 620, pixelY: 810,
            canvasWidth: 1080, canvasHeight: 1920,
            zoom: 2.5f, panX: -140f, panY: 95f,
            destLeft: 90, destTop: 220, destWidth: 900, destHeight: 1272,
            pageWidth: pageW, pageHeight: pageH);

        // Re-project the same PDF coordinate onto a rotated landscape viewport.
        var (lx, ly) = PdfSelectionGeometry.PdfToScreen(
            pdfX, pdfY,
            canvasWidth: 1920, canvasHeight: 1080,
            zoom: 1.0f, panX: 0f, panY: 0f,
            destLeft: 590, destTop: 20, destWidth: 740, destHeight: 1040,
            pageWidth: pageW, pageHeight: pageH);
        var (backX, backY) = PdfSelectionGeometry.ScreenToPdf(
            lx, ly,
            canvasWidth: 1920, canvasHeight: 1080,
            zoom: 1.0f, panX: 0f, panY: 0f,
            destLeft: 590, destTop: 20, destWidth: 740, destHeight: 1040,
            pageWidth: pageW, pageHeight: pageH);

        Assert.InRange(Math.Abs(backX - pdfX), 0, 0.05);
        Assert.InRange(Math.Abs(backY - pdfY), 0, 0.05);
    }

    [Fact]
    public void LongContinuousStrokeNeverStopsDrawingAndRoundTripsCleanly()
    {
        const double pageW = 595.28;
        const double pageH = 841.89;

        // 1. Long smooth multi-pass stroke (> 3,500 samples, > 6,000 pt total travel): simplifies in-place and continues.
        var smoothPoints = new List<PdfDrawingPoint>();
        var simplifiedHits = 0;
        var splitSegments = new List<PdfInkStroke>();

        for (var i = 0; i < 3600; i++)
        {
            var t = i * 0.08;
            var x = 40 + (i * 2.0) % 500;
            var y = 60 + 25 * Math.Sin(t) + (i / 250) * 45;
            var status = PdfDrawingEngine.TryAppendPointWithContinuation(
                smoothPoints, x, y, pageW, pageH, out var pt);
            if (status == PdfAppendPointStatus.AppendedAfterSimplify)
            {
                simplifiedHits++;
            }
            else if (status == PdfAppendPointStatus.SplitRequired)
            {
                var bridge = smoothPoints[^1];
                splitSegments.Add(new PdfInkStroke("red", 3.0f, PdfDrawingEngine.SimplifyPoints(smoothPoints)));
                smoothPoints = [bridge, pt];
            }
        }
        splitSegments.Add(new PdfInkStroke("red", 3.0f, PdfDrawingEngine.SimplifyPoints(smoothPoints)));

        Assert.True(simplifiedHits > 0 || splitSegments.Count > 1);
        Assert.All(splitSegments, s => Assert.InRange(s.Points.Count, 2, PdfDrawingEngine.MaxPointsPerStroke));

        var smoothJson = PdfDrawingEngine.SerializeStrokes(splitSegments);
        Assert.True(PdfDrawingEngine.IsValidStrokesJson(smoothJson, out var smoothCount));
        Assert.Equal(splitSegments.Count, smoothCount);
        var restoredSmooth = PdfDrawingEngine.DeserializeStrokes(smoothJson);
        Assert.Equal(splitSegments.Count, restoredSmooth.Count);
        Assert.Equal(Math.Round(smoothPoints[^1].X, 1), restoredSmooth[^1].Points[^1].X);
        Assert.Equal(Math.Round(smoothPoints[^1].Y, 1), restoredSmooth[^1].Points[^1].Y);

        // 2. Extremely dense sharp-corner zigzag (> 3,000 irreducible vertices): triggers seamless chained split with zero gap.
        var densePoints = new List<PdfDrawingPoint>();
        var denseSegments = new List<PdfInkStroke>();
        var splits = 0;
        for (var i = 0; i < 3200; i++)
        {
            var row = i / 80;
            var col = i % 80;
            var x = 20 + col * 6.5;
            var y = 30 + row * 18 + ((i & 1) == 0 ? 0 : 12);
            var status = PdfDrawingEngine.TryAppendPointWithContinuation(
                densePoints, x, y, pageW, pageH, out var pt);
            if (status == PdfAppendPointStatus.SplitRequired)
            {
                splits++;
                var bridge = densePoints[^1];
                denseSegments.Add(new PdfInkStroke("blue", 3.0f, PdfDrawingEngine.SimplifyPoints(densePoints)));
                densePoints = [bridge, pt];
            }
        }
        denseSegments.Add(new PdfInkStroke("blue", 3.0f, PdfDrawingEngine.SimplifyPoints(densePoints)));

        Assert.True(splits >= 1, "Dense sharp scribble should split seamlessly instead of stopping.");
        for (var s = 1; s < denseSegments.Count; s++)
        {
            // Bridge continuity: each continuation segment starts at the exact last point of the previous segment.
            Assert.Equal(denseSegments[s - 1].Points[^1], denseSegments[s].Points[0]);
        }

        // Single undo step reverts the entire multi-segment continuous gesture at once.
        var history = new PdfDrawingHistory();
        var pageStrokes = new List<PdfInkStroke>();
        history.RecordBeforeChange(pageStrokes);
        pageStrokes.AddRange(denseSegments);
        Assert.Equal(denseSegments.Count, pageStrokes.Count);

        pageStrokes = history.Undo(pageStrokes)!;
        Assert.Empty(pageStrokes);
    }

    [Fact]
    public void SimplifyPointsIsIterativeAndSerializeAlwaysStaysWithinValidJsonBounds()
    {
        // 10,000-point polyline simplifies iteratively without stack overflow and preserves endpoints.
        var huge = new List<PdfDrawingPoint>(10_000);
        for (var i = 0; i < 10_000; i++)
            huge.Add(new PdfDrawingPoint(10 + i * 0.05, 100 + Math.Sin(i * 0.01) * 0.2));

        var simplified = PdfDrawingEngine.SimplifyPoints(huge, epsilonPt: 0.65);
        Assert.True(simplified.Count < 200);
        Assert.Equal(huge[0], simplified[0]);
        Assert.Equal(huge[^1], simplified[^1]);

        // Even an extreme page with hundreds of dense strokes serializes to valid, reloadable JSON.
        var heavyPage = new List<PdfInkStroke>(250);
        for (var s = 0; s < 250; s++)
        {
            var pts = new List<PdfDrawingPoint>(1500);
            for (var i = 0; i < 1500; i++)
                pts.Add(new PdfDrawingPoint(10 + (i * 1.7) % 570, 10 + ((s * 13 + i * 7) % 800)));
            heavyPage.Add(new PdfInkStroke("purple", 3.0f, pts));
        }

        var json = PdfDrawingEngine.SerializeStrokes(heavyPage);
        Assert.True(json.Length <= PdfDrawingEngine.MaxStrokesJsonLength);
        Assert.True(PdfDrawingEngine.IsValidStrokesJson(json, out var count));
        Assert.True(count > 0);
        Assert.Equal(count, PdfDrawingEngine.DeserializeStrokes(json).Count);
    }
}
