using System.Collections.Concurrent;
using System.Globalization;
using NebulaReader.Models;

namespace NebulaReader.Services;

public sealed record TextFontOption(
    TextFontFamily Family,
    string DisplayName,
    string CssFamily,
    string? BundledFileName = null,
    string? MauiFontAlias = null);

/// <summary>Catalog and single-sample preview HTML generator for reader typography families.</summary>
public static class TextFontCatalog
{
    public const string SampleText = "El rápido zorro salta sobre el perro perezoso · 0123456789";

    private static readonly ConcurrentDictionary<TextFontFamily, string> EmbeddedFontFaceCache = new();
    private static Func<string, byte[]?>? _fontAssetLoader;

    /// <summary>
    /// Delegado opcional de plataforma para leer los bytes de una fuente empaquetada (sin conexión)
    /// e inyectar @font-face en los WebView de EPUB, PDF adaptable y vista previa.
    /// </summary>
    public static Func<string, byte[]?>? FontAssetLoader
    {
        get => _fontAssetLoader;
        set
        {
            _fontAssetLoader = value;
            EmbeddedFontFaceCache.Clear();
        }
    }

    public static IReadOnlyList<TextFontOption> Options { get; } =
    [
        new(TextFontFamily.Serif, "Serif", "Georgia,serif"),
        new(TextFontFamily.SansSerif, "Sans-serif", "Arial,Roboto,sans-serif"),
        new(TextFontFamily.Monospace, "Monospace", "Consolas,monospace"),
        new(TextFontFamily.Literata, "Literata", "'Literata',Georgia,serif", "Literata-Regular.ttf", "Literata"),
        new(TextFontFamily.Merriweather, "Merriweather", "'Merriweather',Georgia,serif", "Merriweather-Regular.ttf", "Merriweather"),
        new(TextFontFamily.OpenSans, "Open Sans", "'Open Sans',Arial,sans-serif", "OpenSans-Regular.ttf", "OpenSansRegular"),
        new(TextFontFamily.Inter, "Inter", "'Inter',Arial,sans-serif", "Inter-Regular.ttf", "Inter"),
        new(TextFontFamily.AtkinsonHyperlegible, "Atkinson Hyperlegible", "'Atkinson Hyperlegible',Arial,sans-serif", "AtkinsonHyperlegible-Regular.ttf", "AtkinsonHyperlegible"),
        new(TextFontFamily.OpenDyslexic, "OpenDyslexic", "'OpenDyslexic',Arial,sans-serif", "OpenDyslexic-Regular.otf", "OpenDyslexic"),
        new(TextFontFamily.JetBrainsMono, "JetBrains Mono", "'JetBrains Mono',Consolas,monospace", "JetBrainsMono-Regular.ttf", "JetBrainsMono")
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

    public static string GetUiFontFamily(TextFontFamily family, bool isWindows)
    {
        var option = Get(family);
        if (!string.IsNullOrWhiteSpace(option.MauiFontAlias))
            return option.MauiFontAlias;

        return isWindows
            ? family switch
            {
                TextFontFamily.SansSerif => "Arial",
                TextFontFamily.Monospace => "Consolas",
                _ => "Georgia"
            }
            : family switch
            {
                TextFontFamily.SansSerif => "sans-serif",
                TextFontFamily.Monospace => "monospace",
                _ => "serif"
            };
    }

    public static string GetUiFontFamily(TextFontFamily family) =>
        GetUiFontFamily(family, OperatingSystem.IsWindows());

    public static string GetEmbeddedFontFaceCss(TextFontFamily family)
    {
        var option = Get(family);
        if (string.IsNullOrWhiteSpace(option.BundledFileName) || _fontAssetLoader == null)
            return string.Empty;

        return EmbeddedFontFaceCache.GetOrAdd(option.Family, _ =>
        {
            try
            {
                var bytes = _fontAssetLoader?.Invoke(option.BundledFileName!);
                if (bytes == null || bytes.Length == 0)
                    return string.Empty;

                var isOtf = option.BundledFileName!.EndsWith(".otf", StringComparison.OrdinalIgnoreCase);
                var mime = isOtf ? "font/otf" : "font/ttf";
                var format = isOtf ? "opentype" : "truetype";
                var base64 = Convert.ToBase64String(bytes);
                return $"@font-face{{font-family:'{option.DisplayName}';src:url('data:{mime};base64,{base64}') format('{format}');font-weight:normal;font-style:normal;font-display:swap;}}";
            }
            catch
            {
                return string.Empty;
            }
        });
    }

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
        var fontFace = GetEmbeddedFontFaceCss(family);
        var cssFamily = GetCssFamily(family);
        var clamped = Math.Clamp(sizePx, 12, 42);
        return "<html><head><meta name='viewport' content='width=device-width,initial-scale=1'>" +
               $"<style>{fontFace}html,body{{margin:0;padding:0;background:#1C1830;color:#F5F3FF;overflow:hidden;}}" +
               $"body{{padding:10px 14px;line-height:1.4;font-family:{cssFamily};font-size:{clamped.ToString("0.#", CultureInfo.InvariantCulture)}px;}}</style>" +
               $"</head><body>{SampleText}</body></html>";
    }
}
