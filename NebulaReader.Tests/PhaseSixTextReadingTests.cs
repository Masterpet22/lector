using System.Text.Json;
using NebulaReader.Models;
using NebulaReader.Services;
using SkiaSharp;
using Xunit;

namespace NebulaReader.Tests;

public class PhaseSixTextReadingTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    [Fact]
    public void ReadingTextStyle_SupportsLightDarkSepiaAndLegacyNightModeFallback()
    {
        var lightPrefs = new BookReaderPreferences { TextTheme = TextReaderTheme.Light, TextNightMode = false };
        Assert.Equal(TextReaderTheme.Light, lightPrefs.GetEffectiveTextTheme());
        Assert.Equal("#ffffff", ReadingTextStyle.GetCanvasColorHex(lightPrefs));
        var lightCss = ReadingTextStyle.BuildThemeAndTypeCss(lightPrefs);
        Assert.Contains("background-color:#ffffff", lightCss);
        Assert.Contains("color:#181621", lightCss);

        // Legacy saved preferences with TextNightMode = true and default TextTheme = Light resolve to Dark.
        var legacyDark = new BookReaderPreferences { TextTheme = TextReaderTheme.Light, TextNightMode = true };
        Assert.Equal(TextReaderTheme.Dark, legacyDark.GetEffectiveTextTheme());
        Assert.Equal("#121018", ReadingTextStyle.GetCanvasColorHex(legacyDark));
        var darkCss = ReadingTextStyle.BuildThemeAndTypeCss(legacyDark);
        Assert.Contains("background-color:#121018", darkCss);
        Assert.Contains("color:#eae5f1", darkCss);

        // Explicit Sepia theme keeps high-contrast warm palette and clears legacy TextNightMode via SetTextTheme.
        var sepiaPrefs = new BookReaderPreferences();
        sepiaPrefs.SetTextTheme(TextReaderTheme.Sepia);
        Assert.Equal(TextReaderTheme.Sepia, sepiaPrefs.GetEffectiveTextTheme());
        Assert.False(sepiaPrefs.TextNightMode);
        Assert.Equal("#f4ecd8", ReadingTextStyle.GetCanvasColorHex(sepiaPrefs));
        Assert.Equal("#3b2c1d", ReadingTextStyle.GetTextColorHex(TextReaderTheme.Sepia));
        var sepiaCss = ReadingTextStyle.BuildThemeAndTypeCss(sepiaPrefs);
        Assert.Contains("background-color:#f4ecd8 !important;", sepiaCss);
        Assert.Contains("color:#3b2c1d !important;", sepiaCss);
        Assert.Contains("color:#8a4b14 !important;", sepiaCss);
        Assert.DoesNotContain("img{", sepiaCss);
        Assert.DoesNotContain("svg{", sepiaCss);
    }

    [Fact]
    public void ReadingTextStyle_AppliesLineSpacingAndHorizontalMarginsAndRespectsFixedLayout()
    {
        var compactNarrow = new BookReaderPreferences
        {
            TextLineSpacing = TextLineSpacing.Compact,
            TextHorizontalMargins = TextHorizontalMargins.Narrow,
            TextFontFamily = TextFontFamily.Literata
        };
        var cssCompact = ReadingTextStyle.BuildThemeAndTypeCss(compactNarrow);
        Assert.Contains("line-height:1.4 !important;", cssCompact);
        Assert.Contains("max-width:60rem !important;", cssCompact);
        Assert.Contains("padding-left:0.7rem !important;padding-right:0.7rem !important;", cssCompact);

        var spaciousWide = new BookReaderPreferences
        {
            TextLineSpacing = TextLineSpacing.Spacious,
            TextHorizontalMargins = TextHorizontalMargins.Wide
        };
        var cssSpacious = ReadingTextStyle.BuildThemeAndTypeCss(spaciousWide);
        Assert.Contains("line-height:1.95 !important;", cssSpacious);
        Assert.Contains("max-width:38rem !important;", cssSpacious);
        Assert.Contains("padding-left:2.2rem !important;padding-right:2.2rem !important;", cssSpacious);

        // Fixed-layout pages must not inject reflow line-height/margin overrides.
        var fixedCss = ReadingTextStyle.BuildCss(spaciousWide, fixedLayout: true);
        Assert.DoesNotContain("line-height:", fixedCss);
        Assert.DoesNotContain("max-width:", fixedCss);
        Assert.DoesNotContain("@font-face", fixedCss);
    }

    [Fact]
    public void EpubBookmarkFormatter_FormatsPercentAndExcerptWithoutRawOffsets()
    {
        const string chapterText =
            "   En un lugar de la Mancha, de cuyo nombre no quiero acordarme, no ha mucho tiempo que vivía un hidalgo.   ";
        var label = EpubBookmarkFormatter.FormatLabel("Capítulo 1", 0.426, 3, chapterText);

        Assert.Contains("Capítulo 1 · 43% · «", label);
        Assert.Contains("En un lugar de la Mancha", label);
        Assert.DoesNotContain("· 3", label);
        Assert.True(label.Length <= 80);

        // Empty text gracefully shows title and percentage only.
        var emptyLabel = EpubBookmarkFormatter.FormatLabel(null, 1.4, 999, "   ");
        Assert.Equal("Capítulo · 100%", emptyLabel);
    }

    [Fact]
    public void EpubBookmarkFormatter_FilterTocHandlesMoreThan100ChaptersWithoutTruncation()
    {
        var items = Enumerable.Range(1, 240)
            .Select(i => new EpubNavigationItem($"Capítulo {i}: Crónica {i}", $"ch{i}.xhtml", null))
            .ToArray();

        var all = EpubBookmarkFormatter.FilterToc(items, null);
        Assert.Equal(240, all.Count);
        Assert.Equal(239, all[^1].Index);
        Assert.Equal("Capítulo 240: Crónica 240", all[^1].Item.Title);

        var filtered = EpubBookmarkFormatter.FilterToc(items, "crónica 205");
        Assert.Single(filtered);
        Assert.Equal(204, filtered[0].Index);

        var byNumber = EpubBookmarkFormatter.FilterToc(items, "199");
        Assert.Single(byNumber);
        Assert.Equal(198, byNumber[0].Index);
    }

    [Fact]
    public async Task LibraryDatabaseAndBackup_RoundTripEditorialTypographyPreferences()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"nebula_p6_db_{Guid.NewGuid():N}.db3");
        var importDbPath = Path.Combine(Path.GetTempPath(), $"nebula_p6_import_{Guid.NewGuid():N}.db3");
        try
        {
            var db = new LibraryDatabase(dbPath);
            var settings = new InMemorySettings
            {
                DefaultTextTheme = TextReaderTheme.Sepia,
                DefaultTextLineSpacing = TextLineSpacing.Spacious,
                DefaultTextHorizontalMargins = TextHorizontalMargins.Wide
            };

            var book = new BookItem
            {
                Id = "epub-1",
                Title = "Novela de prueba",
                FilePath = "novela.epub",
                Format = BookFormat.Epub,
                TotalPages = 12,
                CurrentPage = 3
            };
            await db.SaveBookAsync(book);

            var bookPrefs = new BookReaderPreferences
            {
                BookId = book.Id,
                TextTheme = TextReaderTheme.Sepia,
                TextNightMode = false,
                TextLineSpacing = TextLineSpacing.Compact,
                TextHorizontalMargins = TextHorizontalMargins.Narrow,
                TextFontFamily = TextFontFamily.Merriweather,
                TextFontPercent = 120
            };
            await db.SaveReaderPreferencesAsync(bookPrefs);

            var loaded = await db.GetReaderPreferencesAsync(book.Id);
            Assert.NotNull(loaded);
            Assert.Equal(TextReaderTheme.Sepia, loaded.TextTheme);
            Assert.Equal(TextLineSpacing.Compact, loaded.TextLineSpacing);
            Assert.Equal(TextHorizontalMargins.Narrow, loaded.TextHorizontalMargins);

            // Backup export + import preserves both global and per-book editorial settings.
            var backupService = new LibraryBackupService(db, settings);
            using var exportedStream = new MemoryStream();
            await backupService.ExportAsync(exportedStream);
            exportedStream.Position = 0;

            var targetDb = new LibraryDatabase(importDbPath);
            var targetSettings = new InMemorySettings();
            var targetBackup = new LibraryBackupService(targetDb, targetSettings);
            await targetBackup.ImportAsync(exportedStream);

            Assert.Equal(TextReaderTheme.Sepia, targetSettings.DefaultTextTheme);
            Assert.Equal(TextLineSpacing.Spacious, targetSettings.DefaultTextLineSpacing);
            Assert.Equal(TextHorizontalMargins.Wide, targetSettings.DefaultTextHorizontalMargins);

            var importedPrefs = await targetDb.GetReaderPreferencesAsync(book.Id);
            Assert.NotNull(importedPrefs);
            Assert.Equal(TextReaderTheme.Sepia, importedPrefs.TextTheme);
            Assert.Equal(TextLineSpacing.Compact, importedPrefs.TextLineSpacing);
            Assert.Equal(TextHorizontalMargins.Narrow, importedPrefs.TextHorizontalMargins);

            // Backwards compatibility: older backup JSON without the 3 new nullable fields imports cleanly.
            var legacyBackup = new LibraryBackup
            {
                Schema = LibraryBackup.CurrentSchema,
                Version = LibraryBackup.CurrentVersion,
                GlobalPreferences = new BackupGlobalPreferences
                {
                    LayoutMode = ReaderLayoutMode.SinglePage,
                    PageFitMode = PageFitMode.FitPage,
                    VisualFilter = ReaderVisualFilter.NightInvert,
                    DefaultTextFontFamily = TextFontFamily.OpenSans,
                    DefaultTextFontPercent = 110
                },
                Books = []
            };
            using var legacyStream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(legacyBackup,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            var legacySettings = new InMemorySettings
            {
                DefaultTextTheme = TextReaderTheme.Dark,
                DefaultTextLineSpacing = TextLineSpacing.Compact,
                DefaultTextHorizontalMargins = TextHorizontalMargins.Wide
            };
            var legacyService = new LibraryBackupService(targetDb, legacySettings);
            await legacyService.ImportAsync(legacyStream);
            Assert.Equal(TextFontFamily.OpenSans, legacySettings.DefaultTextFontFamily);
            Assert.Equal(110, legacySettings.DefaultTextFontPercent);
            // Null fields in legacy backup leave existing editorial preferences untouched.
            Assert.Equal(TextReaderTheme.Dark, legacySettings.DefaultTextTheme);
            Assert.Equal(TextLineSpacing.Compact, legacySettings.DefaultTextLineSpacing);
            Assert.Equal(TextHorizontalMargins.Wide, legacySettings.DefaultTextHorizontalMargins);
        }
        finally
        {
            TryDelete(dbPath);
            TryDelete(importDbPath);
        }
    }

    [Fact]
    public void TextReaders_WireImmersiveModeKeyboardShortcutsBookmarkDeletionAndFullToc()
    {
        var epubSource = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "EpubReaderPage.cs"));
        var pdfAdaptiveSource = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "PdfAdaptiveReaderPage.cs"));
        var notesPanelSource = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "ReaderNotesPanel.cs"));
        var textInteractionSource = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "TextWebInteraction.cs"));

        // EPUB TOC must no longer silently truncate at 100 chapters.
        Assert.DoesNotContain(".Take(100)", epubSource);
        Assert.Contains("EpubBookmarkFormatter.FilterToc", epubSource);
        Assert.Contains("EpubBookmarkFormatter.FormatLabel", epubSource);

        // Both text readers support immersive chrome toggle via center tap and Windows keyboard shortcuts.
        Assert.Contains("ImmersiveToggleUrl", textInteractionSource);
        Assert.Contains("InstallImmersiveTapHandlerAsync", textInteractionSource);

        foreach (var source in new[] { epubSource, pdfAdaptiveSource })
        {
            Assert.Contains("InstallImmersiveTapHandlerAsync", source);
            Assert.Contains("ImmersiveToggleUrl", source);
            Assert.Contains("VirtualKey.F11", source);
            Assert.Contains("VirtualKey.PageUp", source);
            Assert.Contains("VirtualKey.PageDown", source);
            Assert.Contains("VirtualKey.Escape", source);
            Assert.Contains("deleteBookmark:", source);
        }

        // ReaderNotesPanel exposes bookmark deletion alongside highlights, notes and drawings.
        Assert.Contains("Func<ReaderNoteBookmark, Task>? deleteBookmark", notesPanelSource);
        Assert.Contains("¿Eliminar este marcador?", notesPanelSource);
    }

    [Fact]
    public void DarkPageColorMatrix_MatchesAdaptiveDarkThemeAndPreservesHue()
    {
        var matrix = ReadingTextStyle.BuildDarkPageColorMatrix();
        Assert.Equal(20, matrix.Length);

        SKColor ApplyFilter(SKColor input)
        {
            using var src = new SKBitmap(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul);
            src.SetPixel(0, 0, input);
            using var dst = new SKBitmap(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(dst);
            using var paint = new SKPaint { ColorFilter = SKColorFilter.CreateColorMatrix(matrix) };
            using var img = SKImage.FromBitmap(src);
            canvas.DrawImage(img, 0, 0, SKSamplingOptions.Default, paint);
            return dst.GetPixel(0, 0);
        }

        // White paper (#FFFFFF) -> exact adaptive dark canvas (#121018)
        var mappedWhite = ApplyFilter(SKColors.White);
        Assert.InRange(Math.Abs(mappedWhite.Red - ReadingTextStyle.DarkCanvasR), 0, 1);
        Assert.InRange(Math.Abs(mappedWhite.Green - ReadingTextStyle.DarkCanvasG), 0, 1);
        Assert.InRange(Math.Abs(mappedWhite.Blue - ReadingTextStyle.DarkCanvasB), 0, 1);

        // Black ink (#000000) -> exact adaptive dark text (#EAE5F1)
        var mappedBlack = ApplyFilter(SKColors.Black);
        Assert.InRange(Math.Abs(mappedBlack.Red - ReadingTextStyle.DarkTextR), 0, 1);
        Assert.InRange(Math.Abs(mappedBlack.Green - ReadingTextStyle.DarkTextG), 0, 1);
        Assert.InRange(Math.Abs(mappedBlack.Blue - ReadingTextStyle.DarkTextB), 0, 1);

        // Hues stay intact instead of flipping to complementary colors
        var mappedRed = ApplyFilter(new SKColor(220, 40, 40));
        Assert.True(mappedRed.Red > mappedRed.Green && mappedRed.Red > mappedRed.Blue,
            $"Expected red-dominant output, got {mappedRed}");
        var mappedBlue = ApplyFilter(new SKColor(30, 60, 210));
        Assert.True(mappedBlue.Blue > mappedBlue.Red && mappedBlue.Blue > mappedBlue.Green,
            $"Expected blue-dominant output, got {mappedBlue}");
        var mappedGreen = ApplyFilter(new SKColor(30, 180, 40));
        Assert.True(mappedGreen.Green > mappedGreen.Red && mappedGreen.Green > mappedGreen.Blue,
            $"Expected green-dominant output, got {mappedGreen}");

        // ReaderPage.Rendering.cs applies the shared dark matrix to original PDF pages and uses #121018 canvas
        var rendering = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "ReaderPage.Rendering.cs"));
        Assert.Contains("ReadingTextStyle.BuildDarkPageColorMatrix()", rendering);
        Assert.Contains("ReaderVisualFilter.NightInvert => NightInvertPaint", rendering);
        Assert.Contains("ReadingTextStyle.DarkCanvasR", rendering);
    }

    [Fact]
    public async Task PreserveImagesInFilter_ExtractsPdfImageRegionsMapsCropAndPersistsInDbAndBackup()
    {
        // 1. Real PDF fixture image region extraction without decoding image bytes
        using var pdfStream = typeof(PhaseSixTextReadingTests).Assembly
            .GetManifestResourceStream("NebulaReader.Tests.Fixtures.mixed_and_scanned.pdf");
        Assert.NotNull(pdfStream);
        using (var extractor = PdfTextExtractor.Open(pdfStream!))
        {
            var foundAnyRegion = false;
            for (var p = 1; p <= extractor.PageCount; p++)
            {
                var regions = extractor.ExtractNormalizedImageBounds(p);
                foreach (var rect in regions)
                {
                    foundAnyRegion = true;
                    Assert.InRange(rect.Left, 0f, 1f);
                    Assert.InRange(rect.Top, 0f, 1f);
                    Assert.InRange(rect.Right, rect.Left, 1f);
                    Assert.InRange(rect.Bottom, rect.Top, 1f);
                }
            }
            Assert.True(foundAnyRegion, "Expected at least one embedded image region in mixed_and_scanned.pdf");
        }

        // 2. Coordinate mapping without crop and with Smart Crop clipping
        var norm = new SKRect(0.1f, 0.2f, 0.6f, 0.7f);
        var fullDest = new SKRect(100f, 50f, 600f, 1050f);
        Assert.True(PdfImageRegionCache.TryMapImageRegion(norm, 1000, 2000, null, fullDest, out var src, out var dst));
        Assert.Equal(new SKRect(100f, 400f, 600f, 1400f), src);
        Assert.Equal(new SKRect(150f, 250f, 400f, 750f), dst);

        var crop = new SKRect(200f, 500f, 500f, 1200f);
        Assert.True(PdfImageRegionCache.TryMapImageRegion(norm, 1000, 2000, crop, fullDest, out var croppedSrc, out var croppedDst));
        Assert.Equal(new SKRect(200f, 500f, 500f, 1200f), croppedSrc);
        Assert.Equal(new SKRect(200f, 300f, 350f, 650f), croppedDst);

        // 3. SQLite + Backup persistence (global & per-book)
        var dbPath = Path.Combine(Path.GetTempPath(), $"nebula_preserve_img_{Guid.NewGuid():N}.db3");
        var importDbPath = Path.Combine(Path.GetTempPath(), $"nebula_preserve_img_imp_{Guid.NewGuid():N}.db3");
        try
        {
            var db = new LibraryDatabase(dbPath);
            var book = new BookItem { Id = "pdf-img", Title = "Illustrated PDF", FilePath = "illustrated.pdf", Format = BookFormat.Pdf, TotalPages = 5 };
            await db.SaveBookAsync(book);
            await db.SaveReaderPreferencesAsync(new BookReaderPreferences
            {
                BookId = book.Id,
                VisualFilter = ReaderVisualFilter.NightInvert,
                PreserveImagesInFilter = true
            });

            var loaded = await db.GetReaderPreferencesAsync(book.Id);
            Assert.NotNull(loaded);
            Assert.True(loaded!.PreserveImagesInFilter);

            var sourceSettings = new InMemorySettings
            {
                VisualFilter = ReaderVisualFilter.NightInvert,
                PreserveImagesInFilter = true
            };
            using var backupStream = new MemoryStream();
            await new LibraryBackupService(db, sourceSettings).ExportAsync(backupStream);
            backupStream.Position = 0;

            var targetDb = new LibraryDatabase(importDbPath);
            var targetSettings = new InMemorySettings();
            await new LibraryBackupService(targetDb, targetSettings).ImportAsync(backupStream);

            Assert.True(targetSettings.PreserveImagesInFilter);
            var restoredPrefs = await targetDb.GetReaderPreferencesAsync(book.Id);
            Assert.NotNull(restoredPrefs);
            Assert.True(restoredPrefs!.PreserveImagesInFilter);
        }
        finally
        {
            TryDelete(dbPath);
            TryDelete(importDbPath);
        }

        // 4. UI & rendering wiring
        var settingsXaml = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "SettingsPage.xaml"));
        var readerXaml = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "ReaderPage.xaml"));
        var renderingSrc = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "ReaderPage.Rendering.cs"));
        Assert.Contains("PreserveImagesInFilter", settingsXaml);
        Assert.Contains("TogglePreserveImagesInFilterCommand", readerXaml);
        Assert.Contains("DrawPreservedPdfImages", renderingSrc);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
        try { if (File.Exists(path + "-wal")) File.Delete(path + "-wal"); } catch { }
        try { if (File.Exists(path + "-shm")) File.Delete(path + "-shm"); } catch { }
    }

    private sealed class InMemorySettings : IReaderSettingsService
    {
        public event EventHandler? SettingsChanged { add { } remove { } }
        public bool NightReadingModeEnabled { get; set; }
        public ReaderVisualFilter VisualFilter { get; set; } = ReaderVisualFilter.None;
        public bool PreserveImagesInFilter { get; set; }
        public bool RightToLeftMangaMode { get; set; }
        public bool ContinuousVerticalScroll { get; set; }
        public bool DoublePageSpreadEnabled { get; set; }
        public bool VolumeButtonNavigationEnabled { get; set; }
        public ReaderLayoutMode LayoutMode { get; set; } = ReaderLayoutMode.SinglePage;
        public PageFitMode PageFitMode { get; set; } = PageFitMode.FitPage;
        public TextFontFamily DefaultTextFontFamily { get; set; } = TextFontFamily.Serif;
        public int DefaultTextFontPercent { get; set; } = 100;
        public TextReaderTheme DefaultTextTheme { get; set; } = TextReaderTheme.Light;
        public TextLineSpacing DefaultTextLineSpacing { get; set; } = TextLineSpacing.Comfortable;
        public TextHorizontalMargins DefaultTextHorizontalMargins { get; set; } = TextHorizontalMargins.Normal;
    }
}
