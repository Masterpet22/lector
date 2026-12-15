using System.Globalization;
using NebulaReader.Models;

namespace NebulaReader.Services;

/// <summary>Styles only HTML text and the reader canvas; image and SVG pixels stay unchanged.</summary>
public static class ReadingTextStyle
{
    public const byte DarkCanvasR = 0x12;
    public const byte DarkCanvasG = 0x10;
    public const byte DarkCanvasB = 0x18;

    public const byte DarkTextR = 0xEA;
    public const byte DarkTextG = 0xE5;
    public const byte DarkTextB = 0xF1;

    /// <summary>
    /// Matriz de color 4x5 (SkiaSharp) que aplica el mismo tema oscuro del lector de texto adaptado
    /// (#121018 fondo / #EAE5F1 texto) a páginas renderizadas (PDF original, cómic y manga),
    /// invirtiendo la luminosidad mientras preserva el matiz de los colores.
    /// </summary>
    public static float[] BuildDarkPageColorMatrix()
    {
        const float bgR = DarkCanvasR / 255f;
        const float bgG = DarkCanvasG / 255f;
        const float bgB = DarkCanvasB / 255f;
        const float txtR = DarkTextR / 255f;
        const float txtG = DarkTextG / 255f;
        const float txtB = DarkTextB / 255f;

        const float spanR = txtR - bgR;
        const float spanG = txtG - bgG;
        const float spanB = txtB - bgB;

        const float diag = 1f / 3f;
        const float offDiag = -2f / 3f;

        return
        [
            spanR * diag,    spanR * offDiag, spanR * offDiag, 0f, txtR,
            spanG * offDiag, spanG * diag,    spanG * offDiag, 0f, txtG,
            spanB * offDiag, spanB * offDiag, spanB * diag,    0f, txtB,
            0f,              0f,              0f,              1f, 0f
        ];
    }

    public static string GetThemeLabel(TextReaderTheme theme) => theme switch
    {
        TextReaderTheme.Dark => "Oscuro",
        TextReaderTheme.Sepia => "Sepia",
        _ => "Claro"
    };

    public static string GetLineSpacingLabel(TextLineSpacing spacing) => spacing switch
    {
        TextLineSpacing.Compact => "Compacto",
        TextLineSpacing.Spacious => "Amplio",
        _ => "Cómodo"
    };

    public static string GetMarginsLabel(TextHorizontalMargins margins) => margins switch
    {
        TextHorizontalMargins.Narrow => "Estrecho",
        TextHorizontalMargins.Wide => "Amplio",
        _ => "Normal"
    };

    public static double GetLineHeightValue(TextLineSpacing spacing) => spacing switch
    {
        TextLineSpacing.Compact => 1.4,
        TextLineSpacing.Spacious => 1.95,
        _ => 1.65
    };

    public static (string MaxWidthRem, string HorizontalPaddingRem) GetMarginMetrics(TextHorizontalMargins margins) => margins switch
    {
        TextHorizontalMargins.Narrow => ("60rem", "0.7rem"),
        TextHorizontalMargins.Wide => ("38rem", "2.2rem"),
        _ => ("50rem", "1.4rem")
    };

    public static string GetCanvasColorHex(BookReaderPreferences preferences) =>
        GetCanvasColorHex(preferences.GetEffectiveTextTheme());

    public static string GetCanvasColorHex(TextReaderTheme theme) => theme switch
    {
        TextReaderTheme.Dark => "#121018",
        TextReaderTheme.Sepia => "#f4ecd8",
        _ => "#ffffff"
    };

    public static string GetTextColorHex(TextReaderTheme theme) => theme switch
    {
        TextReaderTheme.Dark => "#eae5f1",
        TextReaderTheme.Sepia => "#3b2c1d",
        _ => "#181621"
    };

    /// <summary>Builds only the embedded @font-face CSS block so it can live in its own &lt;style id="nebula-font-face"&gt; tag.</summary>
    public static string BuildFontFaceCss(BookReaderPreferences preferences, bool fixedLayout = false) =>
        fixedLayout ? "" : TextFontCatalog.GetEmbeddedFontFaceCss(preferences.TextFontFamily);

    /// <summary>Builds lightweight theme, font-family, size, line-height and margin CSS without re-serializing @font-face base64 payloads.</summary>
    public static string BuildThemeAndTypeCss(BookReaderPreferences preferences, bool fixedLayout = false)
    {
        var theme = preferences.GetEffectiveTextTheme();
        var family = TextFontCatalog.GetCssFamily(preferences.TextFontFamily);
        var percent = Math.Clamp(preferences.TextFontPercent, 70, 200);

        var canvas = !fixedLayout
            ? theme switch
            {
                TextReaderTheme.Dark => "html{background-color:#121018 !important;}",
                TextReaderTheme.Sepia => "html{background-color:#f4ecd8 !important;}",
                _ => "html{background-color:#ffffff !important;}"
            }
            : "";

        var text = theme switch
        {
            TextReaderTheme.Dark => "body,p,div,span,li,blockquote,h1,h2,h3,h4,h5,h6,td,th{color:#eae5f1 !important;}",
            TextReaderTheme.Sepia => "body,p,div,span,li,blockquote,h1,h2,h3,h4,h5,h6,td,th{color:#3b2c1d !important;}",
            _ => "body{color:#181621;}"
        };
        if (theme != TextReaderTheme.Light && !fixedLayout)
            text += "body,p,div,span,li,blockquote,h1,h2,h3,h4,h5,h6,td,th{background-color:transparent !important;}";

        var fontSize = (percent * 1.1 / 100).ToString("0.###", CultureInfo.InvariantCulture);
        var lineHeight = GetLineHeightValue(preferences.TextLineSpacing).ToString("0.##", CultureInfo.InvariantCulture);
        var (maxWidth, hPad) = GetMarginMetrics(preferences.TextHorizontalMargins);
        var type = fixedLayout ? "" :
            $"body,body p,body div,body span,body li,body blockquote,body h1,body h2,body h3," +
            $"body h4,body h5,body h6,body td,body th{{font-family:{family} !important;}}" +
            $"body{{font-size:{fontSize}rem !important;line-height:{lineHeight} !important;" +
            $"max-width:{maxWidth} !important;padding-left:{hPad} !important;padding-right:{hPad} !important;}}";

        var links = theme switch
        {
            TextReaderTheme.Dark => "a[href]{color:#d884ff !important;text-decoration:underline;text-underline-offset:0.15em;}",
            TextReaderTheme.Sepia => "a[href]{color:#8a4b14 !important;text-decoration:underline;text-underline-offset:0.15em;}",
            _ => "a[href]{color:#6d28d9;text-decoration:underline;text-underline-offset:0.15em;}"
        };

        // The selectors do not target img, svg or CSS background-image declarations.
        return canvas + text + links + type +
            "body,body *{-webkit-user-select:text !important;user-select:text !important;}";
    }

    public static string BuildCss(BookReaderPreferences preferences, bool fixedLayout = false) =>
        BuildFontFaceCss(preferences, fixedLayout) + BuildThemeAndTypeCss(preferences, fixedLayout);
}
