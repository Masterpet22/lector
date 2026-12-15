using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NebulaReader.Models;
using NebulaReader.Services;

namespace NebulaReader.ViewModels;

/// <summary>
/// ViewModel del visor de lectura (CBR, CBZ y PDF): estado de lectura, preferencias por libro,
/// carga/cierre de fuente y persistencia de progreso.
/// La precarga/decodificación reside en ReaderViewModel.Preload.cs y las miniaturas/marcadores en ReaderViewModel.Navigation.cs.
/// </summary>
public partial class ReaderViewModel : BaseViewModel, IQueryAttributable
{
    private static readonly TimeSpan ProgressPersistDebounce = TimeSpan.FromMilliseconds(750);

    private readonly ILibraryService _libraryService;
    private readonly IPageCacheService _pageCacheService;
    private readonly IBookSourceFactory _bookSourceFactory;
    private readonly IReaderSettingsService _settingsService;
    private readonly IOrientationService _orientationService;
    private readonly IFullScreenService _fullScreenService;

    private IBookSource? _bookSource;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _preloadLoopCts;
    private CancellationTokenSource? _persistDebounceCts;
    private Task? _persistDebounceTask;
    private readonly SemaphoreSlim _preferencesWriteLock = new(1, 1);
    private int _lastNavigationDirection = 1;
    private double _viewportWidth;
    private double _viewportHeight;
    private bool _suppressSliderSync;
    private ReadingSessionTracker? _sessionTracker;
    private IReadOnlyList<ReadingSession> _readingSessions = Array.Empty<ReadingSession>();

    public event EventHandler? PageContentReady;

    public ObservableCollection<PageNavigationItem> ThumbnailPages { get; } = new();
    public ObservableCollection<PageNavigationItem> BookmarkPages { get; } = new();
    public ObservableCollection<PdfOutlineItem> OutlineItems { get; } = new();

    public bool HasPdfOutline => OutlineItems.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreferencesScopeLabel))]
    public partial bool HasBookPreferences { get; set; }

    [ObservableProperty]
    public partial bool IsBookPreferencesReady { get; set; }

    public string PreferencesScopeLabel => HasBookPreferences ? "Ajustes de este libro" : "Valores generales en uso";

    [ObservableProperty]
    public partial bool IsThumbnailGridVisible { get; set; }

    [ObservableProperty]
    public partial bool IsBookmarkListVisible { get; set; }

    [ObservableProperty]
    public partial bool IsOutlineListVisible { get; set; }

    [ObservableProperty]
    public partial bool IsNavigationOverlayVisible { get; set; }

    [ObservableProperty]
    public partial bool IsReadingOptionsVisible { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BookmarkButtonLabel))]
    [NotifyPropertyChangedFor(nameof(BookmarkIcon))]
    public partial bool IsCurrentPageBookmarked { get; set; }

    public string BookmarkButtonLabel => IsCurrentPageBookmarked ? "Quitar marcador" : "Guardar marcador";
    public string BookmarkIcon => IsCurrentPageBookmarked ? "nebula_bookmark_remove.png" : "nebula_bookmark_add.png";
    public bool HasBookmarks => BookmarkPages.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPdfBook))]
    [NotifyPropertyChangedFor(nameof(SupportsVisualAnnotations))]
    [NotifyPropertyChangedFor(nameof(FilterModeLabel))]
    public partial BookItem? CurrentBook { get; set; }

    public bool IsPdfBook => CurrentBook?.Format == BookFormat.Pdf;
    public bool SupportsVisualAnnotations => CurrentBook?.Format.IsVisualReaderFormat() == true;

    [ObservableProperty]
    public partial int CurrentPageIndex { get; set; }

    [ObservableProperty]
    public partial int TotalPages { get; set; }

    [ObservableProperty]
    public partial int CurrentPageNumber { get; set; } = 1;

    [ObservableProperty]
    public partial int SliderMaximum { get; set; } = 2;

    [ObservableProperty]
    public partial string PageIndicator { get; set; } = "Página 0 / 0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEstimatedRemaining))]
    public partial string? EstimatedRemainingText { get; set; }

    public bool HasEstimatedRemaining => !string.IsNullOrWhiteSpace(EstimatedRemainingText);

    [ObservableProperty]
    public partial bool IsHudVisible { get; set; } = true;

    [ObservableProperty]
    public partial bool IsReadingLocked { get; set; }

    [ObservableProperty]
    public partial bool IsUnlockButtonVisible { get; set; }

    [ObservableProperty]
    public partial bool IsRotationLocked { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadingDirectionIcon))]
    [NotifyPropertyChangedFor(nameof(PreviousVisualLabel))]
    [NotifyPropertyChangedFor(nameof(NextVisualLabel))]
    public partial bool IsRightToLeftManga { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviousVisualLabel))]
    [NotifyPropertyChangedFor(nameof(NextVisualLabel))]
    public partial bool IsContinuousVertical { get; set; } = true;

    [ObservableProperty]
    public partial bool IsDoublePageEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsDoublePageActive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverSoloLabel))]
    public partial bool IsCoverSoloInDoublePage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SmartCropLabel))]
    public partial bool IsSmartCropMarginsEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreserveImagesLabel))]
    public partial bool IsPreserveImagesInFilterEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LayoutModeIcon))]
    public partial ReaderLayoutMode LayoutMode { get; set; } = ReaderLayoutMode.ContinuousVertical;

    [ObservableProperty]
    public partial PageFitMode PageFitMode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullScreenButtonLabel))]
    [NotifyPropertyChangedFor(nameof(FullScreenIcon))]
    [NotifyPropertyChangedFor(nameof(FullScreenActionDescription))]
    public partial bool IsFullScreen { get; set; }

    [ObservableProperty]
    public partial bool IsNightMode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterModeIcon))]
    public partial ReaderVisualFilter VisualFilter { get; set; }

    public bool CanScrubPages => TotalPages > 1;
    public bool IsVolumeButtonNavigationEnabled => _settingsService.VolumeButtonNavigationEnabled;
    public string RotationLockLabel => IsRotationLocked ? "Rot. Fija" : "Rot. Libre";
    public string DirectionModeLabel => IsRightToLeftManga ? "Manga (D→I)" : "Cómic (I→D)";
    public string PreviousVisualLabel => IsRightToLeftManga && !IsContinuousVertical ? "Siguiente" : "Anterior";
    public string NextVisualLabel => IsRightToLeftManga && !IsContinuousVertical ? "Anterior" : "Siguiente";
    public string ReadingDirectionIcon => IsRightToLeftManga ? "nebula_direction_manga.png" : "nebula_direction_comic.png";
    public string LayoutModeIcon => LayoutMode switch
    {
        ReaderLayoutMode.SinglePage => "nebula_layout_single.png",
        ReaderLayoutMode.DoublePage => "nebula_layout_spread.png",
        _ => "nebula_layout_continuous.png"
    };
    public string LayoutModeLabel => LayoutMode switch
    {
        ReaderLayoutMode.SinglePage => "Vista: 1 Pág.",
        ReaderLayoutMode.DoublePage => "Vista: Doble",
        _ => "Vista: Continua ↓"
    };
    public string FitModeLabel => PageFitMode switch
    {
        PageFitMode.FitWidth => "Ajuste: Ancho",
        PageFitMode.FitHeight => "Ajuste: Alto",
        _ => "Ajuste: Auto"
    };
    public string CoverSoloLabel => IsCoverSoloInDoublePage ? "Portada individual: Sí" : "Portada individual: No";
    public string SmartCropLabel => IsSmartCropMarginsEnabled ? "Recortar márgenes: Sí" : "Recortar márgenes: No";
    public string PreserveImagesLabel => IsPreserveImagesInFilterEnabled ? "Imágenes: Sin filtro" : "Imágenes: Con filtro";
    public string FullScreenButtonLabel => IsFullScreen ? "Ventana" : "Pant. Completa";
    public string FullScreenActionDescription => IsFullScreen ? "Salir de pantalla completa" : "Activar pantalla completa";
    public string FullScreenIcon => IsFullScreen ? "nebula_fullscreen_exit.png" : "nebula_fullscreen_enter.png";
    public string FilterModeIcon => VisualFilter == ReaderVisualFilter.NightInvert
        ? "nebula_filter_light.png"
        : "nebula_filter_night.png";
    public string FilterModeLabel => IsPdfBook
        ? VisualFilter switch
        {
            ReaderVisualFilter.OledWarmDim => "Tema: Atenuado OLED",
            ReaderVisualFilter.NightInvert => "Tema: Oscuro",
            _ => "Tema: Normal"
        }
        : VisualFilter switch
        {
            ReaderVisualFilter.OledWarmDim => "Filtro: Atenuado OLED",
            ReaderVisualFilter.NightInvert => "Filtro: Nocturno",
            ReaderVisualFilter.Sepia => "Filtro: Sepia",
            _ => "Filtro: Normal"
        };

    public ReaderViewModel(
        ILibraryService libraryService,
        IPageCacheService pageCacheService,
        IBookSourceFactory bookSourceFactory,
        IReaderSettingsService settingsService,
        IOrientationService orientationService,
        IFullScreenService fullScreenService)
    {
        _libraryService = libraryService;
        _pageCacheService = pageCacheService;
        _bookSourceFactory = bookSourceFactory;
        _settingsService = settingsService;
        _orientationService = orientationService;
        _fullScreenService = fullScreenService;

        Title = "Lector";
        SyncFromSettings();
        IsFullScreen = _fullScreenService.IsFullScreen;
        _settingsService.SettingsChanged += OnSettingsChanged;
        _fullScreenService.FullScreenChanged += OnFullScreenChanged;
    }

    private void OnFullScreenChanged(object? sender, bool enabled)
    {
        if (AppLifetime.IsShuttingDown) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!AppLifetime.IsShuttingDown) IsFullScreen = enabled;
        });
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("Book", out var value) && value is BookItem book)
        {
            IsReadingLocked = false;
            IsUnlockButtonVisible = false;
            CloseNavigationOverlay();
            CloseReadingOptions();
            _bookmarkedPages.Clear();
            OutlineItems.Clear();
            OnPropertyChanged(nameof(HasPdfOutline));
            _lastNavigationPage = 0;
            RefreshBookmarkItems();
            IsBookPreferencesReady = false;
            HasBookPreferences = false;
            SyncFromSettings();
            CurrentBook = book;
            Title = book.Title;
            TotalPages = book.TotalPages;
            SliderMaximum = Math.Max(2, TotalPages);
            OnPropertyChanged(nameof(CanScrubPages));

            SetPageIndexCore(Math.Max(0, book.CurrentPage - 1));
            _ = LoadBookSourceAsync(book);
        }
    }

    public void UpdateViewportSize(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        _viewportWidth = width;
        _viewportHeight = height;
        RecalculateDoublePageState();
    }

    public Task GoToPageAsync(int pageIndex)
    {
        UpdateActivePage(pageIndex, raiseCanvasInvalidate: true);
        return Task.CompletedTask;
    }

    public void SyncContinuousPage(int pageIndex)
    {
        UpdateActivePage(pageIndex, raiseCanvasInvalidate: false);
    }

    private void UpdateActivePage(int pageIndex, bool raiseCanvasInvalidate)
    {
        if (CurrentBook == null || TotalPages <= 0) return;

        var clamped = Math.Clamp(pageIndex, 0, TotalPages - 1);
        if (clamped != CurrentPageIndex && CurrentBook.Format == BookFormat.Pdf)
        {
            CurrentBook.PdfTextOffset = 0;
            CurrentBook.PdfScrollFraction = 0;
        }
        if (clamped == CurrentPageIndex && _pageCacheService.ContainsPage(CurrentBook.Id, clamped))
        {
            return;
        }

        _lastNavigationDirection = clamped >= CurrentPageIndex ? 1 : -1;
        SetPageIndexCore(clamped);
        _sessionTracker?.RecordActivity(clamped + 1, (double)(clamped + 1) / TotalPages);
        UpdateNavigationSelection();

        var (minKeep, maxKeep) = GetKeepWindowRange(CurrentPageIndex);
        _pageCacheService.EvictOutsideRange(CurrentBook.Id, minKeep, maxKeep);
        if (raiseCanvasInvalidate)
        {
            RaisePageContentReady();
        }
        SignalPreloadWorker();
        ScheduleDebouncedProgressPersist();
    }

    public PageSpread GetCurrentSpread()
    {
        if (!IsDoublePageActive || TotalPages <= 0)
        {
            return new PageSpread(Math.Clamp(CurrentPageIndex, 0, Math.Max(0, TotalPages - 1)), null);
        }

        return DoublePageSpreadPlanner.ResolveSpread(
            CurrentPageIndex,
            TotalPages,
            IsCoverSoloInDoublePage,
            TryGetKnownAspectRatio);
    }

    [RelayCommand]
    private Task NextPageAsync()
    {
        if (IsDoublePageActive)
        {
            var next = DoublePageSpreadPlanner.GetNextSpreadStart(
                CurrentPageIndex, TotalPages, IsCoverSoloInDoublePage, TryGetKnownAspectRatio);
            return GoToPageAsync(next);
        }

        return GoToPageAsync(CurrentPageIndex + 1);
    }

    [RelayCommand]
    private Task PreviousPageAsync()
    {
        if (IsDoublePageActive)
        {
            var prev = DoublePageSpreadPlanner.GetPreviousSpreadStart(
                CurrentPageIndex, TotalPages, IsCoverSoloInDoublePage, TryGetKnownAspectRatio);
            return GoToPageAsync(prev);
        }

        return GoToPageAsync(CurrentPageIndex - 1);
    }

    [RelayCommand]
    private Task GoNextVisualAsync()
    {
        // En modo Manga (D→I), avanzar físicamente por el borde izquierdo / botón visual sigue la lógica de lectura
        return IsRightToLeftManga && !IsContinuousVertical
            ? PreviousPageAsync()
            : NextPageAsync();
    }

    [RelayCommand]
    private Task GoPreviousVisualAsync()
    {
        return IsRightToLeftManga && !IsContinuousVertical
            ? NextPageAsync()
            : PreviousPageAsync();
    }

    [RelayCommand]
    private void ToggleHud()
    {
        if (IsReadingLocked) return;
        IsHudVisible = !IsHudVisible;
    }

    [RelayCommand]
    private void LockReading()
    {
        CloseReadingOptions();
        CloseNavigationOverlay();
        IsHudVisible = false;
        IsUnlockButtonVisible = false;
        IsReadingLocked = true;
    }

    [RelayCommand]
    private void UnlockReading()
    {
        IsReadingLocked = false;
        IsUnlockButtonVisible = false;
        IsHudVisible = true;
    }

    [RelayCommand]
    private void ShowReadingOptions()
    {
        CloseNavigationOverlay();
        IsReadingOptionsVisible = true;
        IsHudVisible = true;
    }

    [RelayCommand]
    private void CloseReadingOptions()
    {
        IsReadingOptionsVisible = false;
    }

    [RelayCommand]
    private void ToggleRotationLock()
    {
        var next = !IsRotationLocked;
        _orientationService.SetRotationLocked(next);
        IsRotationLocked = next;
        OnPropertyChanged(nameof(RotationLockLabel));
    }

    [RelayCommand]
    private async Task CloseReaderAsync()
    {
        CloseReadingOptions();
        await CloseNavigationOverlayAsync();
        _persistDebounceCts?.Cancel();
        _persistDebounceCts?.Dispose();
        _persistDebounceCts = null;
        if (_persistDebounceTask != null)
        {
            try
            {
                await _persistDebounceTask;
            }
            catch (OperationCanceledException)
            {
            }
            _persistDebounceTask = null;
        }
        await PersistProgressAsync();
        if (_sessionTracker?.BuildSession() is { } session)
        {
            try { await _libraryService.RecordReadingSessionAsync(session); } catch { }
        }
        _sessionTracker = null;

        _preloadLoopCts?.Cancel();
        _preloadLoopCts?.Dispose();
        _preloadLoopCts = null;

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        _pageAspectRatios.Clear();
        _smartCropRects.Clear();
        _pdfImageRegions.Clear();
        _thumbnailCache.Clear();
        _defaultPageAspectRatio = 1.414f;
        _pdfAspectScanStarted = false;

        var sourceToDispose = _bookSource;
        _bookSource = null;

        if (IsRotationLocked)
        {
            _orientationService.SetRotationLocked(false);
            IsRotationLocked = false;
            OnPropertyChanged(nameof(RotationLockLabel));
        }

        var bookIdToClear = CurrentBook?.Id;

        if (!AppLifetime.IsShuttingDown && Shell.Current != null)
        {
            await Shell.Current.GoToAsync("..");
        }

        if (bookIdToClear != null)
        {
            _pageCacheService.ClearBook(bookIdToClear);
        }

        if (sourceToDispose != null)
        {
            _ = Task.Run(sourceToDispose.Dispose);
        }
    }

    public void SaveProgressForShutdown()
    {
        _persistDebounceCts?.Cancel();
        _preloadLoopCts?.Cancel();
        _loadCts?.Cancel();
        _pdfImageRegions.Dispose();
        _fullScreenService.FullScreenChanged -= OnFullScreenChanged;
        _settingsService.SettingsChanged -= OnSettingsChanged;

        if (CurrentBook != null)
        {
            _libraryService.UpdateProgressSynchronously(new ReadingProgress
            {
                BookId = CurrentBook.Id,
                CurrentPage = CurrentPageIndex + 1,
                TotalPages = TotalPages,
                PdfTextOffset = CurrentBook.Format == BookFormat.Pdf ? CurrentBook.PdfTextOffset : 0,
                PdfScrollFraction = CurrentBook.Format == BookFormat.Pdf ? CurrentBook.PdfScrollFraction : 0,
                UpdatedAtUtc = DateTime.UtcNow
            });
        }
    }

    public async Task OnSliderPageSelectedAsync(int pageNumber1Based)
    {
        if (_suppressSliderSync || TotalPages <= 0) return;
        await GoToPageAsync(pageNumber1Based - 1);
    }

    private async Task LoadBookSourceAsync(BookItem book)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        _preloadLoopCts?.Cancel();
        _preloadLoopCts?.Dispose();
        _preloadLoopCts = new CancellationTokenSource();
        var preloadCt = _preloadLoopCts.Token;

        _pageAspectRatios.Clear();
        _smartCropRects.Clear();
        _pdfImageRegions.Clear();
        _thumbnailCache.Clear();
        _defaultPageAspectRatio = 1.414f;
        _pdfAspectScanStarted = false;

        IsBusy = true;
        try
        {
            await CloseNavigationOverlayAsync();
            var preferences = await _libraryService.GetReaderPreferencesAsync(book.Id, ct);
            if (ct.IsCancellationRequested || CurrentBook?.Id != book.Id) return;
            HasBookPreferences = preferences != null;
            if (preferences != null) ApplyReaderPreferences(preferences);
            else SyncFromSettings();
            IsBookPreferencesReady = true;
            _bookSource?.Dispose();
            _bookSource = null;

            if (string.IsNullOrWhiteSpace(book.FilePath))
            {
                return;
            }

            var source = await _bookSourceFactory.CreateAsync(book.FilePath, ct);
            if (ct.IsCancellationRequested)
            {
                source.Dispose();
                return;
            }

            _bookSource = source;
            TotalPages = source.PageCount;
            book.TotalPages = source.PageCount;
            SliderMaximum = Math.Max(2, TotalPages);
            OnPropertyChanged(nameof(CanScrubPages));

            var targetIndex = TotalPages > 0
                ? Math.Clamp(CurrentPageIndex, 0, TotalPages - 1)
                : 0;
            SetPageIndexCore(targetIndex);
            var bookmarks = await _libraryService.GetBookmarkedPagesAsync(book.Id, ct);
            if (ct.IsCancellationRequested || CurrentBook?.Id != book.Id) return;
            _bookmarkedPages.Clear();
            foreach (var page in bookmarks.Where(page => page >= 1 && page <= TotalPages))
                _bookmarkedPages.Add(page);
            RefreshBookmarkItems();

            StartPreloadWorker(book, source, preloadCt);
            _readingSessions = await _libraryService.GetReadingSessionsAsync(null, ct);
            _sessionTracker = new ReadingSessionTracker(book.Id, targetIndex + 1, LibraryBrowseService.GetProgress(book));
            UpdateIndicator();
            if (book.Format == BookFormat.Pdf)
            {
                _ = LoadPdfOutlineInBackgroundAsync(book, ct);
            }
            RaisePageContentReady();
            // Registrar también una apertura sin cambio de página para ordenar las lecturas recientes.
            await PersistProgressAsync();
        }
        catch (OperationCanceledException)
        {
            // Cancelación normal al cambiar de libro o salir del visor
        }
        catch (Exception ex)
        {
            PageIndicator = $"Error al cargar: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ScheduleDebouncedProgressPersist()
    {
        _persistDebounceCts?.Cancel();
        _persistDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _persistDebounceCts = cts;
        var ct = cts.Token;

        _persistDebounceTask = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(ProgressPersistDebounce, ct).ConfigureAwait(false);
                if (!ct.IsCancellationRequested)
                {
                    await PersistProgressAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Reemplazado por una navegación más reciente
            }
        }, ct);
    }

    private void RecalculateDoublePageState()
    {
        var active = LayoutMode == ReaderLayoutMode.DoublePage;

        if (IsDoublePageActive != active)
        {
            IsDoublePageActive = active;
            UpdateIndicator();
        }

        OnPropertyChanged(nameof(LayoutModeLabel));
        SignalPreloadWorker();
        RaisePageContentReady();
    }

    private void SetPageIndexCore(int pageIndex)
    {
        CurrentPageIndex = pageIndex;

        _suppressSliderSync = true;
        try
        {
            CurrentPageNumber = TotalPages > 0 ? pageIndex + 1 : 1;
        }
        finally
        {
            _suppressSliderSync = false;
        }

        UpdateIndicator();
    }

    private void UpdateIndicator()
    {
        if (TotalPages <= 0)
        {
            PageIndicator = "Sin páginas disponibles";
            EstimatedRemainingText = null;
            return;
        }

        if (CurrentBook is { } book)
        {
            var probe = new BookItem
            {
                Id = book.Id,
                Format = book.Format,
                CurrentPage = CurrentPageIndex + 1,
                TotalPages = TotalPages
            };
            EstimatedRemainingText = ReadingStatsService.FormatRemainingTime(
                ReadingStatsService.EstimateRemainingTime(probe, _readingSessions));
        }

        if (IsDoublePageActive)
        {
            var spread = GetCurrentSpread();
            if (spread.SecondaryPageIndex is { } second)
            {
                PageIndicator = $"Páginas {spread.PrimaryPageIndex + 1}-{second + 1} / {TotalPages}";
                return;
            }
            PageIndicator = $"Página {spread.PrimaryPageIndex + 1} / {TotalPages}";
            return;
        }

        PageIndicator = $"Página {CurrentPageIndex + 1} / {TotalPages}";
    }

    private void RaisePageContentReady()
    {
        if (AppLifetime.IsShuttingDown) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!AppLifetime.IsShuttingDown) PageContentReady?.Invoke(this, EventArgs.Empty);
        });
    }

    private Task PersistProgressAsync()
    {
        if (CurrentBook == null) return Task.CompletedTask;
        return _libraryService.UpdateProgressAsync(new ReadingProgress
        {
            BookId = CurrentBook.Id,
            CurrentPage = CurrentPageIndex + 1,
            TotalPages = TotalPages,
            PdfTextOffset = CurrentBook.Format == BookFormat.Pdf ? CurrentBook.PdfTextOffset : 0,
            PdfScrollFraction = CurrentBook.Format == BookFormat.Pdf ? CurrentBook.PdfScrollFraction : 0,
            UpdatedAtUtc = DateTime.UtcNow
        });
    }
}
