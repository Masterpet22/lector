using NebulaReader.ViewModels;
using NebulaReader.Services;

namespace NebulaReader.Views;

/// <summary>
/// Pantalla de ajustes del lector y preferencias visuales adaptada a cualquier resolución.
/// </summary>
public partial class SettingsPage : ContentPage
{
    public SettingsViewModel ViewModel { get; }

    public SettingsPage(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
#if ANDROID
        SafeAreaEdges = new Microsoft.Maui.SafeAreaEdges(Microsoft.Maui.SafeAreaRegions.Container);
#endif
        BindingContext = viewModel;
        TextFontPicker.ApplySystemTypeface(SelectedTextFontLabelView);
        TextFontPicker.ApplySystemTypeface(TextPreviewLabel);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ViewModel.ReloadImportedFolders();
        await ViewModel.RefreshCacheUsageAsync();
        await ViewModel.LoadOnlineKeysAsync();
        await ViewModel.LoadIntegrityStatusAsync();
    }

    private void OnToggleMetronVisibilityClicked(object? sender, EventArgs e) =>
        ToggleSecretEntry(MetronTokenEntry, MetronToggleButton, "token de Metron");

    private void OnToggleComicVineVisibilityClicked(object? sender, EventArgs e) =>
        ToggleSecretEntry(ComicVineKeyEntry, ComicVineToggleButton, "clave de Comic Vine");

    private void OnToggleGoogleBooksVisibilityClicked(object? sender, EventArgs e) =>
        ToggleSecretEntry(GoogleBooksKeyEntry, GoogleBooksToggleButton, "clave de Google Books");

    private void OnClearMetronClicked(object? sender, EventArgs e) => ViewModel.MetronToken = string.Empty;
    private void OnClearComicVineClicked(object? sender, EventArgs e) => ViewModel.ComicVineApiKey = string.Empty;
    private void OnClearGoogleBooksClicked(object? sender, EventArgs e) => ViewModel.GoogleBooksApiKey = string.Empty;

    private static void ToggleSecretEntry(Entry entry, Button toggleButton, string fieldName)
    {
        entry.IsPassword = !entry.IsPassword;
        var visible = !entry.IsPassword;
        toggleButton.Text = visible ? "Ocultar" : "Ver";
        SemanticProperties.SetDescription(toggleButton, visible ? $"Ocultar {fieldName}" : $"Mostrar {fieldName}");
    }

    private async void OnClearCacheClicked(object? sender, EventArgs e)
    {
        if (!ViewModel.HasOcrCache)
        {
            await ViewModel.ClearCacheWithOptionsAsync(includeOcrCache: false);
            return;
        }

        var ocrSize = CacheStorageInspector.FormatSize(ViewModel.OcrCacheBytes);
        var chosen = await NebulaDialog.ShowActionSheetAsync(
            this,
            "Borrar caché",
            "Cancelar",
            [
                new NebulaDialogOption(
                    "Solo portadas y temporales",
                    "standard",
                    "Conserva el texto OCR reconocido localmente.",
                    Icon: "nebula_clear_cache.png"),
                new NebulaDialogOption(
                    "Borrar todo (incluir caché OCR)",
                    "all",
                    $"También eliminará {ocrSize} de texto OCR guardado; tendrás que volver a reconocer esos PDF.",
                    Icon: "nebula_trash.png",
                    IsDestructive: true)
            ],
            eyebrow: "LIMPIEZA DE CACHÉ",
            subtitle: ViewModel.CacheUsageSummary,
            icon: "nebula_clear_cache.png");

        if (chosen == "standard")
        {
            await ViewModel.ClearCacheWithOptionsAsync(includeOcrCache: false);
        }
        else if (chosen == "all")
        {
            await ViewModel.ClearCacheWithOptionsAsync(includeOcrCache: true);
        }
    }

    private async void OnRevalidateIntegrityClicked(object sender, EventArgs e) =>
        await ViewModel.RevalidateIntegrityAsync(this);

    private async void OnRegisterFileAssociationsClicked(object sender, EventArgs e)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
#if WINDOWS
            WindowsFileAssociations.Register();
#endif
            await NebulaDialog.ShowAlertAsync(this, "Formatos registrados",
                "Selecciona Nebula Reader en Aplicaciones predeterminadas y asígnale .cbz, .cbr, .pdf y .epub. Tus elecciones actuales se conservan hasta que las cambies.",
                "Continuar", eyebrow: "SISTEMA");
            await Launcher.Default.OpenAsync("ms-settings:defaultapps");
        }
        catch (Exception ex)
        {
            await NebulaDialog.ShowAlertAsync(this, "No se pudieron registrar los formatos", ex.Message, "Aceptar");
        }
    }

    private void OnInterfaceScaleDragCompleted(object sender, EventArgs e) => ViewModel.ApplyInterfaceScale();

    private void OnResetInterfaceScaleClicked(object sender, EventArgs e)
    {
        ViewModel.InterfaceScalePercent = 100;
        ViewModel.ApplyInterfaceScale();
    }

    private void OnResetTextDefaultsClicked(object sender, EventArgs e) => ViewModel.ResetTextDefaults();

    private enum ChoiceKind { TextFont, TextTheme, TextLineSpacing, TextMargins, LayoutMode, PageFitMode, TagLanguage }

    private async void OnTextFontClicked(object sender, EventArgs e) => await ShowChoicesAsync(ChoiceKind.TextFont);
    private async void OnTextThemeClicked(object sender, EventArgs e) => await ShowChoicesAsync(ChoiceKind.TextTheme);
    private async void OnTextLineSpacingClicked(object sender, EventArgs e) => await ShowChoicesAsync(ChoiceKind.TextLineSpacing);
    private async void OnTextMarginsClicked(object sender, EventArgs e) => await ShowChoicesAsync(ChoiceKind.TextMargins);
    private async void OnLayoutModeClicked(object sender, EventArgs e) => await ShowChoicesAsync(ChoiceKind.LayoutMode);
    private async void OnPageFitModeClicked(object sender, EventArgs e) => await ShowChoicesAsync(ChoiceKind.PageFitMode);
    private async void OnTagLanguageClicked(object sender, EventArgs e) => await ShowChoicesAsync(ChoiceKind.TagLanguage);

    private async Task ShowChoicesAsync(ChoiceKind kind)
    {
        var title = kind switch
        {
            ChoiceKind.TextFont => "Fuente inicial",
            ChoiceKind.TextTheme => "Tema de texto",
            ChoiceKind.TextLineSpacing => "Interlineado",
            ChoiceKind.TextMargins => "Márgenes horizontales",
            ChoiceKind.LayoutMode => "Modo de vista",
            ChoiceKind.PageFitMode => "Ajuste de página",
            _ => "Idioma de las etiquetas"
        };

        var options = kind switch
        {
            ChoiceKind.TextFont => ViewModel.TextFontOptions,
            ChoiceKind.TextTheme => ViewModel.TextThemeOptions,
            ChoiceKind.TextLineSpacing => ViewModel.TextLineSpacingOptions,
            ChoiceKind.TextMargins => ViewModel.TextMarginsOptions,
            ChoiceKind.LayoutMode => ViewModel.LayoutModeOptions,
            ChoiceKind.PageFitMode => ViewModel.PageFitModeOptions,
            _ => ViewModel.TagLanguageOptions.Select(option => option.Name).ToArray()
        };
        var selectedIndex = kind switch
        {
            ChoiceKind.TextFont => ViewModel.SelectedTextFontIndex,
            ChoiceKind.TextTheme => ViewModel.SelectedTextThemeIndex,
            ChoiceKind.TextLineSpacing => ViewModel.SelectedTextLineSpacingIndex,
            ChoiceKind.TextMargins => ViewModel.SelectedTextMarginsIndex,
            ChoiceKind.LayoutMode => ViewModel.SelectedLayoutModeIndex,
            ChoiceKind.PageFitMode => ViewModel.SelectedPageFitModeIndex,
            _ => ViewModel.TagLanguageOptions.ToList().IndexOf(ViewModel.SelectedTagLanguage!)
        };

        var dialogOptions = options
            .Select((label, index) => new NebulaDialogOption(
                label,
                index.ToString(),
                FontFamily: kind == ChoiceKind.TextFont
                    ? TextFontCatalog.GetUiFontFamily(TextFontCatalog.FamilyAt(index))
                    : null))
            .ToArray();
        var chosen = await NebulaDialog.ShowActionSheetAsync(
            this,
            title,
            "Cancelar",
            dialogOptions,
            eyebrow: "PREFERENCIAS",
            activeValue: selectedIndex >= 0 ? selectedIndex.ToString() : null);

        if (int.TryParse(chosen, out var index) && index >= 0 && index < options.Count)
            SelectChoice(kind, index);
    }

    private void SelectChoice(ChoiceKind kind, int index)
    {
        switch (kind)
        {
            case ChoiceKind.TextFont:
                ViewModel.SelectedTextFontIndex = index;
                break;
            case ChoiceKind.TextTheme:
                ViewModel.SelectedTextThemeIndex = index;
                break;
            case ChoiceKind.TextLineSpacing:
                ViewModel.SelectedTextLineSpacingIndex = index;
                break;
            case ChoiceKind.TextMargins:
                ViewModel.SelectedTextMarginsIndex = index;
                break;
            case ChoiceKind.LayoutMode:
                ViewModel.SelectedLayoutModeIndex = index;
                break;
            case ChoiceKind.PageFitMode:
                ViewModel.SelectedPageFitModeIndex = index;
                break;
            case ChoiceKind.TagLanguage:
                ViewModel.SelectedTagLanguage = ViewModel.TagLanguageOptions[index];
                break;
        }
    }

    protected override bool OnBackButtonPressed()
    {
        if (NebulaDialog.TryDismissActive()) return true;
        return base.OnBackButtonPressed();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width <= 0 || SettingsContainer == null)
        {
            return;
        }

        var compact = width < 480 || height < 500;
        var contentWidth = Math.Min(680.0, Math.Max(0.0, width - 16.0));
        SettingsContainer.WidthRequest = contentWidth;
        SettingsHeaderContent.WidthRequest = contentWidth;
        SettingsHeaderBar.Padding = compact ? new Thickness(10, 8) : new Thickness(20, 10);
        SettingsContainer.Padding = compact ? new Thickness(10, 10) : new Thickness(20, 18);
        var panelPadding = compact ? new Thickness(14) : new Thickness(20);
        AppearancePanel.Padding = panelPadding;
        TextDefaultsPanel.Padding = panelPadding;
        LayoutPanel.Padding = panelPadding;
        WindowPanel.Padding = panelPadding;
        OnlineTagsPanel.Padding = panelPadding;
        SecurityIntegrityPanel.Padding = panelPadding;
        CachePanel.Padding = panelPadding;
        ImportedFoldersPanel.Padding = panelPadding;
    }
}
