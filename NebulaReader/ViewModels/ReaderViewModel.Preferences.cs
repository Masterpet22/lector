using CommunityToolkit.Mvvm.Input;
using NebulaReader.Models;
using NebulaReader.Services;
using SkiaSharp;

namespace NebulaReader.ViewModels;

/// <summary>
/// Preferencias por libro y sincronización de modos visuales del visor (diseño, ajuste, filtro, portada individual y Smart Crop).
/// </summary>
public partial class ReaderViewModel
{
    private readonly PdfImageRegionCache _pdfImageRegions = new();

    public bool TryGetPdfImageRegions(int pageIndex, out IReadOnlyList<SKRect> regions)
    {
        if (CurrentBook is not { Format: BookFormat.Pdf } book ||
            !IsPreserveImagesInFilterEnabled ||
            VisualFilter == ReaderVisualFilter.None)
        {
            regions = Array.Empty<SKRect>();
            return true;
        }

        _pdfImageRegions.Configure(book.FilePath, RaisePageContentReady);
        return _pdfImageRegions.TryGetImageRegions(pageIndex, out regions);
    }
    [RelayCommand]
    private Task ToggleReadingDirectionAsync()
    {
        return ChangeBookPreferencesAsync(p => p.RightToLeftManga = !p.RightToLeftManga);
    }

    [RelayCommand]
    private Task ToggleVerticalScrollAsync()
    {
        return ChangeBookPreferencesAsync(p => p.LayoutMode = p.LayoutMode == ReaderLayoutMode.ContinuousVertical
            ? ReaderLayoutMode.DoublePage : ReaderLayoutMode.ContinuousVertical);
    }

    [RelayCommand]
    private Task CycleLayoutModeAsync()
    {
        return ChangeBookPreferencesAsync(p => p.LayoutMode = p.LayoutMode switch
        {
            ReaderLayoutMode.SinglePage => ReaderLayoutMode.DoublePage,
            ReaderLayoutMode.DoublePage => ReaderLayoutMode.ContinuousVertical,
            _ => ReaderLayoutMode.SinglePage
        });
    }

    [RelayCommand]
    private Task CyclePageFitModeAsync()
    {
        return ChangeBookPreferencesAsync(p => p.PageFitMode = p.PageFitMode switch
        {
            PageFitMode.FitPage => PageFitMode.FitWidth,
            PageFitMode.FitWidth => PageFitMode.FitHeight,
            _ => PageFitMode.FitPage
        });
    }

    [RelayCommand]
    private void ToggleFullScreen()
    {
        _fullScreenService.ToggleFullScreen();
    }

    [RelayCommand]
    private Task ToggleCoverSoloInDoublePageAsync()
    {
        return ChangeBookPreferencesAsync(p => p.CoverSoloInDoublePage = !p.CoverSoloInDoublePage);
    }

    [RelayCommand]
    private Task ToggleSmartCropMarginsAsync()
    {
        return ChangeBookPreferencesAsync(p => p.SmartCropMargins = !p.SmartCropMargins);
    }

    [RelayCommand]
    private Task TogglePreserveImagesInFilterAsync()
    {
        return ChangeBookPreferencesAsync(p => p.PreserveImagesInFilter = !p.PreserveImagesInFilter);
    }

    [RelayCommand]
    private Task CycleVisualFilterAsync()
    {
        return ChangeBookPreferencesAsync(p => p.VisualFilter = IsPdfBook
            ? p.VisualFilter switch
            {
                ReaderVisualFilter.None => ReaderVisualFilter.OledWarmDim,
                ReaderVisualFilter.OledWarmDim => ReaderVisualFilter.NightInvert,
                _ => ReaderVisualFilter.None
            }
            : p.VisualFilter switch
            {
                ReaderVisualFilter.None => ReaderVisualFilter.OledWarmDim,
                ReaderVisualFilter.OledWarmDim => ReaderVisualFilter.NightInvert,
                ReaderVisualFilter.NightInvert => ReaderVisualFilter.Sepia,
                _ => ReaderVisualFilter.None
            });
    }

    [RelayCommand]
    private async Task ResetBookPreferencesAsync()
    {
        var book = CurrentBook;
        if (book == null || !IsBookPreferencesReady || !HasBookPreferences) return;
        await _preferencesWriteLock.WaitAsync();
        try
        {
            await _libraryService.DeleteReaderPreferencesAsync(book.Id);
            if (CurrentBook?.Id != book.Id) return;
            HasBookPreferences = false;
            SyncFromSettings();
        }
        finally
        {
            _preferencesWriteLock.Release();
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (AppLifetime.IsShuttingDown) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (AppLifetime.IsShuttingDown) return;
            OnPropertyChanged(nameof(IsVolumeButtonNavigationEnabled));
            if (HasBookPreferences) return;
            SyncFromSettings();
            RaisePageContentReady();
        });
    }

    private void SyncFromSettings()
    {
        ApplyReaderModes(_settingsService.LayoutMode, _settingsService.PageFitMode,
            _settingsService.RightToLeftMangaMode, _settingsService.VisualFilter,
            coverSoloInDoublePage: false, smartCropMargins: false,
            preserveImagesInFilter: _settingsService.PreserveImagesInFilter);
    }

    private void ApplyReaderPreferences(BookReaderPreferences preferences)
    {
        ApplyReaderModes(preferences.LayoutMode, preferences.PageFitMode,
            preferences.RightToLeftManga, preferences.VisualFilter,
            preferences.CoverSoloInDoublePage, preferences.SmartCropMargins,
            preferences.PreserveImagesInFilter);
    }

    private void ApplyReaderModes(ReaderLayoutMode layout, PageFitMode fit, bool rightToLeft, ReaderVisualFilter filter,
        bool coverSoloInDoublePage, bool smartCropMargins, bool preserveImagesInFilter)
    {
        IsNightMode = filter != ReaderVisualFilter.None;
        VisualFilter = filter;
        IsRightToLeftManga = rightToLeft;
        LayoutMode = layout;
        IsContinuousVertical = LayoutMode == ReaderLayoutMode.ContinuousVertical;
        IsDoublePageEnabled = LayoutMode == ReaderLayoutMode.DoublePage;
        IsCoverSoloInDoublePage = coverSoloInDoublePage;
        IsSmartCropMarginsEnabled = smartCropMargins;
        IsPreserveImagesInFilterEnabled = preserveImagesInFilter;
        PageFitMode = fit;

        RecalculateDoublePageState();
        UpdateIndicator();
        OnPropertyChanged(nameof(DirectionModeLabel));
        OnPropertyChanged(nameof(LayoutModeLabel));
        OnPropertyChanged(nameof(FitModeLabel));
        OnPropertyChanged(nameof(FilterModeLabel));
        OnPropertyChanged(nameof(CoverSoloLabel));
        OnPropertyChanged(nameof(SmartCropLabel));
        OnPropertyChanged(nameof(PreserveImagesLabel));
    }

    private BookReaderPreferences CaptureReaderPreferences(string bookId) => new()
    {
        BookId = bookId,
        LayoutMode = LayoutMode,
        PageFitMode = PageFitMode,
        RightToLeftManga = IsRightToLeftManga,
        VisualFilter = VisualFilter,
        PreserveImagesInFilter = IsPreserveImagesInFilterEnabled,
        CoverSoloInDoublePage = IsCoverSoloInDoublePage,
        SmartCropMargins = IsSmartCropMarginsEnabled,
        TextFontFamily = _settingsService.DefaultTextFontFamily,
        TextFontPercent = _settingsService.DefaultTextFontPercent,
        TextTheme = _settingsService.DefaultTextTheme,
        TextNightMode = _settingsService.DefaultTextTheme == TextReaderTheme.Dark,
        TextLineSpacing = _settingsService.DefaultTextLineSpacing,
        TextHorizontalMargins = _settingsService.DefaultTextHorizontalMargins
    };

    private async Task ChangeBookPreferencesAsync(Action<BookReaderPreferences> change)
    {
        await _preferencesWriteLock.WaitAsync();
        try
        {
            var book = CurrentBook;
            if (book == null || !IsBookPreferencesReady) return;
            var preferences = await _libraryService.GetReaderPreferencesAsync(book.Id)
                ?? CaptureReaderPreferences(book.Id);
            preferences.LayoutMode = LayoutMode;
            preferences.PageFitMode = PageFitMode;
            preferences.RightToLeftManga = IsRightToLeftManga;
            preferences.VisualFilter = VisualFilter;
            preferences.PreserveImagesInFilter = IsPreserveImagesInFilterEnabled;
            preferences.CoverSoloInDoublePage = IsCoverSoloInDoublePage;
            preferences.SmartCropMargins = IsSmartCropMarginsEnabled;
            change(preferences);
            await _libraryService.SaveReaderPreferencesAsync(preferences);
            if (CurrentBook?.Id != book.Id) return;
            HasBookPreferences = true;
            ApplyReaderPreferences(preferences);
        }
        finally
        {
            _preferencesWriteLock.Release();
        }
    }
}
