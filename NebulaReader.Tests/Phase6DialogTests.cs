using System.Xml.Linq;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public sealed class Phase6DialogTests
{
    [Fact]
    public void OcrLanguageCatalog_CoversAutoSpanishAndEnglish_WithNormalization()
    {
        Assert.Equal(["auto", "es", "en"], OcrLanguageCatalog.Options.Select(o => o.Code).ToArray());
        Assert.All(OcrLanguageCatalog.Options, option =>
        {
            Assert.False(string.IsNullOrWhiteSpace(option.Label));
            Assert.False(string.IsNullOrWhiteSpace(option.Description));
        });

        Assert.Equal("auto", OcrLanguageCatalog.Normalize(null));
        Assert.Equal("auto", OcrLanguageCatalog.Normalize(""));
        Assert.Equal("auto", OcrLanguageCatalog.Normalize("fr"));
        Assert.Equal("es", OcrLanguageCatalog.Normalize(" ES "));
        Assert.Equal("en", OcrLanguageCatalog.Normalize("En"));
        Assert.Equal("Español", OcrLanguageCatalog.GetLabel("es"));
        Assert.Equal("Automático", OcrLanguageCatalog.GetLabel("desconocido"));
    }

    [Fact]
    public void ModalDismissCoordinator_DismissesInLifoOrder_AndNeverLeavesHungState()
    {
        var coordinator = new ModalDismissCoordinator();
        var dismissed = new List<string>();

        Assert.False(coordinator.HasActive);
        Assert.False(coordinator.TryDismissTop());

        using var first = coordinator.Push(() => dismissed.Add("first"));
        var second = coordinator.Push(() => dismissed.Add("second"));
        Assert.True(coordinator.HasActive);

        // Cancelar el superior primero (LIFO)
        Assert.True(coordinator.TryDismissTop());
        Assert.Equal(["second"], dismissed);
        Assert.True(coordinator.HasActive);

        // Dispose repetido del ya cerrado no afecta al diálogo inferior
        second.Dispose();
        second.Dispose();
        Assert.True(coordinator.HasActive);

        // Al cerrar el primero, no quedan diálogos activos
        Assert.True(coordinator.TryDismissTop());
        Assert.Equal(["second", "first"], dismissed);
        Assert.False(coordinator.HasActive);
        Assert.False(coordinator.TryDismissTop());
    }

    [Fact]
    public void PlatformNativeThemeResources_DeclareDarkThemeAndNebulaAccent()
    {
        var root = FindRepositoryRoot();

        var androidStylesPath = Path.Combine(root, "NebulaReader", "Platforms", "Android", "Resources", "values", "styles.xml");
        var androidColorsPath = Path.Combine(root, "NebulaReader", "Platforms", "Android", "Resources", "values", "colors.xml");
        var windowsAppPath = Path.Combine(root, "NebulaReader", "Platforms", "Windows", "App.xaml");

        Assert.True(File.Exists(androidStylesPath), "Falta Platforms/Android/Resources/values/styles.xml");
        Assert.True(File.Exists(androidColorsPath), "Falta Platforms/Android/Resources/values/colors.xml");
        Assert.True(File.Exists(windowsAppPath), "Falta Platforms/Windows/App.xaml");

        var androidStyles = XDocument.Load(androidStylesPath);
        var styleNames = androidStyles.Descendants("style").Select(e => e.Attribute("name")?.Value).ToArray();
        Assert.Contains("MauiAlertDialogTheme", styleNames);
        Assert.Contains("Maui.MainTheme", styleNames);

        var androidColors = XDocument.Load(androidColorsPath);
        var colorMap = androidColors.Descendants("color")
            .ToDictionary(e => e.Attribute("name")!.Value, e => e.Value, StringComparer.Ordinal);
        Assert.Equal("#B026FF", colorMap["colorPrimary"]);
        Assert.Equal("#D884FF", colorMap["colorAccent"]);
        Assert.Equal("#12101E", colorMap["nebulaSurface1"]);

        var windowsApp = XDocument.Load(windowsAppPath);
        Assert.Equal("Dark", windowsApp.Root?.Attribute("RequestedTheme")?.Value);
        var windowsText = File.ReadAllText(windowsAppPath);
        Assert.Contains("SystemAccentColor", windowsText);
        Assert.Contains("ComboBoxDropDownBackground", windowsText);
        Assert.Contains("ContentDialogBackground", windowsText);
        Assert.Contains("FocusVisualPrimaryBrush", windowsText);
    }

    [Fact]
    public void AppViewsAndServices_DoNotCallUnstyledNativeDisplayDialogsDirectly()
    {
        var root = FindRepositoryRoot();
        var nebulaDir = Path.Combine(root, "NebulaReader");
        var allowedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(nebulaDir, "Views", "NebulaDialog.cs"),
            Path.Combine(nebulaDir, "Views", "LibraryPage.xaml.cs")
        };

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(nebulaDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                allowedFiles.Contains(file))
                continue;

            var content = File.ReadAllText(file);
            if (content.Contains("DisplayAlertAsync(", StringComparison.Ordinal) ||
                content.Contains("DisplayActionSheetAsync(", StringComparison.Ordinal) ||
                content.Contains("DisplayPromptAsync(", StringComparison.Ordinal))
            {
                violations.Add(Path.GetRelativePath(root, file));
            }
        }

        Assert.Empty(violations);
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NebulaReader", "NebulaReader.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
