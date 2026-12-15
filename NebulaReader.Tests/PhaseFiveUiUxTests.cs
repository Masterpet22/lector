using NebulaReader.Models;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public class PhaseFiveUiUxTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    [Fact]
    public void CacheStorageInspector_MeasuresAndSelectivelyClearsCoversStreamsAndOcr()
    {
        var root = Path.Combine(Path.GetTempPath(), $"nebula_cache_test_{Guid.NewGuid():N}");
        var extraTemp = Path.Combine(Path.GetTempPath(), $"nebula_extra_test_{Guid.NewGuid():N}");
        try
        {
            var coversDir = Path.Combine(root, CacheStorageInspector.CoversFolderName);
            var ocrDir = Path.Combine(root, CacheStorageInspector.PdfOcrFolderName);
            var streamDir = Path.Combine(root, CacheStorageInspector.StreamCacheFolderName);
            Directory.CreateDirectory(coversDir);
            Directory.CreateDirectory(ocrDir);
            Directory.CreateDirectory(streamDir);
            Directory.CreateDirectory(extraTemp);

            File.WriteAllBytes(Path.Combine(coversDir, "c1.jpg"), new byte[12_000]);
            File.WriteAllBytes(Path.Combine(ocrDir, "o1.json"), new byte[25_000]);
            File.WriteAllBytes(Path.Combine(streamDir, "s1.tmp"), new byte[8_000]);
            File.WriteAllBytes(Path.Combine(extraTemp, "solid.bin"), new byte[4_000]);

            var before = CacheStorageInspector.Measure(root, extraTemp);
            Assert.Equal(12_000, before.CoversBytes);
            Assert.Equal(25_000, before.OcrBytes);
            Assert.Equal(12_000, before.StreamCacheBytes);
            Assert.Equal(49_000, before.TotalBytes);
            Assert.True(before.HasOcrCache);
            Assert.Contains("Portadas:", before.FormatSummary());
            Assert.Contains("OCR:", before.FormatSummary());

            // Clearing standard caches keeps OCR intact.
            CacheStorageInspector.ClearDirectoryContents(coversDir);
            CacheStorageInspector.ClearDirectoryContents(streamDir);
            CacheStorageInspector.ClearDirectoryContents(extraTemp);

            var afterStandard = CacheStorageInspector.Measure(root, extraTemp);
            Assert.Equal(0, afterStandard.CoversBytes);
            Assert.Equal(0, afterStandard.StreamCacheBytes);
            Assert.Equal(25_000, afterStandard.OcrBytes);
            Assert.True(afterStandard.HasOcrCache);

            // Clearing OCR clears everything cleanly.
            CacheStorageInspector.ClearDirectoryContents(ocrDir);
            var afterAll = CacheStorageInspector.Measure(root, extraTemp);
            Assert.Equal(0, afterAll.TotalBytes);
            Assert.False(afterAll.HasOcrCache);
            Assert.Equal("0.0 MB", CacheStorageInspector.FormatSize(0));
            Assert.Equal("2.0 MB", CacheStorageInspector.FormatSize(2L * 1024 * 1024));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(extraTemp)) Directory.Delete(extraTemp, recursive: true);
        }
    }

    [Fact]
    public void DocumentSearchNavigator_StepsCyclicallyAcrossMatchesWithoutRescanning()
    {
        Assert.Equal(-1, DocumentSearchNavigator.StepIndex(0, 1, 0));
        Assert.Equal(0, DocumentSearchNavigator.StepIndex(-1, 1, 5));
        Assert.Equal(4, DocumentSearchNavigator.StepIndex(-1, -1, 5));
        Assert.Equal(3, DocumentSearchNavigator.StepIndex(2, 1, 5));
        Assert.Equal(0, DocumentSearchNavigator.StepIndex(4, 1, 5));
        Assert.Equal(4, DocumentSearchNavigator.StepIndex(0, -1, 5));
        Assert.Equal(0, DocumentSearchNavigator.StepIndex(0, 1, 1));
    }

    [Fact]
    public void LibraryDisplayItem_ComputesCoverProgressBarAndCompletedBadgeAccurately()
    {
        var unread = LibraryDisplayItem.FromSingleBook(new BookItem
        {
            Id = "b1", Title = "Uno", FilePath = "a.cbz", Format = BookFormat.Cbz, CurrentPage = 1, TotalPages = 20
        });
        Assert.False(unread.IsCompleted);
        Assert.True(unread.ShowCoverProgressBar);

        var notStarted = LibraryDisplayItem.FromSingleBook(new BookItem
        {
            Id = "b0", Title = "Cero", FilePath = "0.cbz", Format = BookFormat.Cbz, CurrentPage = 0, TotalPages = 20
        });
        Assert.False(notStarted.IsCompleted);
        Assert.False(notStarted.ShowCoverProgressBar);

        var finished = LibraryDisplayItem.FromSingleBook(new BookItem
        {
            Id = "b2", Title = "Fin", FilePath = "b.cbz", Format = BookFormat.Cbz, CurrentPage = 20, TotalPages = 20
        });
        Assert.True(finished.IsCompleted);
        Assert.False(finished.ShowCoverProgressBar);

        var group = LibraryDisplayItem.FromSeriesGroup("Saga", [unread.Book!, finished.Book!]);
        Assert.False(group.IsCompleted);
        Assert.False(group.ShowCoverProgressBar);
    }

    [Fact]
    public void PhaseFiveUiUxPolishIsPresentAcrossSettingsReaderManagementAndLibraryXaml()
    {
        var settingsXaml = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "SettingsPage.xaml"));
        Assert.Contains("x:Name=\"SettingsHeaderBar\"", settingsXaml);
        Assert.Contains("<ScrollView Grid.Row=\"1\">", settingsXaml);
        Assert.Contains("OnToggleMetronVisibilityClicked", settingsXaml);
        Assert.Contains("OnClearMetronClicked", settingsXaml);
        Assert.Contains("OnToggleComicVineVisibilityClicked", settingsXaml);
        Assert.Contains("OnToggleGoogleBooksVisibilityClicked", settingsXaml);
        Assert.Contains("CacheUsageSummary", settingsXaml);

        var readerXaml = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "ReaderPage.xaml"));
        Assert.Contains("x:Name=\"PdfDrawHudButton\"", readerXaml);
        Assert.DoesNotContain("Text=\"Lápiz\"", readerXaml);
        Assert.Contains("Text=\"Marcadores\"", readerXaml);
        Assert.Contains("Text=\"Miniaturas\"", readerXaml);
        Assert.Contains("IsBookmarkListVisible", readerXaml);
        Assert.Contains("<CollectionView.EmptyView>", readerXaml);

        var managementXaml = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "ManagementPage.xaml"));
        Assert.Contains("ToolTipProperties.Text=\"Detener el escaneo en curso\"", managementXaml);
        Assert.Contains("ToolTipProperties.Text=\"Volver a intentar la importación de los archivos con error\"", managementXaml);
        Assert.Contains("ToolTipProperties.Text=\"Abrir preferencias y ajustes de la aplicación\"", managementXaml);
        Assert.Contains("ToolTipProperties.Text=\"Alternar modo pantalla completa\"", managementXaml);

        var libraryXaml = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "LibraryPage.xaml"));
        Assert.DoesNotContain("Text=\"Continuar\"", libraryXaml);
        Assert.Contains("ShowCoverProgressBar", libraryXaml);
        Assert.Contains("IsCompleted", libraryXaml);
        Assert.Contains("Text=\"Leído\"", libraryXaml);
        Assert.Contains("Text=\"Añadir documentos\"", libraryXaml);
        Assert.Contains("MinimumWidthRequest=\"44\" MinimumHeightRequest=\"44\"", libraryXaml);
    }

    [Fact]
    public void OverlayHitButtonsNeverObscureLabelsOnHoverOrFocus()
    {
        var stylesXaml = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Resources", "Styles", "Styles.xaml"));
        Assert.Contains("x:Key=\"OverlayHitButton\"", stylesXaml);
        Assert.Contains("<VisualState x:Name=\"Pressed\">", stylesXaml);
        Assert.Contains("#26D884FF", stylesXaml);
        Assert.Contains("#3D7C3AED", stylesXaml);
        Assert.Contains("#22D884FF", stylesXaml);

        foreach (var file in new[] { "SettingsPage.xaml", "LibraryFilterBar.xaml", "LibraryPage.xaml" })
        {
            var xaml = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", file));
            Assert.DoesNotContain("BackgroundColor=\"Transparent\"", xaml);
            Assert.Contains("Style=\"{StaticResource OverlayHitButton}\"", xaml);
        }

        var dialogCs = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "NebulaDialog.cs"));
        Assert.Contains("NebulaTheme.ApplyOverlayHitStyle(hitButton)", dialogCs);
        Assert.Contains("contentGrid.Children.Add(hitButton)", dialogCs);
    }
}
