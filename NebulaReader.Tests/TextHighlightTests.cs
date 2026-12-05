using System.Text.Json.Nodes;
using NebulaReader.Models;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public class TextHighlightTests
{
    [Fact]
    public async Task MultiLineHighlightsSurviveReopenEditBackupRestoreDeleteAndLegacyImport()
    {
        var sourcePath = Path.Combine(Path.GetTempPath(), $"nebula_hl_{Guid.NewGuid():N}.db3");
        var targetPath = Path.Combine(Path.GetTempPath(), $"nebula_hl_{Guid.NewGuid():N}.db3");
        var legacyPath = Path.Combine(Path.GetTempPath(), $"nebula_hl_{Guid.NewGuid():N}.db3");
        LibraryDatabase? source = null;
        LibraryDatabase? reopened = null;
        LibraryDatabase? target = null;
        LibraryDatabase? legacyDb = null;
        try
        {
            source = new LibraryDatabase(sourcePath);
            var pdf = new BookItem { Title = "PDF", FilePath = "book.pdf", Format = BookFormat.Pdf, TotalPages = 5 };
            var epub = new BookItem { Title = "EPUB", FilePath = "book.epub", Format = BookFormat.Epub, TotalPages = 3 };
            await source.SaveBookAsync(pdf);
            await source.SaveBookAsync(epub);

            var multiLineBoxes = new List<PdfRectBox>
            {
                new(72, 700, 520, 714),
                new(72, 682, 340, 696)
            };
            var pdfHl = new TextHighlight
            {
                BookId = pdf.Id,
                Format = BookFormat.Pdf,
                PageNumber = 2,
                TextOffset = 15,
                Quote = "primera línea\nsegunda línea",
                AnchorText = "primera línea segunda línea",
                Prefix = "Antes de la ",
                Suffix = " después del pasaje.",
                ColorKey = "yellow",
                PdfRectsJson = HighlightColors.SerializePdfRects(multiLineBoxes),
                PdfLeft = 72,
                PdfBottom = 682,
                PdfRight = 520,
                PdfTop = 714
            };
            var epubHl = new TextHighlight
            {
                BookId = epub.Id,
                Format = BookFormat.Epub,
                SpinePath = "Text/ch1.xhtml",
                PageNumber = 1,
                TextOffset = 42,
                Quote = "pasaje EPUB",
                AnchorText = "pasaje EPUB",
                Prefix = "Inicio ",
                Suffix = " fin",
                ColorKey = "green"
            };
            await source.SaveTextHighlightAsync(pdfHl);
            await source.SaveTextHighlightAsync(epubHl);

            // Simulate closing and reopening the database.
            await source.CloseAsync();
            source = null;
            reopened = new LibraryDatabase(sourcePath);
            var reloadedPdf = (await reopened.GetTextHighlightsAsync(pdf.Id)).Single();
            Assert.Equal("yellow", reloadedPdf.ColorKey);
            var reloadedBoxes = HighlightColors.DeserializePdfRects(reloadedPdf.PdfRectsJson);
            Assert.Equal(2, reloadedBoxes.Count);
            Assert.Equal(700, reloadedBoxes[0].Bottom);
            Assert.Equal(340, reloadedBoxes[1].Right);

            // Edit highlight color and persist.
            reloadedPdf.ColorKey = "cyan";
            reloadedPdf.UpdatedAtUtc = DateTime.UtcNow.AddSeconds(5);
            await reopened.SaveTextHighlightAsync(reloadedPdf);

            // Export backup and restore into a brand new database.
            using var backupStream = new MemoryStream();
            await new LibraryBackupService(reopened).ExportAsync(backupStream);
            backupStream.Position = 0;

            target = new LibraryDatabase(targetPath);
            await new LibraryBackupService(target).ImportAsync(backupStream);

            var restoredPdf = (await target.GetTextHighlightsAsync(pdf.Id)).Single();
            Assert.Equal("cyan", restoredPdf.ColorKey);
            Assert.Equal(2, HighlightColors.DeserializePdfRects(restoredPdf.PdfRectsJson).Count);
            Assert.Equal("Antes de la ", restoredPdf.Prefix);
            var restoredEpub = (await target.GetTextHighlightsAsync(epub.Id)).Single();
            Assert.Equal("green", restoredEpub.ColorKey);
            Assert.Equal("Text/ch1.xhtml", restoredEpub.SpinePath);

            // Re-importing the same backup is idempotent (no duplicate highlights).
            backupStream.Position = 0;
            await new LibraryBackupService(target).ImportAsync(backupStream);
            Assert.Single(await target.GetTextHighlightsAsync(pdf.Id));
            Assert.Single(await target.GetTextHighlightsAsync(epub.Id));

            // Deleting one highlight and deleting a book cleans up properly.
            await target.DeleteTextHighlightAsync(pdf.Id, restoredPdf.Id);
            Assert.Empty(await target.GetTextHighlightsAsync(pdf.Id));
            await target.DeleteBookAsync(epub.Id);
            Assert.Empty(await target.GetTextHighlightsAsync(epub.Id));

            // Legacy backup without "textHighlights" property imports cleanly.
            backupStream.Position = 0;
            var legacyJson = JsonNode.Parse(backupStream)!.AsObject();
            foreach (var book in legacyJson["books"]!.AsArray())
                book!.AsObject().Remove("textHighlights");
            using var legacyStream = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(legacyJson));
            legacyDb = new LibraryDatabase(legacyPath);
            await new LibraryBackupService(legacyDb).ImportAsync(legacyStream);
            Assert.Empty(await legacyDb.GetTextHighlightsAsync(pdf.Id));

            // Invalid color in backup is rejected.
            backupStream.Position = 0;
            var invalidColorJson = JsonNode.Parse(backupStream)!.AsObject();
            invalidColorJson["books"]![0]!["textHighlights"]![0]!["colorKey"] = "neon-invalid";
            using var invalidStream = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(invalidColorJson));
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
    public void HighlightBoxesResolveAcrossNativeOcrAdaptiveTextAndZoom()
    {
        var ocr = new PdfOcrResult(3, "es", "test-ocr", [
            new PdfOcrLine("Primera línea del", 60, 620, 260, 636, [
                new PdfOcrWord("Primera", 60, 620, 125, 636),
                new PdfOcrWord("línea", 132, 620, 180, 636),
                new PdfOcrWord("del", 188, 620, 220, 636)
            ]),
            new PdfOcrLine("pasaje reconocido", 60, 600, 240, 616, [
                new PdfOcrWord("pasaje", 60, 600, 120, 616),
                new PdfOcrWord("reconocido", 128, 600, 225, 616)
            ])
        ]);
        var map = PdfPageTextMap.FromOcr(595, 842, ocr);
        var sel = map.Selection(1, 4); // "línea del pasaje reconocido"
        Assert.NotNull(sel);

        var merged = PdfSelectionGeometry.MergeLineBoxes(map.InRange(sel!.Value.Start, sel.Value.Length));
        Assert.Equal(2, merged.Count);

        var hl = new TextHighlight
        {
            BookId = "b1",
            Format = BookFormat.Pdf,
            PageNumber = 3,
            TextOffset = sel.Value.Start,
            Quote = sel.Value.Text,
            AnchorText = sel.Value.Text,
            Prefix = "Primera ",
            Suffix = "",
            ColorKey = "pink",
            PdfRectsJson = HighlightColors.SerializePdfRects(merged),
            PdfLeft = merged.Min(b => b.Left),
            PdfBottom = merged.Min(b => b.Bottom),
            PdfRight = merged.Max(b => b.Right),
            PdfTop = merged.Max(b => b.Top)
        };

        // Direct PdfRectsJson resolution works even without text map.
        var fromJson = PdfSelectionGeometry.ResolveHighlightBoxes(hl, map: null);
        Assert.Equal(2, fromJson.Count);

        // Adaptive HTML text with newline between lines still locates exact range.
        var adaptiveBody = "Primera línea del\n\npasaje reconocido al final.";
        var range = FragmentCommentAnchor.LocateRange(adaptiveBody, hl);
        Assert.NotNull(range);
        Assert.Equal("línea del\n\npasaje reconocido", adaptiveBody.Substring(range!.Value.Offset, range.Value.Length));

        // Hit-testing on zoomed screen maps cleanly back to the saved highlight.
        var hit = PdfSelectionGeometry.HitTestHighlight([hl], map, pdfX: 150, pdfY: 628,
            pixelsPerPdfX: 2.0, pixelsPerPdfY: 2.0, maxPixelDistance: 6);
        Assert.Same(hl, hit);

        var screenBounds = PdfSelectionGeometry.GetBoxesScreenBounds(fromJson, map.Width, map.Height,
            canvasWidth: 1000, canvasHeight: 1400, zoom: 2.0f, panX: 40f, panY: -20f,
            destLeft: 100, destTop: 50, destWidth: 800, destHeight: 1130);
        Assert.NotNull(screenBounds);
        Assert.True(screenBounds!.Value.Right > screenBounds.Value.Left);
        Assert.True(screenBounds.Value.Bottom > screenBounds.Value.Top);

        // Anchor-based fallback resolves multi-line boxes when PdfRectsJson is absent.
        var withoutRects = new TextHighlight
        {
            BookId = "b1", Format = BookFormat.Pdf, PageNumber = 3,
            TextOffset = 0, Quote = sel.Value.Text, AnchorText = sel.Value.Text,
            Prefix = "Primera ", ColorKey = "orange"
        };
        var resolvedFromAnchor = PdfSelectionGeometry.ResolveHighlightBoxes(withoutRects, map);
        Assert.Equal(2, resolvedFromAnchor.Count);
    }

    [Fact]
    public void HighlightPaletteColorsAreTranslucentAndValidateRectsJson()
    {
        Assert.True(HighlightColors.Palette.Count >= 5);
        foreach (var option in HighlightColors.Palette)
        {
            Assert.True(HighlightColors.IsValid(option.Key));
            Assert.InRange(option.PdfAlpha, (byte)64, (byte)128);
            Assert.Contains("rgba(", option.LightWebCss);
            Assert.Contains("rgba(", option.DarkWebCss);
        }
        Assert.Equal(HighlightColors.DefaultKey, HighlightColors.Normalize("unknown"));
        Assert.False(HighlightColors.IsValid("unknown"));
        Assert.True(HighlightColors.IsValidPdfRectsJson(null));
        Assert.False(HighlightColors.IsValidPdfRectsJson("not-json"));
        Assert.False(HighlightColors.IsValidPdfRectsJson("[[100,50,20,60]]")); // right < left
    }
}
