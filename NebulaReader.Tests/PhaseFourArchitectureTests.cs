using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace NebulaReader.Tests;

public class PhaseFourArchitectureTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    [Fact]
    public void NebulaThemeTokensMatchColorsXamlWithZeroDrift()
    {
        var colorsPath = Path.Combine(RepoRoot, "NebulaReader", "Resources", "Styles", "Colors.xaml");
        var themePath = Path.Combine(RepoRoot, "NebulaReader", "Views", "NebulaTheme.cs");

        var doc = XDocument.Load(colorsPath);
        XNamespace xNs = "http://schemas.microsoft.com/winfx/2009/xaml";
        var xamlColors = doc.Root!
            .Elements()
            .Where(e => e.Name.LocalName == "Color")
            .ToDictionary(
                e => e.Attribute(xNs + "Key")!.Value,
                e => e.Value.Trim(),
                StringComparer.Ordinal);

        var themeSource = File.ReadAllText(themePath);
        var matches = Regex.Matches(themeSource, "\\[\"(?<key>[^\"]+)\"\\]\\s*=\\s*\"(?<hex>#[0-9A-Fa-f]{6,8})\"");
        Assert.NotEmpty(matches);

        foreach (Match match in matches)
        {
            var key = match.Groups["key"].Value;
            var hex = match.Groups["hex"].Value;
            Assert.True(xamlColors.TryGetValue(key, out var xamlHex),
                $"NebulaTheme token '{key}' is missing from Colors.xaml.");
            Assert.Equal(xamlHex, hex, ignoreCase: true);
        }
    }

    [Fact]
    public void LibraryPageUsesUnifiedFilterBarAndHasNoInlineDialogOverlays()
    {
        var xamlPath = Path.Combine(RepoRoot, "NebulaReader", "Views", "LibraryPage.xaml");
        var xaml = File.ReadAllText(xamlPath);

        var filterBarCount = Regex.Matches(xaml, "<views:LibraryFilterBar\\b").Count;
        Assert.Equal(3, filterBarCount);

        Assert.DoesNotContain("x:Name=\"NebulaDialogOverlay\"", xaml);
        Assert.DoesNotContain("x:Name=\"TagPickerOverlay\"", xaml);
        Assert.True(File.Exists(Path.Combine(RepoRoot, "NebulaReader", "Views", "LibraryFilterBar.xaml")));
        Assert.True(File.Exists(Path.Combine(RepoRoot, "NebulaReader", "Views", "LibraryFilterBar.xaml.cs")));
    }

    [Fact]
    public void CodeBuiltViewsUseNebulaThemeInsteadOfScatteredHexLiterals()
    {
        string[] auditedViews =
        [
            "EpubReaderPage.cs",
            "PdfAdaptiveReaderPage.cs",
            "ReaderNotesPanel.cs",
            "DocumentSearchPanel.cs",
            "TextFontPicker.cs",
            "TextReaderChrome.cs",
            "NebulaDialog.cs",
            "LibraryPage.MetadataEditor.cs"
        ];

        foreach (var fileName in auditedViews)
        {
            var path = Path.Combine(RepoRoot, "NebulaReader", "Views", fileName);
            var content = File.ReadAllText(path);
            var hexCalls = Regex.Matches(content, "Color\\.FromArgb\\(\"#");
            Assert.True(hexCalls.Count == 0,
                $"{fileName} still contains {hexCalls.Count} hardcoded Color.FromArgb(\"#...\") literal(s).");
        }
    }

    [Fact]
    public void RefactoredMonolithicFilesAreSplitIntoCohesivePartials()
    {
        string[] expectedPartials =
        [
            Path.Combine("NebulaReader", "Views", "LibraryPage.xaml.cs"),
            Path.Combine("NebulaReader", "Views", "LibraryPage.Layout.cs"),
            Path.Combine("NebulaReader", "Views", "LibraryPage.Selection.cs"),
            Path.Combine("NebulaReader", "Views", "LibraryPage.OnlineMetadata.cs"),
            Path.Combine("NebulaReader", "Views", "LibraryPage.MetadataEditor.cs"),
            Path.Combine("NebulaReader", "Views", "ReaderPage.xaml.cs"),
            Path.Combine("NebulaReader", "Views", "ReaderPage.Rendering.cs"),
            Path.Combine("NebulaReader", "Views", "ReaderPage.Gestures.cs"),
            Path.Combine("NebulaReader", "ViewModels", "ReaderViewModel.cs"),
            Path.Combine("NebulaReader", "ViewModels", "ReaderViewModel.Preload.cs"),
            Path.Combine("NebulaReader", "ViewModels", "ReaderViewModel.Navigation.cs")
        ];

        foreach (var relativePath in expectedPartials)
        {
            var fullPath = Path.Combine(RepoRoot, relativePath);
            Assert.True(File.Exists(fullPath), $"Missing split partial: {relativePath}");
            var lineCount = File.ReadAllLines(fullPath).Length;
            Assert.True(lineCount < 800, $"{relativePath} has {lineCount} lines (expected < 800 after split).");
        }
    }
}
