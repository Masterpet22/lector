using System.Text.Json;

namespace NebulaReader.Services;

public sealed record HighlightColorOption(
    string Key,
    string Label,
    byte R,
    byte G,
    byte B,
    byte PdfAlpha,
    string SwatchHex,
    string LightWebCss,
    string DarkWebCss);

/// <summary>Shared color palette and PDF line-box serialization for persistent text highlights.</summary>
public static class HighlightColors
{
    public const string DefaultKey = "yellow";
    public const int MaxPdfRectCount = 500;
    public const int MaxPdfRectsJsonLength = 32768;

    public static IReadOnlyList<HighlightColorOption> Palette { get; } =
    [
        new("yellow", "Amarillo", 255, 230, 82, 96, "#FFE048", "rgba(255,224,64,0.38)", "rgba(255,224,64,0.30)"),
        new("green", "Verde", 102, 224, 138, 92, "#5CE08C", "rgba(88,214,126,0.34)", "rgba(88,214,126,0.28)"),
        new("cyan", "Celeste", 92, 210, 245, 88, "#56CCF2", "rgba(74,198,242,0.32)", "rgba(74,198,242,0.28)"),
        new("pink", "Rosa", 255, 132, 186, 88, "#FF7AB8", "rgba(255,118,178,0.32)", "rgba(255,118,178,0.28)"),
        new("orange", "Naranja", 255, 178, 92, 92, "#FFA94D", "rgba(255,168,76,0.34)", "rgba(255,168,76,0.28)")
    ];

    public static bool IsValid(string? key) =>
        !string.IsNullOrWhiteSpace(key) &&
        Palette.Any(option => string.Equals(option.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Normalize(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return DefaultKey;
        var trimmed = key.Trim();
        foreach (var option in Palette)
        {
            if (string.Equals(option.Key, trimmed, StringComparison.OrdinalIgnoreCase))
                return option.Key;
        }
        return DefaultKey;
    }

    public static HighlightColorOption Get(string? key)
    {
        var normalized = Normalize(key);
        foreach (var option in Palette)
        {
            if (option.Key == normalized) return option;
        }
        return Palette[0];
    }

    public static string GetArgbHex(string? key)
    {
        var c = Get(key);
        return $"#{c.PdfAlpha:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    public static string GetWebCss(string? key, bool nightMode)
    {
        var c = Get(key);
        return nightMode ? c.DarkWebCss : c.LightWebCss;
    }

    public static string? SerializePdfRects(IReadOnlyList<PdfRectBox>? boxes)
    {
        if (boxes == null || boxes.Count == 0) return null;
        var valid = new List<double[]>(Math.Min(boxes.Count, MaxPdfRectCount));
        foreach (var box in boxes)
        {
            if (valid.Count >= MaxPdfRectCount) break;
            if (!double.IsFinite(box.Left) || !double.IsFinite(box.Bottom) ||
                !double.IsFinite(box.Right) || !double.IsFinite(box.Top) ||
                box.Right < box.Left || box.Top < box.Bottom)
                continue;
            valid.Add([
                Math.Round(box.Left, 2),
                Math.Round(box.Bottom, 2),
                Math.Round(box.Right, 2),
                Math.Round(box.Top, 2)
            ]);
        }
        return valid.Count == 0 ? null : JsonSerializer.Serialize(valid);
    }

    public static IReadOnlyList<PdfRectBox> DeserializePdfRects(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxPdfRectsJsonLength) return [];
        try
        {
            var raw = JsonSerializer.Deserialize<double[][]>(json);
            if (raw == null || raw.Length == 0 || raw.Length > MaxPdfRectCount) return [];
            var result = new List<PdfRectBox>(raw.Length);
            foreach (var coords in raw)
            {
                if (coords is not { Length: 4 }) return [];
                double l = coords[0], b = coords[1], r = coords[2], t = coords[3];
                if (!double.IsFinite(l) || !double.IsFinite(b) ||
                    !double.IsFinite(r) || !double.IsFinite(t) ||
                    r < l || t < b)
                    return [];
                result.Add(new PdfRectBox(l, b, r, t));
            }
            return result;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static bool IsValidPdfRectsJson(string? json)
    {
        if (string.IsNullOrEmpty(json)) return true;
        if (json.Length > MaxPdfRectsJsonLength) return false;
        return DeserializePdfRects(json).Count > 0;
    }
}
