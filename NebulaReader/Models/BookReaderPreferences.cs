using SQLite;

namespace NebulaReader.Models;

/// <summary>Configuración del visor personalizada para un documento.</summary>
[Table("BookReaderPreferences")]
public sealed class BookReaderPreferences
{
    [PrimaryKey]
    public string BookId { get; set; } = string.Empty;
    public ReaderLayoutMode LayoutMode { get; set; } = ReaderLayoutMode.ContinuousVertical;
    public PageFitMode PageFitMode { get; set; }
    public bool RightToLeftManga { get; set; }
    public ReaderVisualFilter VisualFilter { get; set; }
    public bool PreserveImagesInFilter { get; set; }
    public bool CoverSoloInDoublePage { get; set; }
    public bool SmartCropMargins { get; set; }
    public bool TextNightMode { get; set; }
    public int TextFontPercent { get; set; } = 100;
    public TextFontFamily TextFontFamily { get; set; }
    public TextReaderTheme TextTheme { get; set; } = TextReaderTheme.Light;
    public TextLineSpacing TextLineSpacing { get; set; } = TextLineSpacing.Comfortable;
    public TextHorizontalMargins TextHorizontalMargins { get; set; } = TextHorizontalMargins.Normal;

    public TextReaderTheme GetEffectiveTextTheme()
    {
        if (TextTheme == TextReaderTheme.Light && TextNightMode)
            return TextReaderTheme.Dark;
        return Enum.IsDefined(TextTheme) ? TextTheme : TextReaderTheme.Light;
    }

    public void SetTextTheme(TextReaderTheme theme)
    {
        TextTheme = Enum.IsDefined(theme) ? theme : TextReaderTheme.Light;
        TextNightMode = TextTheme == TextReaderTheme.Dark;
    }
}
