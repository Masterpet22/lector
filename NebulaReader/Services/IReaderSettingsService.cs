using NebulaReader.Models;

namespace NebulaReader.Services;

/// <summary>
/// Preferencias persistidas de lectura compartidas entre la pantalla de ajustes y el visor.
/// </summary>
public interface IReaderSettingsService
{
    event EventHandler? SettingsChanged;

    bool NightReadingModeEnabled { get; set; }
    ReaderVisualFilter VisualFilter { get; set; }
    bool PreserveImagesInFilter { get; set; }
    bool RightToLeftMangaMode { get; set; }
    bool ContinuousVerticalScroll { get; set; }
    bool DoublePageSpreadEnabled { get; set; }
    bool VolumeButtonNavigationEnabled { get; set; }
    ReaderLayoutMode LayoutMode { get; set; }
    PageFitMode PageFitMode { get; set; }
    TextFontFamily DefaultTextFontFamily { get; set; }
    int DefaultTextFontPercent { get; set; }
    TextReaderTheme DefaultTextTheme { get; set; }
    TextLineSpacing DefaultTextLineSpacing { get; set; }
    TextHorizontalMargins DefaultTextHorizontalMargins { get; set; }
}
