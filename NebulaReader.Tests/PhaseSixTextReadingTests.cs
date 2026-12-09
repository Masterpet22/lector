using System.Text.Json;
using NebulaReader.Models;
using NebulaReader.Services;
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
