using NebulaReader.Models;

namespace NebulaReader.Services;

/// <summary>
/// Almacena y notifica las preferencias del visor usando AppPreferences.
/// </summary>
public sealed class ReaderSettingsService : IReaderSettingsService
{
    private const string NightModeKey = "reader_night_mode";
    private const string VisualFilterKey = "reader_visual_filter";
    private const string PreserveImagesInFilterKey = "reader_preserve_images_in_filter";
    private const string MangaRtlKey = "reader_rtl_manga";
    private const string VerticalScrollKey = "reader_vertical_scroll";
    private const string DoublePageKey = "reader_double_page";
    private const string VolumeButtonNavigationKey = "reader_volume_button_navigation";
    private const string LayoutModeKey = "reader_layout_mode";
    private const string PageFitModeKey = "reader_page_fit_mode";
    private const string TextFamilyKey = "reader_text_family";
    private const string TextSizeKey = "reader_text_size";
    private const string TextThemeKey = "reader_text_theme";
    private const string TextLineSpacingKey = "reader_text_line_spacing";
    private const string TextMarginsKey = "reader_text_margins";

    public TextFontFamily DefaultTextFontFamily
    {
        get { var raw = AppPreferences.Get(TextFamilyKey, 0); return Enum.IsDefined(typeof(TextFontFamily), raw) ? (TextFontFamily)raw : TextFontFamily.Serif; }
        set { if (!Enum.IsDefined(value)) return; AppPreferences.Set(TextFamilyKey, (int)value); NotifyChanged(); }
    }

    public int DefaultTextFontPercent
    {
        get => Math.Clamp(AppPreferences.Get(TextSizeKey, 100), 70, 200);
        set { AppPreferences.Set(TextSizeKey, Math.Clamp(value, 70, 200)); NotifyChanged(); }
    }

    public TextReaderTheme DefaultTextTheme
    {
        get
        {
            if (AppPreferences.ContainsKey(TextThemeKey))
            {
                var raw = AppPreferences.Get(TextThemeKey, (int)TextReaderTheme.Light);
                if (Enum.IsDefined(typeof(TextReaderTheme), raw)) return (TextReaderTheme)raw;
            }
            return VisualFilter switch
            {
                ReaderVisualFilter.NightInvert => TextReaderTheme.Dark,
                ReaderVisualFilter.Sepia => TextReaderTheme.Sepia,
                _ => TextReaderTheme.Light
            };
        }
        set
        {
            if (!Enum.IsDefined(value)) return;
            AppPreferences.Set(TextThemeKey, (int)value);
            NotifyChanged();
        }
    }

    public TextLineSpacing DefaultTextLineSpacing
    {
        get
        {
            var raw = AppPreferences.Get(TextLineSpacingKey, (int)TextLineSpacing.Comfortable);
            return Enum.IsDefined(typeof(TextLineSpacing), raw) ? (TextLineSpacing)raw : TextLineSpacing.Comfortable;
        }
        set
        {
            if (!Enum.IsDefined(value)) return;
            AppPreferences.Set(TextLineSpacingKey, (int)value);
            NotifyChanged();
        }
    }

    public TextHorizontalMargins DefaultTextHorizontalMargins
    {
        get
        {
            var raw = AppPreferences.Get(TextMarginsKey, (int)TextHorizontalMargins.Normal);
            return Enum.IsDefined(typeof(TextHorizontalMargins), raw) ? (TextHorizontalMargins)raw : TextHorizontalMargins.Normal;
        }
        set
        {
            if (!Enum.IsDefined(value)) return;
            AppPreferences.Set(TextMarginsKey, (int)value);
            NotifyChanged();
        }
    }

    private readonly WeakEventManager _settingsChangedWeakEvent = new();

    public event EventHandler? SettingsChanged
    {
        add => _settingsChangedWeakEvent.AddEventHandler(value);
        remove => _settingsChangedWeakEvent.RemoveEventHandler(value);
    }

    public bool NightReadingModeEnabled
    {
        get => AppPreferences.Get(NightModeKey, false);
        set
        {
            if (NightReadingModeEnabled == value) return;
            AppPreferences.Set(NightModeKey, value);
            if (value && VisualFilter == ReaderVisualFilter.None)
            {
                AppPreferences.Set(VisualFilterKey, (int)ReaderVisualFilter.NightInvert);
            }
            else if (!value && VisualFilter == ReaderVisualFilter.NightInvert)
            {
                AppPreferences.Set(VisualFilterKey, (int)ReaderVisualFilter.None);
            }
            NotifyChanged();
        }
    }

    public ReaderVisualFilter VisualFilter
    {
        get
        {
            var defaultFilter = NightReadingModeEnabled ? ReaderVisualFilter.NightInvert : ReaderVisualFilter.None;
            var raw = AppPreferences.Get(VisualFilterKey, (int)defaultFilter);
            return Enum.IsDefined(typeof(ReaderVisualFilter), raw) ? (ReaderVisualFilter)raw : defaultFilter;
        }
        set
        {
            if (VisualFilter == value) return;
            AppPreferences.Set(VisualFilterKey, (int)value);
            AppPreferences.Set(NightModeKey, value != ReaderVisualFilter.None);
            NotifyChanged();
        }
    }

    public bool PreserveImagesInFilter
    {
        get => AppPreferences.Get(PreserveImagesInFilterKey, false);
        set
        {
            if (PreserveImagesInFilter == value && AppPreferences.ContainsKey(PreserveImagesInFilterKey)) return;
            AppPreferences.Set(PreserveImagesInFilterKey, value);
            NotifyChanged();
        }
    }

    public bool RightToLeftMangaMode
    {
        get => AppPreferences.Get(MangaRtlKey, false);
        set
        {
            if (RightToLeftMangaMode == value) return;
            AppPreferences.Set(MangaRtlKey, value);
            NotifyChanged();
        }
    }

    public bool ContinuousVerticalScroll
    {
        get => LayoutMode == ReaderLayoutMode.ContinuousVertical;
        set
        {
            if (ContinuousVerticalScroll == value) return;
            AppPreferences.Set(VerticalScrollKey, value);
            var nextMode = value
                ? ReaderLayoutMode.ContinuousVertical
                : (DoublePageSpreadEnabled ? ReaderLayoutMode.DoublePage : ReaderLayoutMode.SinglePage);
            AppPreferences.Set(LayoutModeKey, (int)nextMode);
            NotifyChanged();
        }
    }

    public const ReaderLayoutMode DefaultLayoutMode = ReaderLayoutMode.ContinuousVertical;

    public bool DoublePageSpreadEnabled
    {
        get => AppPreferences.Get(DoublePageKey, false);
        set
        {
            if (DoublePageSpreadEnabled == value && LayoutMode != ReaderLayoutMode.ContinuousVertical) return;
            AppPreferences.Set(DoublePageKey, value);
            if (!ContinuousVerticalScroll)
            {
                AppPreferences.Set(
                    LayoutModeKey,
                    (int)(value ? ReaderLayoutMode.DoublePage : ReaderLayoutMode.SinglePage));
            }
            NotifyChanged();
        }
    }

    public ReaderLayoutMode LayoutMode
    {
        get
        {
            if (AppPreferences.ContainsKey(LayoutModeKey))
            {
                var raw = AppPreferences.Get(LayoutModeKey, (int)DefaultLayoutMode);
                if (Enum.IsDefined(typeof(ReaderLayoutMode), raw))
                {
                    return (ReaderLayoutMode)raw;
                }
            }

            if (AppPreferences.ContainsKey(VerticalScrollKey))
            {
                if (AppPreferences.Get(VerticalScrollKey, true))
                {
                    return ReaderLayoutMode.ContinuousVertical;
                }

                return AppPreferences.Get(DoublePageKey, false)
                    ? ReaderLayoutMode.DoublePage
                    : ReaderLayoutMode.SinglePage;
            }

            if (AppPreferences.ContainsKey(DoublePageKey))
            {
                return AppPreferences.Get(DoublePageKey, false)
                    ? ReaderLayoutMode.DoublePage
                    : ReaderLayoutMode.SinglePage;
            }

            return DefaultLayoutMode;
        }
        set
        {
            if (LayoutMode == value && AppPreferences.ContainsKey(LayoutModeKey)) return;
            AppPreferences.Set(LayoutModeKey, (int)value);
            AppPreferences.Set(VerticalScrollKey, value == ReaderLayoutMode.ContinuousVertical);
            if (value == ReaderLayoutMode.SinglePage)
            {
                AppPreferences.Set(DoublePageKey, false);
            }
            else if (value == ReaderLayoutMode.DoublePage)
            {
                AppPreferences.Set(DoublePageKey, true);
            }
            NotifyChanged();
        }
    }

    public PageFitMode PageFitMode
    {
        get
        {
            var raw = AppPreferences.Get(PageFitModeKey, (int)PageFitMode.FitPage);
            return Enum.IsDefined(typeof(PageFitMode), raw) ? (PageFitMode)raw : PageFitMode.FitPage;
        }
        set
        {
            if (PageFitMode == value) return;
            AppPreferences.Set(PageFitModeKey, (int)value);
            NotifyChanged();
        }
    }

    public bool VolumeButtonNavigationEnabled
    {
        get => AppPreferences.Get(VolumeButtonNavigationKey, true);
        set
        {
            if (VolumeButtonNavigationEnabled == value && AppPreferences.ContainsKey(VolumeButtonNavigationKey)) return;
            AppPreferences.Set(VolumeButtonNavigationKey, value);
            NotifyChanged();
        }
    }

    private void NotifyChanged()
    {
        _settingsChangedWeakEvent.HandleEvent(this, EventArgs.Empty, nameof(SettingsChanged));
    }
}
