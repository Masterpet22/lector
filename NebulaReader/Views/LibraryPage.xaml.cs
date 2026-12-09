using System.ComponentModel;
using Microsoft.Maui.Dispatching;
using NebulaReader.Models;
using NebulaReader.Services;
using NebulaReader.ViewModels;

namespace NebulaReader.Views;

/// <summary>
/// Pantalla principal de la biblioteca: ciclo de vida, coordinación de navegación,
/// notificaciones y fachada unificada de diálogos.
/// </summary>
public partial class LibraryPage : ContentPage
{
    private int _libraryViewMode = LibraryViewModeCatalog.Grid;
    private int _firstVisibleLibraryItem;
    private int _firstVisibleScrollRow;
    private int _lastVisibleLibraryItem;
    private bool _restoringLibraryPosition;
    private bool _initialLoadStarted;
    private int _notificationVersion;
    private bool _showingCardRows = true;
    private int _cardColumns = 1;
    private CancellationTokenSource? _tagDownloadCts;
    private readonly ExternalDocumentOpenService _externalDocuments;
    private readonly IPlayIntegrityRemediationFlow _integrityRemediation;

    public LibraryViewModel ViewModel { get; }

    public LibraryPage(
        LibraryViewModel viewModel,
        ExternalDocumentOpenService externalDocuments,
        IPlayIntegrityRemediationFlow integrityRemediation)
    {
        _externalDocuments = externalDocuments;
        _integrityRemediation = integrityRemediation;
        ViewModel = viewModel;
        InitializeComponent();
#if ANDROID
        SafeAreaEdges = new Microsoft.Maui.SafeAreaEdges(Microsoft.Maui.SafeAreaRegions.Container);
        LibraryRootGrid.SafeAreaEdges = Microsoft.Maui.SafeAreaEdges.None;
#endif
        var storedV2 = AppPreferences.Get(LibraryViewModeCatalog.PreferenceKey, -1);
        if (storedV2 >= 0)
        {
            _libraryViewMode = LibraryViewModeCatalog.Clamp(storedV2);
        }
        else
        {
            var legacy = AppPreferences.Get(LibraryViewModeCatalog.LegacyPreferenceKey, -1);
            _libraryViewMode = legacy >= 0
                ? LibraryViewModeCatalog.MigrateLegacyMode(legacy)
                : LibraryViewModeCatalog.Grid;
            AppPreferences.Set(LibraryViewModeCatalog.PreferenceKey, _libraryViewMode);
        }
        LibraryViewLabel.Text = LibraryViewModeCatalog.Options[_libraryViewMode];
        BindingContext = ViewModel;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        var collectionPointer = new PointerGestureRecognizer();
        collectionPointer.PointerMoved += OnSelectionPointerMoved;
        collectionPointer.PointerReleased += OnSelectionPointerReleased;
        LibraryCollection.GestureRecognizers.Add(collectionPointer);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        UpdateAdaptiveLayout(Width, Height);
#if WINDOWS
        AttachSelectionKeyboard();
#endif

        if (BindingContext is not LibraryViewModel vm || AppLifetime.IsShuttingDown) return;
        if (_initialLoadStarted)
        {
            _restoringLibraryPosition = true;
            await vm.RefreshAfterReturnAsync();
            if (AppLifetime.IsShuttingDown) return;
            RestoreLibraryPosition();
            _externalDocuments.AttachShell(Shell.Current);
            return;
        }
        _initialLoadStarted = true;

        try
        {
            _restoringLibraryPosition = true;
            StartupLoadingStatus.Text = "Cargando biblioteca...";
            await vm.LoadLibraryCommand.ExecuteAsync(null);
            if (AppLifetime.IsShuttingDown) return;
            RestoreLibraryPosition();
        }
        finally
        {
            if (!AppLifetime.IsShuttingDown)
            {
                StartupLoadingOverlay.IsVisible = false;
            }
        }
        if (AppLifetime.IsShuttingDown) return;
        _externalDocuments.AttachShell(Shell.Current);
        if (!_externalDocuments.HasPendingRequests)
            _ = RunBackgroundStartupSyncAsync(vm);
    }

    private async Task RunBackgroundStartupSyncAsync(LibraryViewModel vm)
    {
        try
        {
            await vm.SynchronizeLibraryAsync();
            if (!AppLifetime.IsShuttingDown && !string.IsNullOrWhiteSpace(vm.ImportSummary))
                ShowSyncNotification(vm.ImportSummary);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("Error en sincronización inicial en segundo plano", ex);
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        StopTransientActivities();
    }

    public void PrepareForShutdown()
    {
        StopTransientActivities();
        ViewModel.PrepareForShutdown();
    }

    private void StopTransientActivities()
    {
        _tagDownloadCts?.Cancel();
        CancelPendingHold();
        _dragSelecting = false;
        StopSelectionAutoScroll();
        ReleaseSelectionPointer();
#if WINDOWS
        DetachSelectionKeyboard();
#endif
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        UpdateAdaptiveLayout(width, height);
    }

    protected override bool OnBackButtonPressed()
    {
        if (NebulaDialog.TryDismissActive()) return true;
        if (ViewModel.IsSelectionMode)
        {
            ViewModel.ClearSelection();
            return true;
        }
        if (BindingContext is LibraryViewModel vm && vm.IsLibrarySelected && vm.IsInsideGroup)
        {
            vm.ExitGroupCommand.Execute(null);
            return true;
        }

        if (BindingContext is LibraryViewModel { IsLibrarySelected: true } library)
        {
            library.ShowHomeCommand.Execute(null);
            return true;
        }

        return base.OnBackButtonPressed();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LibraryViewModel.SearchText) or
            nameof(LibraryViewModel.SelectedFormatIndex) or
            nameof(LibraryViewModel.SelectedStatusIndex) or
            nameof(LibraryViewModel.SelectedTagFilter) or
            nameof(LibraryViewModel.SelectedShelfFilter) or
            nameof(LibraryViewModel.FavoritesOnly) or
            nameof(LibraryViewModel.SelectedSortIndex) or
            nameof(LibraryViewModel.IsSortDescending) or
            nameof(LibraryViewModel.SelectedGroupingIndex) or
            nameof(LibraryViewModel.ActiveGroupTitle))
        {
            _firstVisibleLibraryItem = 0;
            _restoringLibraryPosition = true;
            RestoreLibraryPosition();
        }
        else if (e.PropertyName == nameof(LibraryViewModel.IsHomeSelected))
        {
            _restoringLibraryPosition = true;
            Dispatcher.Dispatch(() =>
            {
                if (!AppLifetime.IsShuttingDown) UpdateContentLayout(GetVisibleContentWidth(Width));
            });
            RestoreLibraryPosition();
        }
        else if (e.PropertyName == nameof(LibraryViewModel.IsSelectionMode) && !ViewModel.IsSelectionMode)
        {
            _selectionAnchorIndex = -1;
        }
    }

    private void OnLibraryScrolled(object sender, ItemsViewScrolledEventArgs e)
    {
        if (e.FirstVisibleItemIndex >= 0) _firstVisibleScrollRow = e.FirstVisibleItemIndex;
        if (e.LastVisibleItemIndex >= 0) _lastVisibleLibraryItem = e.LastVisibleItemIndex;
        if (!_restoringLibraryPosition && ViewModel.IsLibrarySelected && e.FirstVisibleItemIndex >= 0)
            _firstVisibleLibraryItem = e.FirstVisibleItemIndex;
    }

    private void RestoreLibraryPosition()
    {
        if (!ViewModel.IsLibrarySelected) return;
        var itemCount = _showingCardRows ? ViewModel.DisplayRows.Count : ViewModel.DisplayItems.Count;
        if (itemCount == 0)
        {
            _restoringLibraryPosition = false;
            return;
        }

        var index = Math.Min(_firstVisibleLibraryItem, itemCount - 1);
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80), () =>
        {
            if (AppLifetime.IsShuttingDown) return;
            var visibleCount = _showingCardRows ? ViewModel.DisplayRows.Count : ViewModel.DisplayItems.Count;
            if (ViewModel.IsLibrarySelected && visibleCount > index)
            {
                if (index == 0)
                    ScrollLibraryToTop();
                else
                    LibraryCollection.ScrollTo(index, position: ScrollToPosition.Start, animate: false);
            }

            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(120), () =>
                _restoringLibraryPosition = false);
        });
    }

    private async void OnAddClicked(object sender, EventArgs e)
    {
        if (ViewModel.IsBusy)
        {
            // Antes se ignoraba el clic sin aviso mientras la biblioteca se cargaba o revisaba.
            ShowSyncNotification(ViewModel.IsImporting
                ? "Espera a que termine la revisión de la biblioteca o cancélala para añadir documentos."
                : "Espera a que termine la operación en curso para añadir documentos.");
            return;
        }

        var action = await NebulaDialog.ShowActionSheetAsync(this, "Añadir a la biblioteca", "Cancelar", destruction: null,
            buttons: ["Abrir archivo", "Escanear carpeta"]);
        switch (action)
        {
            case "Abrir archivo":
                await ViewModel.OpenFileCommand.ExecuteAsync(null);
                ShowSyncNotification(ViewModel.StatusMessage);
                break;
            case "Escanear carpeta":
                await ViewModel.ImportFolderCommand.ExecuteAsync(null);
                ShowSyncNotification(ViewModel.StatusMessage);
                break;
        }
    }

    private async void OnRefreshLibraryClicked(object sender, EventArgs e)
    {
        if (ViewModel.IsBusy) return;
        await ViewModel.SynchronizeLibraryAsync();
        ShowSyncNotification(ViewModel.ImportSummary);
    }

    private void ShowSyncNotification(string message)
    {
        if (AppLifetime.IsShuttingDown || string.IsNullOrWhiteSpace(message)) return;

        var version = ++_notificationVersion;
        LibrarySyncNotificationText.Text = message;
        LibrarySyncNotification.IsVisible = true;
        Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(5), () =>
        {
            if (!AppLifetime.IsShuttingDown && version == _notificationVersion)
                LibrarySyncNotification.IsVisible = false;
        });
    }

    private async void OnManagementClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new ManagementPage(ViewModel));
    }
}
