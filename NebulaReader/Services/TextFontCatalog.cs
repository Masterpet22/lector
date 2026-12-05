using System.Globalization;
using NebulaReader.Models;

namespace NebulaReader.Services;

public sealed record TextFontOption(
    TextFontFamily Family,
    string DisplayName,
    string CssFamily);

/// <summary>Catalog and single-sample preview HTML generator for reader typography families.</summary>
public static class TextFontCatalog
{
    public const string SampleText = "El rápido zorro salta sobre el perro perezoso · 0123456789";

    public static IReadOnlyList<TextFontOption> Options { get; } =
    [
        new(TextFontFamily.Serif, "Serif", "Georgia,serif"),
        new(TextFontFamily.SansSerif, "Sin serifas", "Arial,Roboto,sans-serif"),
        new(TextFontFamily.Monospace, "Monoespaciada", "Consolas,monospace")
    ];

    public static TextFontOption Get(TextFontFamily family)
    {
        foreach (var option in Options)
        {
            if (option.Family == family) return option;
        }
        return Options[0];
    }

    public static string GetDisplayName(TextFontFamily family) => Get(family).DisplayName;

    public static string GetCssFamily(TextFontFamily family) => Get(family).CssFamily;

    public static int IndexOf(TextFontFamily family)
    {
        for (var i = 0; i < Options.Count; i++)
        {
            if (Options[i].Family == family) return i;
        }
        return 0;
    }

    public static TextFontFamily FamilyAt(int index) =>
        (uint)index < (uint)Options.Count ? Options[index].Family : TextFontFamily.Serif;

    public static string BuildPreviewHtml(TextFontFamily family, double sizePx = 22)
    {
        var cssFamily = GetCssFamily(family);
        var clamped = Math.Clamp(sizePx, 12, 42);
        return "<html><head><meta name='viewport' content='width=device-width,initial-scale=1'>" +
               "<style>html,body{margin:0;padding:0;background:#161224;color:#F5F3FF;overflow:hidden;}" +
               $"body{{padding:10px 14px;line-height:1.4;font-family:{cssFamily};font-size:{clamped.ToString("0.#", CultureInfo.InvariantCulture)}px;}}</style>" +
               $"</head><body>{SampleText}</body></html>";
    }
}
