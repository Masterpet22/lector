using System.Formats.Tar;
using System.Reflection;
using System.Text;
using NebulaReader.Models;
using NebulaReader.Services;
using SkiaSharp;
using Xunit;

namespace NebulaReader.Tests;

public class PhaseSevenVisualReadingTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    [Fact]
    public void DoublePageSpreadPlanner_SupportsCoverSoloAndPanoramicPagesBidirectionally()
    {
        // 6 páginas: portada (0), normales (1, 2), panorámica (3), normales (4, 5).
        float? Aspect(int i) => i == 3 ? 0.65f : 1.42f;

        // Sin Cover Solo: (0,1), (2 solo porque 3 es panorámica), (3 panorámica sola), (4,5).
        Assert.Equal(new PageSpread(0, 1), DoublePageSpreadPlanner.ResolveSpread(0, 6, coverSolo: false, Aspect));
        Assert.Equal(new PageSpread(0, 1), DoublePageSpreadPlanner.ResolveSpread(1, 6, coverSolo: false, Aspect));
        Assert.Equal(new PageSpread(2, null), DoublePageSpreadPlanner.ResolveSpread(2, 6, coverSolo: false, Aspect));
        Assert.Equal(new PageSpread(3, null), DoublePageSpreadPlanner.ResolveSpread(3, 6, coverSolo: false, Aspect));
        Assert.Equal(new PageSpread(4, 5), DoublePageSpreadPlanner.ResolveSpread(4, 6, coverSolo: false, Aspect));
        Assert.Equal(new PageSpread(4, 5), DoublePageSpreadPlanner.ResolveSpread(5, 6, coverSolo: false, Aspect));

        // Con Cover Solo: (0 portada sola), (1,2), (3 panorámica sola), (4,5).
        Assert.Equal(new PageSpread(0, null), DoublePageSpreadPlanner.ResolveSpread(0, 6, coverSolo: true, Aspect));
        Assert.Equal(new PageSpread(1, 2), DoublePageSpreadPlanner.ResolveSpread(1, 6, coverSolo: true, Aspect));
        Assert.Equal(new PageSpread(1, 2), DoublePageSpreadPlanner.ResolveSpread(2, 6, coverSolo: true, Aspect));
        Assert.Equal(new PageSpread(3, null), DoublePageSpreadPlanner.ResolveSpread(3, 6, coverSolo: true, Aspect));
        Assert.Equal(new PageSpread(4, 5), DoublePageSpreadPlanner.ResolveSpread(4, 6, coverSolo: true, Aspect));

        // Navegación adelante y atrás consistente con Cover Solo + panorámica.
        var forward = new List<int> { 0 };
        var pos = 0;
        while (pos < 4)
        {
            pos = DoublePageSpreadPlanner.GetNextSpreadStart(pos, 6, coverSolo: true, Aspect);
            forward.Add(pos);
        }
        Assert.Equal([0, 1, 3, 4], forward);

        var backward = new List<int> { 4 };
        pos = 4;
        while (pos > 0)
        {
            pos = DoublePageSpreadPlanner.GetPreviousSpreadStart(pos, 6, coverSolo: true, Aspect);
            backward.Add(pos);
        }
        Assert.Equal([4, 3, 1, 0], backward);
    }

    [Fact]
    public void PdfTextExtractor_ExtractsHierarchicalNativePdfOutline()
    {
        var pdfBytes = BuildMinimalPdfWithOutline();
        using var stream = new MemoryStream(pdfBytes);
        using var extractor = PdfTextExtractor.Open(stream);

        Assert.Equal(3, extractor.PageCount);
        var outline = extractor.ExtractOutline();

        Assert.Equal(3, outline.Count);
        Assert.Equal("Prólogo", outline[0].Title);
        Assert.Equal(1, outline[0].PageNumber);
        Assert.Equal(0, outline[0].Level);

        Assert.Equal("Capítulo 1", outline[1].Title);
        Assert.Equal(2, outline[1].PageNumber);
        Assert.Equal(0, outline[1].Level);

        Assert.Equal("Sección 1.1", outline[2].Title);
        Assert.Equal(3, outline[2].PageNumber);
        Assert.Equal(1, outline[2].Level);
        Assert.Contains("↳ Sección 1.1", outline[2].IndentedTitle);
        Assert.Equal("Pág. 3", outline[2].PageLabel);
    }

    [Fact]
    public async Task Cb7BookSource_OpensReal7ZipArchiveWithNaturalSortCoverAndComicInfo()
    {
        var asm = Assembly.GetExecutingAssembly();
        var resourceName = asm.GetManifestResourceNames()
            .Single(name => name.EndsWith("sample_comic.cb7", StringComparison.OrdinalIgnoreCase));

        using var rawStream = asm.GetManifestResourceStream(resourceName)!;
        using var buffer = new MemoryStream();
        await rawStream.CopyToAsync(buffer);
        buffer.Position = 0;

        // Verifica extracción de ComicInfo.xml desde CB7.
        var metadata = BookMetadataExtractor.ExtractFromStream(buffer, BookFormat.Cb7, "Fallback");
        Assert.Equal("Nebula 7Z", metadata.SeriesName);
        Assert.Equal("Episodio 7Z", metadata.EmbeddedTitle);
        Assert.Contains("pruebas", metadata.Tags, StringComparer.OrdinalIgnoreCase);

        // Verifica apertura y lectura de páginas desde CB7.
        buffer.Position = 0;
        using var source = new Cb7BookSource("Muestra CB7", buffer, leaveOpen: true);
        Assert.Equal(3, source.PageCount);

        await using var p0 = await source.GetPageStreamAsync(0);
        await using var p1 = await source.GetPageStreamAsync(1);
        await using var p2 = await source.GetPageStreamAsync(2);
        await using var cover = await source.GetCoverThumbnailAsync();
        Assert.True(p0.Length > 20);
        Assert.True(p2.Length > 20);
        Assert.True(cover.Length > 20);
        // Orden natural: page_1 (4x6), page_2 (6x8), page_10 (8x10).
        using var d0 = SKBitmap.Decode(p0);
        using var d1 = SKBitmap.Decode(p1);
        using var d2 = SKBitmap.Decode(p2);
        Assert.NotNull(d0);
        Assert.NotNull(d1);
        Assert.NotNull(d2);
        Assert.Equal(4, d0.Width);
        Assert.Equal(6, d1.Width);
        Assert.Equal(8, d2.Width);
    }

    [Fact]
    public async Task CbtBookSource_OpensRealTarArchiveWithNaturalSortAndComicInfo()
    {
        using var tarStream = new MemoryStream();
        using (var writer = new TarWriter(tarStream, TarEntryFormat.Ustar, leaveOpen: true))
        {
            var png1 = EncodeSolidPng(4, 6, SKColors.Red);
            var png2 = EncodeSolidPng(6, 8, SKColors.Blue);
            var png10 = EncodeSolidPng(8, 10, SKColors.Green);

            await WriteTarEntryAsync(writer, "page_10.png", png10);
            await WriteTarEntryAsync(writer, "page_2.png", png2);
            await WriteTarEntryAsync(writer, "page_1.png", png1);
            await WriteTarEntryAsync(writer, "ComicInfo.xml",
                Encoding.UTF8.GetBytes("<ComicInfo><Title>Volumen TAR</Title><Series>Crónicas TAR</Series></ComicInfo>"));
        }

        // Verifica magic ustar en offset 257.
        var bytes = tarStream.ToArray();
        Assert.Equal("ustar", Encoding.ASCII.GetString(bytes, 257, 5));

        tarStream.Position = 0;
        var metadata = BookMetadataExtractor.ExtractFromStream(tarStream, BookFormat.Cbt, "Fallback");
        Assert.Equal("Crónicas TAR", metadata.SeriesName);
        Assert.Equal("Volumen TAR", metadata.EmbeddedTitle);

        tarStream.Position = 0;
        using var source = new CbtBookSource("Muestra CBT", tarStream, leaveOpen: true);
        Assert.Equal(3, source.PageCount);

        // Orden natural: page_1 (4x6), page_2 (6x8), page_10 (8x10).
        await using var s0 = await source.GetPageStreamAsync(0);
        await using var s1 = await source.GetPageStreamAsync(1);
        await using var s2 = await source.GetPageStreamAsync(2);
        using var b0 = SKBitmap.Decode(s0);
        using var b1 = SKBitmap.Decode(s1);
        using var b2 = SKBitmap.Decode(s2);
        Assert.Equal(4, b0!.Width);
        Assert.Equal(6, b1!.Width);
        Assert.Equal(8, b2!.Width);

        // Verifica registro de extensiones en DocumentFileTypes y FileAssociationRegistration.
        Assert.Contains(".cb7", DocumentFileTypes.Extensions);
        Assert.Contains(".cbt", DocumentFileTypes.Extensions);
        var regEntries = FileAssociationRegistration.Build(@"C:\Apps\NebulaReader.exe");
        Assert.Contains(regEntries, e => e.Name == ".cb7" && e.Value == "NebulaReader.CB7");
        Assert.Contains(regEntries, e => e.Name == ".cbt" && e.Value == "NebulaReader.CBT");
    }

    [Fact]
    public void PageMarginCropper_TrimsUniformWhiteMarginsSafelyAndLeavesFullBleedAndBlankPagesIntact()
    {
        // Página con márgenes blancos amplios (20% por cada lado) alrededor de un panel oscuro.
        using var bordered = new SKBitmap(200, 300, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bordered))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = new SKColor(28, 24, 42) };
            canvas.DrawRect(40, 60, 120, 180, paint);
        }

        var bounds = PageMarginCropper.ComputeContentBounds(bordered);
        // Debe recortar márgenes significativamente pero conservar todo el panel [40..160] x [60..240].
        Assert.True(bounds.Left > 15 && bounds.Left <= 40, $"Left={bounds.Left}");
        Assert.True(bounds.Right < 185 && bounds.Right >= 160, $"Right={bounds.Right}");
        Assert.True(bounds.Top > 25 && bounds.Top <= 60, $"Top={bounds.Top}");
        Assert.True(bounds.Bottom < 275 && bounds.Bottom >= 240, $"Bottom={bounds.Bottom}");

        var norm = PageMarginCropper.ToNormalizedRect(bounds, bordered.Width, bordered.Height);
        Assert.NotEqual(PageMarginCropper.FullNormalizedRect, norm);

        // Reconstrucción de destino completo debe ser consistente para alinear overlays PDF.
        var croppedDest = new SKRect(0, 0, 100, 150);
        var fullDest = PageMarginCropper.ExpandDestinationToFullPage(croppedDest, norm);
        Assert.True(fullDest.Left < 0);
        Assert.True(fullDest.Top < 0);
        Assert.True(fullDest.Right > 100);
        Assert.True(fullDest.Bottom > 150);

        // Página completamente blanca no se recorta.
        using var blank = new SKBitmap(200, 300, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(blank)) canvas.Clear(SKColors.White);
        Assert.Equal(PageMarginCropper.FullNormalizedRect, PageMarginCropper.ComputeNormalizedContentRect(blank));

        // Página a sangre completa (sin márgenes blancos) no se recorta.
        using var fullBleed = new SKBitmap(200, 300, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(fullBleed)) canvas.Clear(new SKColor(40, 50, 70));
        Assert.Equal(PageMarginCropper.FullNormalizedRect, PageMarginCropper.ComputeNormalizedContentRect(fullBleed));
    }

    [Fact]
    public async Task LibraryDatabaseAndBackup_RoundTripPhaseSevenPreferencesAndCb7CbtBooks()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"nebula_p7_db_{Guid.NewGuid():N}.db3");
        var importDbPath = Path.Combine(Path.GetTempPath(), $"nebula_p7_imp_{Guid.NewGuid():N}.db3");
        try
        {
            var db = new LibraryDatabase(dbPath);
            var cb7 = new BookItem
            {
                Id = "cb7-1",
                Title = "Cómic 7Z",
                FilePath = "comic.cb7",
                Format = BookFormat.Cb7,
                TotalPages = 24,
                CurrentPage = 5
            };
            var cbt = new BookItem
            {
                Id = "cbt-1",
                Title = "Cómic TAR",
                FilePath = "comic.cbt",
                Format = BookFormat.Cbt,
                TotalPages = 18,
                CurrentPage = 2
            };
            await db.SaveBookAsync(cb7);
            await db.SaveBookAsync(cbt);

            await db.SaveReaderPreferencesAsync(new BookReaderPreferences
            {
                BookId = cb7.Id,
                LayoutMode = ReaderLayoutMode.DoublePage,
                VisualFilter = ReaderVisualFilter.OledWarmDim,
                CoverSoloInDoublePage = true,
                SmartCropMargins = true
            });

            var loaded = await db.GetReaderPreferencesAsync(cb7.Id);
            Assert.NotNull(loaded);
            Assert.True(loaded.CoverSoloInDoublePage);
            Assert.True(loaded.SmartCropMargins);
            Assert.Equal(ReaderVisualFilter.OledWarmDim, loaded.VisualFilter);

            var backupService = new LibraryBackupService(db);
            using var ms = new MemoryStream();
            var exportedCount = await backupService.ExportAsync(ms);
            Assert.Equal(2, exportedCount);
            ms.Position = 0;

            var targetDb = new LibraryDatabase(importDbPath);
            var targetBackup = new LibraryBackupService(targetDb);
            var imported = await targetBackup.ImportAsync(ms);
            Assert.Equal(2, imported.Added);

            var importedPrefs = await targetDb.GetReaderPreferencesAsync(cb7.Id);
            Assert.NotNull(importedPrefs);
            Assert.True(importedPrefs.CoverSoloInDoublePage);
            Assert.True(importedPrefs.SmartCropMargins);
            Assert.Equal(ReaderVisualFilter.OledWarmDim, importedPrefs.VisualFilter);
        }
        finally
        {
            TryDelete(dbPath);
            TryDelete(importDbPath);
        }
    }

    [Fact]
    public void VisualReaderViews_WireOledWarmDimAutoScrollPdfOutlineAndSmartOptions()
    {
        var rendering = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "ReaderPage.Rendering.cs"));
        var gestures = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "ReaderPage.Gestures.cs"));
        var readerXaml = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "ReaderPage.xaml"));
        var adaptivePdf = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "PdfAdaptiveReaderPage.cs"));

        Assert.Contains("OledWarmDimPaint", rendering);
        Assert.Contains("PageMarginCropper.ToPixelRect", rendering);
        Assert.Contains("vm.GetCurrentSpread()", rendering);

        Assert.Contains("AutoScrollPresets", gestures);
        Assert.Contains("PauseAutoScroll()", gestures);

        Assert.Contains("AutoScrollPill", readerXaml);
        Assert.Contains("OutlineTabButton", readerXaml);
        Assert.Contains("OutlineView", readerXaml);
        Assert.Contains("ToggleCoverSoloInDoublePageCommand", readerXaml);
        Assert.Contains("ToggleSmartCropMarginsCommand", readerXaml);

        Assert.Contains("_extractor.ExtractOutline", adaptivePdf);
        Assert.Contains("ChooseOutlineAsync", adaptivePdf);
    }

    private static byte[] EncodeSolidPng(int width, int height, SKColor color)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bmp)) canvas.Clear(color);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static async Task WriteTarEntryAsync(TarWriter writer, string name, byte[] bytes)
    {
        var entry = new UstarTarEntry(TarEntryType.RegularFile, name)
        {
            DataStream = new MemoryStream(bytes)
        };
        await writer.WriteEntryAsync(entry);
    }

    /// <summary>Construye un PDF válido mínimo de 3 páginas con /Outlines jerárquico (Prólogo, Capítulo 1 -> Sección 1.1).</summary>
    private static byte[] BuildMinimalPdfWithOutline()
    {
        var sb = new StringBuilder();
        var offsets = new List<int>();
        void WriteObj(int num, string body)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{num} 0 obj\n{body}\nendobj\n");
        }

        sb.Append("%PDF-1.4\n");
        WriteObj(1, "<< /Type /Catalog /Pages 2 0 R /Outlines 6 0 R >>");
        WriteObj(2, "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>");
        WriteObj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] >>");
        WriteObj(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] >>");
        WriteObj(5, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] >>");
        WriteObj(6, "<< /Type /Outlines /First 7 0 R /Last 8 0 R /Count 3 >>");
        WriteObj(7, "<< /Title (Pr\\363logo) /Parent 6 0 R /Next 8 0 R /Dest [3 0 R /Fit] >>");
        WriteObj(8, "<< /Title (Cap\\355tulo 1) /Parent 6 0 R /Prev 7 0 R /First 9 0 R /Last 9 0 R /Count 1 /Dest [4 0 R /Fit] >>");
        WriteObj(9, "<< /Title (Secci\\363n 1.1) /Parent 8 0 R /Dest [5 0 R /Fit] >>");

        var xrefOffset = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {offsets.Count + 1}\n");
        sb.Append("0000000000 65535 f \n");
        foreach (var off in offsets)
        {
            sb.Append($"{off:0000000000} 00000 n \n");
        }
        sb.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
        try { if (File.Exists(path + "-wal")) File.Delete(path + "-wal"); } catch { }
        try { if (File.Exists(path + "-shm")) File.Delete(path + "-shm"); } catch { }
    }
}
