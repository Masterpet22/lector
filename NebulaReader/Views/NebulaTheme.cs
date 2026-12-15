namespace NebulaReader.Views;

/// <summary>
/// Acceso tipado y centralizado a los tokens de color definidos en Resources/Styles/Colors.xaml.
/// Resuelve dinámicamente desde Application.Current.Resources con respaldo seguro si aún no hay App activa.
/// </summary>
internal static class NebulaTheme
{
    public static readonly IReadOnlyDictionary<string, string> TokenFallbacks = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["BgCanvas"] = "#08070E",
        ["Surface1"] = "#12101E",
        ["Surface2"] = "#1C1830",
        ["Surface3"] = "#272142",
        ["HudOverlay"] = "#E60D0B18",
        ["NeonPurple"] = "#B026FF",
        ["NeonPurpleBright"] = "#D884FF",
        ["NeonPurpleDeep"] = "#7C3AED",
        ["SubtleBorder"] = "#2A2346",
        ["NeonBorder"] = "#9D4EDD",
        ["TextPrimary"] = "#F5F3FF",
        ["TextSecondary"] = "#A99FC8",
        ["TextMuted"] = "#978BB8",
        ["Gray100"] = "#E9E4FA",
        ["Gray200"] = "#C8BFE6",
        ["Gray300"] = "#9F94C4",
        ["Gray600"] = "#3B3359",
        ["BackdropOverlay"] = "#D908070E",
        ["PanelOverlay"] = "#F2120F1F",
        ["ControlSurface"] = "#211C35",
        ["ControlBorder"] = "#3A2F5E",
        ["CardActionSurface"] = "#282240",
        ["CardActionBorder"] = "#3E3466",
        ["SelectedButtonSurface"] = "#62358B",
        ["SelectedBorder"] = "#C084FC",
        ["SliderTrack"] = "#A443EE",
        ["SliderThumb"] = "#D582FF",
        ["ReaderNightBg"] = "#121018",
        ["AccentBannerBorder"] = "#4C387A",
        ["AccentBannerText"] = "#E9D5FF",
        ["AccentQuoteText"] = "#E9B5FF",
        ["BodyMutedText"] = "#DDD6E9",
        ["DestructiveBg"] = "#2E1424",
        ["DestructiveHoverBg"] = "#421931",
        ["DestructiveBorder"] = "#9F1239",
        ["DestructiveAccent"] = "#FB7185",
        ["DestructiveText"] = "#FFE4E6",
        ["DestructiveActionSurface"] = "#3A1D2E",
        ["DestructiveActionBorder"] = "#7A3458",
        ["ErrorText"] = "#FDA4AF"
    };

    public static Color Resolve(string key)
    {
        if (Application.Current?.Resources is { } resources
            && resources.TryGetValue(key, out var value)
            && value is Color color)
        {
            return color;
        }

        return Color.FromArgb(TokenFallbacks[key]);
    }

    public static void ApplyOverlayHitStyle(Button button)
    {
        if (Application.Current?.Resources is { } resources
            && resources.TryGetValue("OverlayHitButton", out var value)
            && value is Style style)
        {
            button.Style = style;
        }
        else
        {
            button.BackgroundColor = Colors.Transparent;
            button.BorderColor = Colors.Transparent;
            button.BorderWidth = 0;
        }
    }

    public static Color BgCanvas => Resolve("BgCanvas");
    public static Color Surface1 => Resolve("Surface1");
    public static Color Surface2 => Resolve("Surface2");
    public static Color Surface3 => Resolve("Surface3");
    public static Color HudOverlay => Resolve("HudOverlay");
    public static Color NeonPurple => Resolve("NeonPurple");
    public static Color NeonPurpleBright => Resolve("NeonPurpleBright");
    public static Color NeonPurpleDeep => Resolve("NeonPurpleDeep");
    public static Color SubtleBorder => Resolve("SubtleBorder");
    public static Color NeonBorder => Resolve("NeonBorder");
    public static Color TextPrimary => Resolve("TextPrimary");
    public static Color TextSecondary => Resolve("TextSecondary");
    public static Color TextMuted => Resolve("TextMuted");
    public static Color Gray100 => Resolve("Gray100");
    public static Color Gray200 => Resolve("Gray200");
    public static Color Gray300 => Resolve("Gray300");
    public static Color Gray600 => Resolve("Gray600");
    public static Color BackdropOverlay => Resolve("BackdropOverlay");
    public static Color PanelOverlay => Resolve("PanelOverlay");
    public static Color ControlSurface => Resolve("ControlSurface");
    public static Color ControlBorder => Resolve("ControlBorder");
    public static Color CardActionSurface => Resolve("CardActionSurface");
    public static Color CardActionBorder => Resolve("CardActionBorder");
    public static Color SelectedButtonSurface => Resolve("SelectedButtonSurface");
    public static Color SelectedBorder => Resolve("SelectedBorder");
    public static Color SliderTrack => Resolve("SliderTrack");
    public static Color SliderThumb => Resolve("SliderThumb");
    public static Color ReaderNightBg => Resolve("ReaderNightBg");
    public static Color AccentBannerBorder => Resolve("AccentBannerBorder");
    public static Color AccentBannerText => Resolve("AccentBannerText");
    public static Color AccentQuoteText => Resolve("AccentQuoteText");
    public static Color BodyMutedText => Resolve("BodyMutedText");
    public static Color DestructiveBg => Resolve("DestructiveBg");
    public static Color DestructiveHoverBg => Resolve("DestructiveHoverBg");
    public static Color DestructiveBorder => Resolve("DestructiveBorder");
    public static Color DestructiveAccent => Resolve("DestructiveAccent");
    public static Color DestructiveText => Resolve("DestructiveText");
    public static Color DestructiveActionSurface => Resolve("DestructiveActionSurface");
    public static Color DestructiveActionBorder => Resolve("DestructiveActionBorder");
    public static Color ErrorText => Resolve("ErrorText");
}
