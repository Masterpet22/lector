using System.Globalization;
using NebulaReader.Models;

namespace NebulaReader.Services;

/// <summary>Styles only HTML text and the reader canvas; image and SVG pixels stay unchanged.</summary>
public static class ReadingTextStyle
{
    public static string BuildCss(BookReaderPreferences preferences, bool fixedLayout = false)
    {
        var fontFace = fixedLayout ? "" : TextFontCatalog.GetEmbeddedFontFaceCss(preferences.TextFontFamily);
        var family = TextFontCatalog.GetCssFamily(preferences.TextFontFamily);
        var percent = Math.Clamp(preferences.TextFontPercent, 70, 200);
        var canvas = !fixedLayout && preferences.TextNightMode
            ? "html{background-color:#121018 !important;}" : "";
        var text = preferences.TextNightMode
            ? "body,p,div,span,li,blockquote,h1,h2,h3,h4,h5,h6,td,th{color:#eae5f1 !important;}"
            : "body{color:#181621;}";
        if (preferences.TextNightMode && !fixedLayout)
            text += "body,p,div,span,li,blockquote,h1,h2,h3,h4,h5,h6,td,th{background-color:transparent !important;}";
        var fontSize = (percent * 1.1 / 100).ToString("0.###", CultureInfo.InvariantCulture);
        var type = fixedLayout ? "" :
            $"body,body p,body div,body span,body li,body blockquote,body h1,body h2,body h3," +
            $"body h4,body h5,body h6,body td,body th{{font-family:{family} !important;}}" +
            $"body{{font-size:{fontSize}rem !important;}}";
        var links = preferences.TextNightMode
            ? "a[href]{color:#d884ff !important;text-decoration:underline;text-underline-offset:0.15em;}"
            : "a[href]{color:#6d28d9;text-decoration:underline;text-underline-offset:0.15em;}";
        // The selectors do not target img, svg or CSS background-image declarations.
        return fontFace + canvas + text + links + type +
            "body,body *{-webkit-user-select:text !important;user-select:text !important;}";
    }
}
