using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NebulaReader.Models;
using NebulaReader.Services;
using SkiaSharp;

namespace NebulaReader.ViewModels;

/// <summary>
/// ViewModel del visor de lectura (CBR, CBZ y PDF) con caché deslizante amplia, precarga prioritaria
/// de páginas y reserva anticipada de espacios para lectura fluida.
/// </summary>
public partial class ReaderViewModel : BaseViewModel, IQueryAttributable
{
    private const int PhoneMaxDecodeDimensionPx = 2400;
    private const int DesktopMaxDecodeDimensionPx = 3600;
    private const int PdfPhoneMaxDecodeDimensionPx = 1440;
    private const int PdfDesktopMaxDecodeDimensionPx = 2000;
    private const int SpaceProbeLookaheadCount = 12;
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
    private readonly SemaphoreSlim _preloadSignal = new(0);
    private readonly ConcurrentDictionary<int, float> _pageAspectRatios = new();
    private readonly object _pageLoadSync = new();
    private readonly HashSet<int> _inFlightPages = new();
    private readonly HashSet<(int PageIndex, int WidthPx)> _inFlightFitBuilds = new();
    private readonly HashSet<int> _bookmarkedPages = new();
    private readonly SemaphoreSlim _thumbnailGate = new(2, 2);
    private readonly SemaphoreSlim _preferencesWriteLock = new(1, 1);
    private readonly ConcurrentDictionary<long, Task<Stream>> _thumbnailTasks = new();
    private CancellationTokenSource? _thumbnailCts;
    private long _nextThumbnailTaskId;
    private int _lastNavigationPage;
    private volatile bool _pdfAspectScanStarted;
    private float _defaultPageAspectRatio = 1.414f;
    private int _lastNavigationDirection = 1;
    private double _viewportWidth;
    private double _viewportHeight;
    private bool _suppressSliderSync;

    public event EventHandler? PageContentReady;

    public ObservableCollection<PageNavigationItem> ThumbnailPages { get; } = new();
    public ObservableCollection<PageNavigationItem> BookmarkPages { get; } = new();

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
    [NotifyPropertyChangedFor(nameof(FilterModeLabel))]
    public partial BookItem? CurrentBook { get; set; }

    public bool IsPdfBook => CurrentBook?.Format == BookFormat.Pdf;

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
    public partial bool IsContinuousVertical { get; set; }

    [ObservableProperty]
    public partial bool IsDoublePageEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsDoublePageActive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LayoutModeIcon))]
    public partial ReaderLayoutMode LayoutMode { get; set; }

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
        ReaderLayoutMode.ContinuousVertical => "nebula_layout_continuous.png",
        _ => "nebula_layout_spread.png"
    };
    public string LayoutModeLabel => LayoutMode switch
    {
        ReaderLayoutMode.SinglePage => "Vista: 1 Pág.",
        ReaderLayoutMode.ContinuousVertical => "Vista: Continua ↓",
        _ => "Vista: Doble"
    };
    public string FitModeLabel => PageFitMode switch
    {
        PageFitMode.FitWidth => "Ajuste: Ancho",
        PageFitMode.FitHeight => "Ajuste: Alto",
        _ => "Ajuste: Auto"
    };
    public string FullScreenButtonLabel => IsFullScreen ? "Ventana" : "Pant. Completa";
    public string FullScreenActionDescription => IsFullScreen ? "Salir de pantalla completa" : "Activar pantalla completa";
    public string FullScreenIcon => IsFullScreen ? "nebula_fullscreen_exit.png" : "nebula_fullscreen_enter.png";
    public string FilterModeLabel => IsPdfBook
        ? (VisualFilter == ReaderVisualFilter.None ? "Entorno: Normal" : "Entorno: Oscuro")
        : VisualFilter switch
    {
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

    public float GetExpectedAspectRatio(int pageIndex)
    {
        return _pageAspectRatios.TryGetValue(pageIndex, out var ratio)
            ? ratio
            : _defaultPageAspectRatio;
    }

    private int _preferredFitWidthPx;

    public void SetPreferredFitWidthPx(int fitWidthPx)
    {
        if (fitWidthPx > 64)
        {
            _preferredFitWidthPx = fitWidthPx;
        }
    }

    public bool TryDrawCachedPage(int pageIndex, Action<SKBitmap> drawAction)
    {
        if (CurrentBook == null || (uint)pageIndex >= (uint)TotalPages)
        {
            return false;
        }

        return _pageCacheService.TryDrawBitmap(CurrentBook.Id, pageIndex, drawAction);
    }

    public bool TryDrawCachedPage(int pageIndex, int? preferredFitWidthPx, Action<SKImage?, SKBitmap> drawAction)
    {
        var book = CurrentBook;
        if (book == null || (uint)pageIndex >= (uint)TotalPages)
        {
            return false;
        }

        var drawn = _pageCacheService.TryDrawPage(book.Id, pageIndex, preferredFitWidthPx, (image, bitmap) =>
        {
            drawAction(image, bitmap);

            // Si en modo CPU la imagen origen es mucho mayor al ancho mostrado, generar copia 1:1 en segundo plano
            if (preferredFitWidthPx is > 64 && bitmap.Width > preferredFitWidthPx.Value * 1.15f)
            {
                ScheduleFittedBitmapCreation(book.Id, pageIndex, preferredFitWidthPx.Value);
            }
        });

        return drawn;
    }

    private void ScheduleFittedBitmapCreation(string bookId, int pageIndex, int targetWidthPx)
    {
        if (targetWidthPx <= 64) return;

        var key = (pageIndex, targetWidthPx);
        lock (_pageLoadSync)
        {
            if (_inFlightFitBuilds.Contains(key)) return;
            _inFlightFitBuilds.Add(key);
        }

        _ = Task.Run(() =>
        {
            try
            {
                using var pin = _pageCacheService.TryPinBitmap(bookId, pageIndex, out var pinnedBitmap);
                if (pin == null || pinnedBitmap == null) return;

                var fitted = CreateFittedBitmapSafe(pinnedBitmap, targetWidthPx);
                if (fitted != null)
                {
                    _pageCacheService.SetFittedBitmap(bookId, pageIndex, fitted, targetWidthPx);
                }
            }
            catch
            {
                // Ignorar si la página fue expulsada antes de completar el reescalado
            }
            finally
            {
                lock (_pageLoadSync)
                {
                    _inFlightFitBuilds.Remove(key);
                }
            }
        });
    }

    private static SKBitmap? CreateFittedBitmapSafe(SKBitmap sourceBitmap, int targetWidthPx)
    {
        if (sourceBitmap.Handle == IntPtr.Zero || sourceBitmap.Width <= targetWidthPx * 1.15f)
        {
            return null;
        }

        var scale = targetWidthPx / (double)sourceBitmap.Width;
        var targetHeight = Math.Max(1, (int)Math.Round(sourceBitmap.Height * scale));
        var info = new SKImageInfo(targetWidthPx, targetHeight, sourceBitmap.ColorType, sourceBitmap.AlphaType);
        return sourceBitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    public void RequestPageLoadIfNeeded(int pageIndex)
    {
        var book = CurrentBook;
        if (book == null || _bookSource == null || (uint)pageIndex >= (uint)TotalPages)
        {
            return;
        }

        var (minKeep, maxKeep) = GetKeepWindowRange(CurrentPageIndex);
        if (pageIndex < minKeep || pageIndex > maxKeep)
        {
            return;
        }

        if (_pageCacheService.ContainsPage(book.Id, pageIndex))
        {
            return;
        }

        SignalPreloadWorker();
    }

    private (int Behind, int Ahead) GetWindowBounds()
    {
        var isPhone = IsPhoneDevice();
        if (IsContinuousVertical)
        {
            return isPhone ? (2, 5) : (3, 7);
        }

        if (IsDoublePageActive)
        {
            return isPhone ? (2, 4) : (2, 5);
        }

        return isPhone ? (1, 3) : (2, 4);
    }

    private (int MinKeep, int MaxKeep) GetKeepWindowRange(int center)
    {
        var (behind, ahead) = GetWindowBounds();
        var maxIdx = Math.Max(0, TotalPages - 1);
        return (Math.Max(0, center - behind), Math.Min(maxIdx, center + ahead));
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

    [RelayCommand]
    private Task NextPageAsync()
    {
        var step = IsDoublePageActive ? 2 : 1;
        return GoToPageAsync(CurrentPageIndex + step);
    }

    [RelayCommand]
    private Task PreviousPageAsync()
    {
        var step = IsDoublePageActive ? 2 : 1;
        return GoToPageAsync(CurrentPageIndex - step);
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
    private Task CycleVisualFilterAsync()
    {
        return ChangeBookPreferencesAsync(p => p.VisualFilter = IsPdfBook
            ? (p.VisualFilter == ReaderVisualFilter.None ? ReaderVisualFilter.NightInvert : ReaderVisualFilter.None)
            : p.VisualFilter switch
        {
            ReaderVisualFilter.None => ReaderVisualFilter.NightInvert,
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

        _preloadLoopCts?.Cancel();
        _preloadLoopCts?.Dispose();
        _preloadLoopCts = null;

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        _pageAspectRatios.Clear();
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

    private void SignalPreloadWorker()
    {
        try
        {
            if (_preloadSignal.CurrentCount == 0)
            {
                _preloadSignal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Señal ya pendiente para procesar el siguiente lote
        }
    }

    private void StartPreloadWorker(BookItem book, IBookSource source, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                var nextBitmapPage = FindNextPageToPreload(book.Id);
                if (nextBitmapPage >= 0)
                {
                    await EnsurePageDecodedAsync(book.Id, source, nextBitmapPage, ct).ConfigureAwait(false);
                }

                // El escaneo completo de proporciones PDF solo hace falta en lectura continua;
                // evitarlo en vista normal/doble elimina contención sobre _renderLock/_renderGate al pasar páginas.
                if (IsContinuousVertical
                    && !_pdfAspectScanStarted
                    && source is ISkiaBookSource skiaSource
                    && AreInitialVisiblePagesCached(book.Id))
                {
                    _pdfAspectScanStarted = true;
                    _ = LoadPdfAspectRatiosAsync(skiaSource, ct);
                }

                if (nextBitmapPage >= 0)
                {
                    continue;
                }

                if (source is not ISkiaBookSource)
                {
                    var probePage = FindNextSpaceToProbe();
                    if (probePage >= 0)
                    {
                        await ProbePageAspectRatioAsync(source, probePage, ct).ConfigureAwait(false);
                        continue;
                    }
                }

                try
                {
                    await _preloadSignal.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }, ct);
    }

    private bool AreInitialVisiblePagesCached(string bookId)
    {
        if (TotalPages <= 0) return true;

        var center = Math.Clamp(CurrentPageIndex, 0, TotalPages - 1);
        if (!_pageCacheService.ContainsPage(bookId, center))
        {
            return false;
        }

        if (IsDoublePageActive && center + 1 < TotalPages && !_pageCacheService.ContainsPage(bookId, center + 1))
        {
            return false;
        }

        return true;
    }

    private async Task LoadPdfAspectRatiosAsync(ISkiaBookSource skiaSource, CancellationToken ct)
    {
        try
        {
            var ratios = await skiaSource.GetPageAspectRatiosAsync(ct).ConfigureAwait(false);
            if (ratios == null || ratios.Length == 0 || ct.IsCancellationRequested)
            {
                return;
            }

            double sum = 0;
            var count = 0;
            for (var i = 0; i < ratios.Length; i++)
            {
                var clamped = Math.Clamp(ratios[i], 0.25f, 4.5f);
                _pageAspectRatios[i] = clamped;
                if (count < 24)
                {
                    sum += clamped;
                    count++;
                }
            }

            if (count > 0)
            {
                _defaultPageAspectRatio = (float)(sum / count);
            }

            RaisePageContentReady();
        }
        catch (OperationCanceledException)
        {
            // Cancelado al cerrar o cambiar libro
        }
        catch
        {
            // Si el PDF no entrega métricas rápidas, se usarán los bitmaps al decodificarse
        }
    }

    private int FindNextPageToPreload(string bookId)
    {
        var total = TotalPages;
        if (total <= 0) return -1;

        var center = Math.Clamp(CurrentPageIndex, 0, total - 1);
        var (minKeep, maxKeep) = GetKeepWindowRange(center);
        var dir = _lastNavigationDirection >= 0 ? 1 : -1;

        if (IsCandidateNeeded(bookId, center)) return center;

        if (IsDoublePageActive && center + 1 <= maxKeep && IsCandidateNeeded(bookId, center + 1))
        {
            return center + 1;
        }

        // Prioriza los próximos 2 pasos en la dirección de lectura antes de rellenar páginas anteriores.
        var maxStep = Math.Max(center - minKeep, maxKeep - center);
        var forwardLead = Math.Min(maxStep, IsDoublePageActive ? 3 : 2);
        for (var step = 1; step <= forwardLead; step++)
        {
            var forward = center + (step * dir);
            if (forward >= minKeep && forward <= maxKeep && IsCandidateNeeded(bookId, forward))
            {
                return forward;
            }
        }

        for (var step = 1; step <= maxStep; step++)
        {
            var forward = center + (step * dir);
            if (forward >= minKeep && forward <= maxKeep && IsCandidateNeeded(bookId, forward))
            {
                return forward;
            }

            var backward = center - (step * dir);
            if (backward >= minKeep && backward <= maxKeep && IsCandidateNeeded(bookId, backward))
            {
                return backward;
            }
        }

        return -1;
    }

    private int FindNextSpaceToProbe()
    {
        var total = TotalPages;
        if (total <= 0) return -1;

        var center = Math.Clamp(CurrentPageIndex, 0, total - 1);
        var (_, maxKeep) = GetKeepWindowRange(center);
        var start = Math.Min(total - 1, maxKeep + 1);
        var end = Math.Min(total - 1, maxKeep + SpaceProbeLookaheadCount);

        for (var i = start; i <= end; i++)
        {
            if (!_pageAspectRatios.ContainsKey(i))
            {
                return i;
            }
        }

        return -1;
    }

    private bool IsCandidateNeeded(string bookId, int pageIndex)
    {
        if (_pageCacheService.ContainsPage(bookId, pageIndex))
        {
            return false;
        }

        lock (_pageLoadSync)
        {
            return !_inFlightPages.Contains(pageIndex);
        }
    }

    private async Task EnsurePageDecodedAsync(
        string bookId,
        IBookSource source,
        int pageIndex,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested || (uint)pageIndex >= (uint)TotalPages)
        {
            return;
        }

        if (_pageCacheService.ContainsPage(bookId, pageIndex))
        {
            return;
        }

        lock (_pageLoadSync)
        {
            if (!_inFlightPages.Add(pageIndex))
            {
                return;
            }
        }

        try
        {
            var isPdf = source is ISkiaBookSource;
            var maxDim = GetPlatformMaxDecodeDimensionPx(isPdf);
            SKBitmap? bitmap = null;

            if (source is ISkiaBookSource skiaSource)
            {
                bitmap = await skiaSource.GetPageBitmapAsync(pageIndex, maxDim, ct).ConfigureAwait(false);
            }
            else
            {
                await using var stream = await source.GetPageStreamAsync(pageIndex, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                bitmap = DecodeAndScaleSafe(stream, maxDim);
            }

            if (bitmap == null) return;

            RecordAspectRatio(pageIndex, bitmap.Width, bitmap.Height);

            // Crea la copia ajustada mientras este método aún posee de forma exclusiva el bitmap,
            // evitando lecturas concurrentes sobre bitmaps ya expulsados/liberados al cambiar de página.
            var preferredWidth = _preferredFitWidthPx;
            SKBitmap? fitted = null;
            if (preferredWidth > 64 && bitmap.Width > preferredWidth * 1.15f)
            {
                fitted = CreateFittedBitmapSafe(bitmap, preferredWidth);
            }

            var (minKeep, maxKeep) = GetKeepWindowRange(CurrentPageIndex);
            _pageCacheService.StoreBitmapInRange(bookId, pageIndex, bitmap, minKeep, maxKeep);
            if (fitted != null)
            {
                _pageCacheService.SetFittedBitmap(bookId, pageIndex, fitted, preferredWidth);
            }

            RaisePageContentReady();
        }
        catch (OperationCanceledException)
        {
            // Ignorar cancelación al cerrar o cambiar libro
        }
        catch
        {
            // Ignorar errores transitorios de precarga fuera de pantalla
        }
        finally
        {
            lock (_pageLoadSync)
            {
                _inFlightPages.Remove(pageIndex);
            }
        }
    }

    private async Task ProbePageAspectRatioAsync(IBookSource source, int pageIndex, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || (uint)pageIndex >= (uint)TotalPages || _pageAspectRatios.ContainsKey(pageIndex))
        {
            return;
        }

        try
        {
            await using var stream = await source.GetPageStreamAsync(pageIndex, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            if (stream.CanSeek) stream.Position = 0;

            using var codec = SKCodec.Create(stream);
            if (codec != null)
            {
                var info = codec.Info;
                if (info.Width > 0 && info.Height > 0)
                {
                    RecordAspectRatio(pageIndex, info.Width, info.Height);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignorar al cerrar o cambiar libro
        }
        catch
        {
            // Ignorar fallo puntual en lectura de cabecera
        }
    }

    private void RecordAspectRatio(int pageIndex, int width, int height)
    {
        if (width <= 0 || height <= 0) return;

        var ratio = Math.Clamp(height / (float)width, 0.25f, 4.5f);
        _pageAspectRatios[pageIndex] = ratio;

        if (_pageAspectRatios.Count <= 16)
        {
            double sum = 0;
            var count = 0;
            foreach (var entry in _pageAspectRatios)
            {
                sum += entry.Value;
                count++;
            }

            if (count > 0)
            {
                _defaultPageAspectRatio = (float)(sum / count);
            }
        }
    }

    private static bool IsPhoneDevice()
    {
        try
        {
            return DeviceInfo.Current.Idiom == DeviceIdiom.Phone;
        }
        catch
        {
            return true;
        }
    }

    private static int GetPlatformMaxDecodeDimensionPx(bool isPdf)
    {
        if (isPdf)
        {
            return IsPhoneDevice()
                ? PdfPhoneMaxDecodeDimensionPx
                : PdfDesktopMaxDecodeDimensionPx;
        }

        return IsPhoneDevice()
            ? PhoneMaxDecodeDimensionPx
            : DesktopMaxDecodeDimensionPx;
    }

    private static SKBitmap? DecodeAndScaleSafe(Stream stream, int maxDecodeDimensionPx)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        using var codec = SKCodec.Create(stream);
        if (codec != null)
        {
            var info = codec.Info;
            var maxSide = Math.Max(info.Width, info.Height);
            if (maxSide > 0)
            {
                var scale = maxSide > maxDecodeDimensionPx
                    ? (float)maxDecodeDimensionPx / maxSide
                    : 1.0f;

                var desired = codec.GetScaledDimensions(scale);
                var decodeInfo = new SKImageInfo(desired.Width, desired.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
                var decodedScaled = SKBitmap.Decode(codec, decodeInfo);
                if (decodedScaled != null)
                {
                    return EnsureMaxDimension(decodedScaled, maxDecodeDimensionPx);
                }
            }
        }

        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        var fallback = SKBitmap.Decode(stream);
        return fallback != null ? EnsureMaxDimension(fallback, maxDecodeDimensionPx) : null;
    }

    private static SKBitmap EnsureMaxDimension(SKBitmap bitmap, int maxDecodeDimensionPx)
    {
        var maxSide = Math.Max(bitmap.Width, bitmap.Height);
        if (maxSide <= maxDecodeDimensionPx)
        {
            return bitmap;
        }

        var scale = maxDecodeDimensionPx / (double)maxSide;
        var targetWidth = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        var targetHeight = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        var info = new SKImageInfo(targetWidth, targetHeight, bitmap.ColorType, bitmap.AlphaType);

        var resized = bitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (resized != null)
        {
            bitmap.Dispose();
            return resized;
        }

        return bitmap;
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
            _settingsService.RightToLeftMangaMode, _settingsService.VisualFilter);
    }

    private void ApplyReaderPreferences(BookReaderPreferences preferences)
    {
        ApplyReaderModes(preferences.LayoutMode, preferences.PageFitMode,
            preferences.RightToLeftManga, preferences.VisualFilter);
    }

    private void ApplyReaderModes(ReaderLayoutMode layout, PageFitMode fit, bool rightToLeft, ReaderVisualFilter filter)
    {
        IsNightMode = filter != ReaderVisualFilter.None;
        VisualFilter = filter;
        IsRightToLeftManga = rightToLeft;
        LayoutMode = layout;
        IsContinuousVertical = LayoutMode == ReaderLayoutMode.ContinuousVertical;
        IsDoublePageEnabled = LayoutMode == ReaderLayoutMode.DoublePage;
        PageFitMode = fit;

        RecalculateDoublePageState();
        OnPropertyChanged(nameof(DirectionModeLabel));
        OnPropertyChanged(nameof(LayoutModeLabel));
        OnPropertyChanged(nameof(FitModeLabel));
        OnPropertyChanged(nameof(FilterModeLabel));
    }

    private BookReaderPreferences CaptureReaderPreferences(string bookId) => new()
    {
        BookId = bookId,
        LayoutMode = LayoutMode,
        PageFitMode = PageFitMode,
        RightToLeftManga = IsRightToLeftManga,
        VisualFilter = VisualFilter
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
            return;
        }

        if (IsDoublePageActive && CurrentPageIndex + 1 < TotalPages)
        {
            PageIndicator = $"Páginas {CurrentPageIndex + 1}-{CurrentPageIndex + 2} / {TotalPages}";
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

    [RelayCommand]
    private async Task ToggleCurrentPageBookmarkAsync()
    {
        var book = CurrentBook;
        if (book == null || TotalPages <= 0) return;
        var page = CurrentPageIndex + 1;
        var add = !_bookmarkedPages.Contains(page);
        await _libraryService.SetBookmarkAsync(book.Id, page, add);
        if (CurrentBook?.Id != book.Id) return;
        if (add) _bookmarkedPages.Add(page);
        else _bookmarkedPages.Remove(page);
        RefreshBookmarkItems();
        UpdateNavigationSelection();
    }

    [RelayCommand]
    private void ShowBookmarks()
    {
        CloseReadingOptions();
        CloseNavigationOverlay();
        IsBookmarkListVisible = true;
        IsNavigationOverlayVisible = true;
    }

    [RelayCommand]
    private void ShowThumbnails()
    {
        if (CurrentBook == null || _bookSource == null || TotalPages <= 0) return;
        CloseReadingOptions();
        CloseNavigationOverlay();
        var source = _bookSource;
        var session = new CancellationTokenSource();
        _thumbnailCts = session;
        for (var page = 1; page <= TotalPages; page++)
        {
            var pageIndex = page - 1;
            ThumbnailPages.Add(new PageNavigationItem
            {
                PageNumber = page,
                IsCurrent = pageIndex == CurrentPageIndex,
                IsBookmarked = _bookmarkedPages.Contains(page),
                ThumbnailSource = ImageSource.FromStream(ct => TrackThumbnailAsync(source, pageIndex, session.Token, ct))
            });
        }
        IsThumbnailGridVisible = true;
        IsNavigationOverlayVisible = true;
    }

    [RelayCommand]
    private void CloseNavigationOverlay()
    {
        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
        _thumbnailCts = null;
        IsNavigationOverlayVisible = false;
        IsThumbnailGridVisible = false;
        IsBookmarkListVisible = false;
        ThumbnailPages.Clear();
    }

    private async Task CloseNavigationOverlayAsync()
    {
        CloseNavigationOverlay();
        await Task.WhenAll(_thumbnailTasks.Values.ToArray());
    }

    private Task<Stream> TrackThumbnailAsync(IBookSource source, int pageIndex, CancellationToken sessionToken, CancellationToken imageToken)
    {
        var id = Interlocked.Increment(ref _nextThumbnailTaskId);
        var task = GenerateThumbnailAsync(source, pageIndex, sessionToken, imageToken);
        _thumbnailTasks[id] = task;
        _ = task.ContinueWith(completed => { _thumbnailTasks.TryRemove(id, out var ignored); }, TaskScheduler.Default);
        return task;
    }

    private async Task<Stream> GenerateThumbnailAsync(IBookSource source, int pageIndex, CancellationToken sessionToken, CancellationToken imageToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(sessionToken, imageToken);
        var ct = linked.Token;
        var entered = false;
        try
        {
            await _thumbnailGate.WaitAsync(ct);
            entered = true;
            ct.ThrowIfCancellationRequested();
            SKBitmap? bitmap;
            if (source is ISkiaBookSource skiaSource)
                bitmap = await skiaSource.GetPageBitmapAsync(pageIndex, 320, ct);
            else
            {
                await using var stream = await source.GetPageStreamAsync(pageIndex, ct);
                bitmap = await Task.Run(() => DecodeAndScaleSafe(stream, 320), ct);
            }
            using (bitmap)
            {
                ct.ThrowIfCancellationRequested();
                if (bitmap == null) return new MemoryStream();
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, 75);
                return data == null ? new MemoryStream() : new MemoryStream(data.ToArray(), writable: false);
            }
        }
        catch (OperationCanceledException)
        {
            return new MemoryStream();
        }
        catch (ObjectDisposedException) when (ct.IsCancellationRequested)
        {
            return new MemoryStream();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"No se pudo generar la miniatura de la página {pageIndex + 1}: {ex}");
            return new MemoryStream();
        }
        finally
        {
            if (entered) _thumbnailGate.Release();
        }
    }

    private void RefreshBookmarkItems()
    {
        BookmarkPages.Clear();
        foreach (var page in _bookmarkedPages.Order())
            BookmarkPages.Add(new PageNavigationItem { PageNumber = page, IsCurrent = page == CurrentPageIndex + 1, IsBookmarked = true });
        OnPropertyChanged(nameof(HasBookmarks));
        UpdateNavigationSelection();
    }

    private void UpdateNavigationSelection()
    {
        var page = CurrentPageIndex + 1;
        IsCurrentPageBookmarked = _bookmarkedPages.Contains(page);
        OnPropertyChanged(nameof(BookmarkButtonLabel));
        if (_lastNavigationPage > 0 && _lastNavigationPage <= ThumbnailPages.Count)
            ThumbnailPages[_lastNavigationPage - 1].IsCurrent = false;
        if (page > 0 && page <= ThumbnailPages.Count)
        {
            ThumbnailPages[page - 1].IsCurrent = true;
            ThumbnailPages[page - 1].IsBookmarked = IsCurrentPageBookmarked;
        }
        _lastNavigationPage = page;
        foreach (var item in BookmarkPages)
            item.IsCurrent = item.PageNumber == page;
    }
}
