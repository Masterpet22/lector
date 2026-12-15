using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NebulaReader.Models;
using NebulaReader.Services;

namespace NebulaReader.ViewModels;

/// <summary>
/// ViewModel de ajustes de lectura y caché sincronizado con IReaderSettingsService.
/// </summary>
public partial class SettingsViewModel : BaseViewModel
{
    public bool CanRegisterFileAssociations => OperatingSystem.IsWindows();
    private readonly IReaderSettingsService _settingsService;
    private readonly IFullScreenService _fullScreenService;
    private readonly IImportedFolderStore _importedFolderStore;
    private readonly IPageCacheService _pageCacheService;
    private readonly ILibraryService _libraryService;
    private readonly IOnlineTagSettings _onlineTagSettings;
    private readonly LibrarySyncService _librarySyncService;
    private readonly IPlayIntegrityService _playIntegrityService;
    private readonly IPlayIntegrityCoordinator _playIntegrityCoordinator;
    private readonly IPlayIntegrityRemediationFlow _playIntegrityRemediationFlow;
    private readonly bool _isInitializing;

    public bool ShowSecurityIntegritySection => OperatingSystem.IsAndroid();

    [ObservableProperty]
    public partial string IntegrityStatusBadge { get; set; } = "Pendiente";

    [ObservableProperty]
    public partial string IntegrityStatusHeadline { get; set; } = "Verificación pendiente";

    [ObservableProperty]
    public partial string IntegrityStatusDetail { get; set; } =
        "Comprueba el estado de protección de Google Play sin afectar tu lectura local.";

    [ObservableProperty]
    public partial string IntegrityLastVerifiedLabel { get; set; } = "Última verificación: sin registro";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRevalidateIntegrity))]
    [NotifyPropertyChangedFor(nameof(IntegrityRevalidateButtonText))]
    public partial bool IsRevalidatingIntegrity { get; set; }

    public bool CanRevalidateIntegrity => !IsRevalidatingIntegrity;

    public string IntegrityRevalidateButtonText =>
        IsRevalidatingIntegrity ? "Verificando..." : "Revalidar ahora";

    public IReadOnlyList<TagLanguageOption> TagLanguageOptions => TagLanguages.Options;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTagLanguageLabel))]
    public partial TagLanguageOption? SelectedTagLanguage { get; set; }

    public string SelectedTagLanguageLabel => SelectedTagLanguage?.Name ?? "Elegir idioma";

    partial void OnSelectedTagLanguageChanged(TagLanguageOption? value)
    {
        if (value != null) _onlineTagSettings.Language = value.Code;
    }

    [ObservableProperty]
    public partial string CacheUsageSummary { get; set; } = "Calculando espacio ocupado…";

    [ObservableProperty]
    public partial string CacheStatusMessage { get; set; } = string.Empty;

    public bool HasOcrCache { get; private set; }
    public long OcrCacheBytes { get; private set; }

    [ObservableProperty]
    public partial string FolderStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MetronToken { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ComicVineApiKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GoogleBooksApiKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OnlineKeysStatus { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoImportedFolders))]
    public partial ObservableCollection<ImportedFolderEntry> ImportedFolders { get; set; } = new();

    public bool HasNoImportedFolders => ImportedFolders.Count == 0;

    public IReadOnlyList<string> LayoutModeOptions { get; } =
    [
        "Una sola página",
        "Doble página (2 páginas)",
        "Lectura continua (de arriba a abajo)"
    ];

    public IReadOnlyList<string> PageFitModeOptions { get; } =
    [
        "Completo (toda la página)",
        "Ajustar al ancho",
        "Ajustar al alto"
    ];

    public IReadOnlyList<string> TextFontOptions { get; } =
        TextFontCatalog.Options.Select(option => option.DisplayName).ToArray();

    public IReadOnlyList<string> TextThemeOptions { get; } =
    [
        "Claro",
        "Oscuro",
        "Sepia / Cálido"
    ];

    public IReadOnlyList<string> TextLineSpacingOptions { get; } =
    [
        "Compacto (1.4×)",
        "Cómodo (1.65×)",
        "Amplio (1.95×)"
    ];

    public IReadOnlyList<string> TextMarginsOptions { get; } =
    [
        "Estrecho",
        "Normal",
        "Amplio"
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTextThemeLabel))]
    [NotifyPropertyChangedFor(nameof(TextPreviewBackgroundColor))]
    [NotifyPropertyChangedFor(nameof(TextPreviewTextColor))]
    public partial int SelectedTextThemeIndex { get; set; }

    public string SelectedTextThemeLabel => TextThemeOptions.ElementAtOrDefault(SelectedTextThemeIndex) ?? TextThemeOptions[0];
    public Color TextPreviewBackgroundColor => Color.FromArgb(ReadingTextStyle.GetCanvasColorHex((TextReaderTheme)Math.Clamp(SelectedTextThemeIndex, 0, 2)));
    public Color TextPreviewTextColor => Color.FromArgb(ReadingTextStyle.GetTextColorHex((TextReaderTheme)Math.Clamp(SelectedTextThemeIndex, 0, 2)));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTextLineSpacingLabel))]
    [NotifyPropertyChangedFor(nameof(TextPreviewLineHeight))]
    public partial int SelectedTextLineSpacingIndex { get; set; } = 1;

    public string SelectedTextLineSpacingLabel => TextLineSpacingOptions.ElementAtOrDefault(SelectedTextLineSpacingIndex) ?? TextLineSpacingOptions[1];
    public double TextPreviewLineHeight => ReadingTextStyle.GetLineHeightValue((TextLineSpacing)Math.Clamp(SelectedTextLineSpacingIndex, 0, 2));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTextMarginsLabel))]
    [NotifyPropertyChangedFor(nameof(TextPreviewPadding))]
    public partial int SelectedTextMarginsIndex { get; set; } = 1;

    public string SelectedTextMarginsLabel => TextMarginsOptions.ElementAtOrDefault(SelectedTextMarginsIndex) ?? TextMarginsOptions[1];
    public Thickness TextPreviewPadding => (TextHorizontalMargins)Math.Clamp(SelectedTextMarginsIndex, 0, 2) switch
    {
        TextHorizontalMargins.Narrow => new Thickness(8, 12),
        TextHorizontalMargins.Wide => new Thickness(26, 12),
        _ => new Thickness(16, 12)
    };

    partial void OnSelectedTextThemeIndexChanged(int value)
    {
        if (_isInitializing) return;
        if (value is >= 0 and <= 2) _settingsService.DefaultTextTheme = (TextReaderTheme)value;
    }

    partial void OnSelectedTextLineSpacingIndexChanged(int value)
    {
        if (_isInitializing) return;
        if (value is >= 0 and <= 2) _settingsService.DefaultTextLineSpacing = (TextLineSpacing)value;
    }

    partial void OnSelectedTextMarginsIndexChanged(int value)
    {
        if (_isInitializing) return;
        if (value is >= 0 and <= 2) _settingsService.DefaultTextHorizontalMargins = (TextHorizontalMargins)value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextPreviewFont))]
    [NotifyPropertyChangedFor(nameof(SelectedTextFontLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedTextFontUiFamily))]
    public partial int SelectedTextFontIndex { get; set; }

    public string SelectedTextFontLabel => TextFontOptions.ElementAtOrDefault(SelectedTextFontIndex) ?? TextFontOptions[0];

    public string SelectedTextFontUiFamily =>
        TextFontCatalog.GetUiFontFamily(TextFontCatalog.FamilyAt(SelectedTextFontIndex));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextPreviewSize))]
    [NotifyPropertyChangedFor(nameof(TextSizeLabel))]
    public partial double DefaultTextSize { get; set; } = 100;

    public string TextPreviewFont => SelectedTextFontUiFamily;
    public double TextPreviewSize => 18 * DefaultTextSize / 100;
    public string TextSizeLabel => $"{Math.Round(DefaultTextSize / 10) * 10:0} %";

    partial void OnSelectedTextFontIndexChanged(int value)
    {
        if (_isInitializing) return;
        if (value >= 0 && value < TextFontCatalog.Options.Count)
            _settingsService.DefaultTextFontFamily = TextFontCatalog.FamilyAt(value);
    }

    partial void OnDefaultTextSizeChanged(double value)
    {
        if (_isInitializing) return;
        _settingsService.DefaultTextFontPercent = (int)Math.Round(value / 10) * 10;
    }

    public void ResetTextDefaults()
    {
        SelectedTextFontIndex = 0;
        DefaultTextSize = 100;
        SelectedTextThemeIndex = (int)TextReaderTheme.Light;
        SelectedTextLineSpacingIndex = (int)TextLineSpacing.Comfortable;
        SelectedTextMarginsIndex = (int)TextHorizontalMargins.Normal;
    }

    [ObservableProperty]
    public partial bool NightReadingModeEnabled { get; set; }

    [ObservableProperty]
    public partial bool SepiaFilterEnabled { get; set; }

    [ObservableProperty]
    public partial bool OledWarmDimEnabled { get; set; }

    [ObservableProperty]
    public partial bool PreserveImagesInFilter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadingDirectionIcon))]
    public partial bool RightToLeftMangaMode { get; set; }

    [ObservableProperty]
    public partial bool VolumeButtonNavigationEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LayoutModeIcon))]
    [NotifyPropertyChangedFor(nameof(SelectedLayoutModeLabel))]
    public partial int SelectedLayoutModeIndex { get; set; } = 2;

    public string SelectedLayoutModeLabel => LayoutModeOptions.ElementAtOrDefault(SelectedLayoutModeIndex) ?? LayoutModeOptions[2];

    // MAUI rasteriza los SVG a recursos .png para cada densidad; el origen es vectorial.
    public string ReadingDirectionIcon => RightToLeftMangaMode ? "nebula_direction_manga.png" : "nebula_direction_comic.png";
    public string LayoutModeIcon => SelectedLayoutModeIndex switch
    {
        0 => "nebula_layout_single.png",
        1 => "nebula_layout_spread.png",
        _ => "nebula_layout_continuous.png"
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedPageFitModeLabel))]
    public partial int SelectedPageFitModeIndex { get; set; }

    public string SelectedPageFitModeLabel => PageFitModeOptions.ElementAtOrDefault(SelectedPageFitModeIndex) ?? PageFitModeOptions[0];

    [ObservableProperty]
    public partial bool IsFullScreen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InterfaceScaleLabel))]
    public partial double InterfaceScalePercent { get; set; } = 100;

    public bool CanScaleInterface => OperatingSystem.IsAndroid();
    public string InterfaceScaleLabel => $"{Math.Round(InterfaceScalePercent / 5) * 5:0} %";

    public SettingsViewModel(IReaderSettingsService settingsService, IFullScreenService fullScreenService,
        IImportedFolderStore importedFolderStore, IPageCacheService pageCacheService,
        ILibraryService libraryService, IOnlineTagSettings onlineTagSettings,
        LibrarySyncService librarySyncService,
        IPlayIntegrityService playIntegrityService,
        IPlayIntegrityCoordinator playIntegrityCoordinator,
        IPlayIntegrityRemediationFlow playIntegrityRemediationFlow)
    {
        _isInitializing = true;
        _librarySyncService = librarySyncService;
        _playIntegrityService = playIntegrityService;
        _playIntegrityCoordinator = playIntegrityCoordinator;
        _playIntegrityRemediationFlow = playIntegrityRemediationFlow;
        _onlineTagSettings = onlineTagSettings;
        SelectedTagLanguage = TagLanguages.Options.First(option => option.Code == _onlineTagSettings.Language);
        _settingsService = settingsService;
        SelectedTextFontIndex = TextFontCatalog.IndexOf(_settingsService.DefaultTextFontFamily);
        DefaultTextSize = _settingsService.DefaultTextFontPercent;
        SelectedTextThemeIndex = (int)_settingsService.DefaultTextTheme;
        SelectedTextLineSpacingIndex = (int)_settingsService.DefaultTextLineSpacing;
        SelectedTextMarginsIndex = (int)_settingsService.DefaultTextHorizontalMargins;
        _fullScreenService = fullScreenService;
        _importedFolderStore = importedFolderStore;
        _pageCacheService = pageCacheService;
        _libraryService = libraryService;
        Title = "Configuración";

        NightReadingModeEnabled = _settingsService.VisualFilter == ReaderVisualFilter.NightInvert;
        SepiaFilterEnabled = _settingsService.VisualFilter == ReaderVisualFilter.Sepia;
        OledWarmDimEnabled = _settingsService.VisualFilter == ReaderVisualFilter.OledWarmDim;
        PreserveImagesInFilter = _settingsService.PreserveImagesInFilter;
        RightToLeftMangaMode = _settingsService.RightToLeftMangaMode;
        VolumeButtonNavigationEnabled = _settingsService.VolumeButtonNavigationEnabled;
        SelectedLayoutModeIndex = _settingsService.LayoutMode switch
        {
            ReaderLayoutMode.SinglePage => 0,
            ReaderLayoutMode.DoublePage => 1,
            ReaderLayoutMode.ContinuousVertical => 2,
            _ => 2
        };
        SelectedPageFitModeIndex = _settingsService.PageFitMode switch
        {
            PageFitMode.FitPage => 0,
            PageFitMode.FitWidth => 1,
            PageFitMode.FitHeight => 2,
            _ => 0
        };
        IsFullScreen = _fullScreenService.IsFullScreen;
#if ANDROID
        InterfaceScalePercent = InterfaceScaleSettings.Read(Android.App.Application.Context);
#endif
        _fullScreenService.FullScreenChanged += OnFullScreenChanged;
        _isInitializing = false;
        ReloadImportedFolders();
    }

    public void ReloadImportedFolders() => ImportedFolders = new ObservableCollection<ImportedFolderEntry>(
        _importedFolderStore.GetFolders().Select(path => new ImportedFolderEntry { PathOrUri = path }));

    public async Task LoadOnlineKeysAsync()
    {
        try
        {
            MetronToken = await AppSecureStorage.GetAsync(OnlineTagService.MetronTokenKey) ?? string.Empty;
            ComicVineApiKey = await AppSecureStorage.GetAsync(OnlineTagService.ComicVineKey) ?? string.Empty;
            GoogleBooksApiKey = await AppSecureStorage.GetAsync(OnlineTagService.GoogleBooksKey) ?? string.Empty;
        }
        catch (Exception ex)
        {
            OnlineKeysStatus = $"No se pudieron cargar las claves: {ex.Message}";
        }
    }

    public async Task LoadIntegrityStatusAsync()
    {
        if (!ShowSecurityIntegritySection) return;
        try
        {
            var isTestChannel = _playIntegrityService.Configuration.ShouldBypassForPackage(AppInfo.Current.PackageName);
            var cached = await _playIntegrityCoordinator.GetCachedEvaluationAsync();
            var summary = PlayIntegrityUiPresentation.BuildSettingsSummary(
                cachedEval: cached,
                latestResult: null,
                isTestChannel: isTestChannel,
                nowUtc: DateTimeOffset.UtcNow);
            ApplyIntegritySummary(summary);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("PlayIntegrity: no se pudo cargar el resumen en Configuración", ex);
        }
    }

    public async Task RevalidateIntegrityAsync(Page? ownerPage)
    {
        if (!ShowSecurityIntegritySection || IsRevalidatingIntegrity) return;
        IsRevalidatingIntegrity = true;
        try
        {
            var isTestChannel = _playIntegrityService.Configuration.ShouldBypassForPackage(AppInfo.Current.PackageName);
            var liveResult = await _playIntegrityRemediationFlow.EnsureScopeWithRemediationAsync(
                ownerPage,
                PlayIntegrityProtectedScope.OnlineMetadata,
                "settings-manual-revalidate",
                forceRefresh: true);
            var cached = await _playIntegrityCoordinator.GetCachedEvaluationAsync();
            var summary = PlayIntegrityUiPresentation.BuildSettingsSummary(
                cachedEval: cached,
                latestResult: liveResult,
                isTestChannel: isTestChannel,
                nowUtc: DateTimeOffset.UtcNow);
            ApplyIntegritySummary(summary);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("PlayIntegrity: error en revalidación manual desde Configuración", ex);
            IntegrityStatusBadge = "Aviso";
            IntegrityStatusHeadline = "No se pudo completar la verificación";
            IntegrityStatusDetail = "Revisa tu conexión a internet e inténtalo de nuevo. Tu lectura local sigue disponible.";
        }
        finally
        {
            IsRevalidatingIntegrity = false;
        }
    }

    private void ApplyIntegritySummary(PlayIntegritySettingsSummary summary)
    {
        IntegrityStatusBadge = summary.BadgeText;
        IntegrityStatusHeadline = summary.StatusHeadline;
        IntegrityStatusDetail = summary.StatusDetail;
        IntegrityLastVerifiedLabel = summary.LastVerifiedLabel;
    }

    [RelayCommand]
    private async Task SaveOnlineKeysAsync()
    {
        try
        {
            await StoreKeyAsync(OnlineTagService.MetronTokenKey, MetronToken);
            await StoreKeyAsync(OnlineTagService.ComicVineKey, ComicVineApiKey);
            await StoreKeyAsync(OnlineTagService.GoogleBooksKey, GoogleBooksApiKey);
            OnlineKeysStatus = "Claves guardadas en este dispositivo.";
        }
        catch (Exception ex)
        {
            OnlineKeysStatus = $"No se pudieron guardar las claves: {ex.Message}";
        }
    }

    private static async Task StoreKeyAsync(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) AppSecureStorage.Remove(name);
        else await AppSecureStorage.SetAsync(name, value.Trim());
    }

    [RelayCommand]
    private async Task RemoveImportedFolderAsync(string pathOrUri)
    {
        try
        {
            var removed = await _librarySyncService.RemoveFolderAsync(pathOrUri);
            ReloadImportedFolders();
            FolderStatusMessage = $"Carpeta quitada. {removed} documento(s) retirado(s) de la biblioteca.";
        }
        catch (Exception ex)
        {
            FolderStatusMessage = $"No se pudo quitar la carpeta: {ex.Message}";
        }
    }

    public async Task RefreshCacheUsageAsync()
    {
        try
        {
            var cacheDir = FileSystem.CacheDirectory;
            var tempSolidDir = Path.Combine(Path.GetTempPath(), "nebula_stream_cache");
            var snapshot = await Task.Run(() => CacheStorageInspector.Measure(cacheDir, tempSolidDir));
            HasOcrCache = snapshot.HasOcrCache;
            OcrCacheBytes = snapshot.OcrBytes;
            CacheUsageSummary = snapshot.FormatSummary();
        }
        catch
        {
            HasOcrCache = false;
            OcrCacheBytes = 0;
            CacheUsageSummary = "Espacio ocupado en caché no disponible.";
        }
    }

    [RelayCommand]
    private Task ClearCacheAsync() => ClearCacheWithOptionsAsync(includeOcrCache: false);

    public async Task ClearCacheWithOptionsAsync(bool includeOcrCache)
    {
        CacheStatusMessage = string.Empty;
        try
        {
            var cacheDir = FileSystem.CacheDirectory;
            var tempSolidDir = Path.Combine(Path.GetTempPath(), "nebula_stream_cache");
            var before = await Task.Run(() => CacheStorageInspector.Measure(cacheDir, tempSolidDir));

            _pageCacheService.ClearAll();
            await _libraryService.ClearCoverCacheAsync();

            await Task.Run(() =>
            {
                CacheStorageInspector.ClearDirectoryContents(Path.Combine(cacheDir, CacheStorageInspector.StreamCacheFolderName));
                CacheStorageInspector.ClearDirectoryContents(tempSolidDir);
                if (includeOcrCache)
                {
                    CacheStorageInspector.ClearDirectoryContents(Path.Combine(cacheDir, CacheStorageInspector.PdfOcrFolderName));
                }
            });

            var after = await Task.Run(() => CacheStorageInspector.Measure(cacheDir, tempSolidDir));
            HasOcrCache = after.HasOcrCache;
            OcrCacheBytes = after.OcrBytes;
            CacheUsageSummary = after.FormatSummary();

            var freed = Math.Max(0L, before.TotalBytes - after.TotalBytes);
            CacheStatusMessage = includeOcrCache
                ? $"Caché borrada ({CacheStorageInspector.FormatSize(freed)} liberados, incluido OCR). Las portadas se regenerarán al abrir la biblioteca."
                : $"Caché borrada ({CacheStorageInspector.FormatSize(freed)} liberados). El texto OCR guardado se conservó intacto.";
        }
        catch (Exception ex)
        {
            CacheStatusMessage = $"No se pudo borrar toda la caché: {ex.Message}";
        }
    }

    private void OnFullScreenChanged(object? sender, bool enabled)
    {
        if (AppLifetime.IsShuttingDown) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!AppLifetime.IsShuttingDown) IsFullScreen = enabled;
        });
    }

    partial void OnNightReadingModeEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        if (value)
        {
            SepiaFilterEnabled = false;
            OledWarmDimEnabled = false;
            _settingsService.VisualFilter = ReaderVisualFilter.NightInvert;
        }
        else if (!SepiaFilterEnabled && !OledWarmDimEnabled)
        {
            _settingsService.VisualFilter = ReaderVisualFilter.None;
        }
    }

    partial void OnSepiaFilterEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        if (value)
        {
            NightReadingModeEnabled = false;
            OledWarmDimEnabled = false;
            _settingsService.VisualFilter = ReaderVisualFilter.Sepia;
        }
        else if (!NightReadingModeEnabled && !OledWarmDimEnabled)
        {
            _settingsService.VisualFilter = ReaderVisualFilter.None;
        }
    }

    partial void OnOledWarmDimEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        if (value)
        {
            NightReadingModeEnabled = false;
            SepiaFilterEnabled = false;
            _settingsService.VisualFilter = ReaderVisualFilter.OledWarmDim;
        }
        else if (!NightReadingModeEnabled && !SepiaFilterEnabled)
        {
            _settingsService.VisualFilter = ReaderVisualFilter.None;
        }
    }

    partial void OnPreserveImagesInFilterChanged(bool value)
    {
        if (_isInitializing) return;
        _settingsService.PreserveImagesInFilter = value;
    }

    partial void OnRightToLeftMangaModeChanged(bool value)
    {
        if (_isInitializing) return;
        _settingsService.RightToLeftMangaMode = value;
    }

    partial void OnVolumeButtonNavigationEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _settingsService.VolumeButtonNavigationEnabled = value;
    }

    partial void OnSelectedLayoutModeIndexChanged(int value)
    {
        if (_isInitializing) return;
        _settingsService.LayoutMode = value switch
        {
            0 => ReaderLayoutMode.SinglePage,
            1 => ReaderLayoutMode.DoublePage,
            2 => ReaderLayoutMode.ContinuousVertical,
            _ => ReaderLayoutMode.ContinuousVertical
        };
    }

    partial void OnSelectedPageFitModeIndexChanged(int value)
    {
        if (_isInitializing) return;
        _settingsService.PageFitMode = value switch
        {
            0 => PageFitMode.FitPage,
            1 => PageFitMode.FitWidth,
            2 => PageFitMode.FitHeight,
            _ => PageFitMode.FitPage
        };
    }

    partial void OnIsFullScreenChanged(bool value)
    {
        if (_isInitializing) return;
        _fullScreenService.SetFullScreen(value);
    }

    public void ApplyInterfaceScale()
    {
        var percent = Math.Clamp((int)Math.Round(InterfaceScalePercent / 5) * 5,
            InterfaceScaleSettings.MinimumPercent, InterfaceScaleSettings.MaximumPercent);
        InterfaceScalePercent = percent;
#if ANDROID
        var activity = Platform.CurrentActivity;
        if (activity == null || InterfaceScaleSettings.Read(activity) == percent) return;
        InterfaceScaleSettings.Write(activity, percent);
        MainActivity.RestoreSettingsAfterScale();
        activity.Recreate();
#endif
    }

    [RelayCommand]
    private Task GoBackAsync()
    {
        return Shell.Current.GoToAsync("..");
    }
}
