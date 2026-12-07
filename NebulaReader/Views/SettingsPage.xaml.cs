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
        TextPreviewWeb.Loaded += (_, _) => RefreshTextPreviewFont();
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ViewModel.SelectedTextFontIndex) or nameof(ViewModel.DefaultTextSize))
                Dispatcher.Dispatch(RefreshTextPreviewFont);
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ViewModel.ReloadImportedFolders();
        await ViewModel.LoadOnlineKeysAsync();
        await ViewModel.LoadIntegrityStatusAsync();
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

    private void RefreshTextPreviewFont() => TextPreviewWeb.Source = new HtmlWebViewSource
    {
        Html = TextFontPicker.PreviewHtml((Models.TextFontFamily)ViewModel.SelectedTextFontIndex,
            ViewModel.TextPreviewSize)
    };

    private enum ChoiceKind { TextFont, LayoutMode, PageFitMode, TagLanguage }

    private async void OnTextFontClicked(object sender, EventArgs e) => await ShowChoicesAsync(ChoiceKind.TextFont);
    private async void OnLayoutModeClicked(object sender, EventArgs e) => await ShowChoicesAsync(ChoiceKind.LayoutMode);
    private async void OnPageFitModeClicked(object sender, EventArgs e) => await ShowChoicesAsync(ChoiceKind.PageFitMode);
    private async void OnTagLanguageClicked(object sender, EventArgs e) => await ShowChoicesAsync(ChoiceKind.TagLanguage);

    private async Task ShowChoicesAsync(ChoiceKind kind)
    {
        var title = kind switch
        {
            ChoiceKind.TextFont => "Fuente inicial",
            ChoiceKind.LayoutMode => "Modo de vista",
            ChoiceKind.PageFitMode => "Ajuste de página",
            _ => "Idioma de las etiquetas"
        };

        var options = kind switch
        {
            ChoiceKind.TextFont => ViewModel.TextFontOptions,
            ChoiceKind.LayoutMode => ViewModel.LayoutModeOptions,
            ChoiceKind.PageFitMode => ViewModel.PageFitModeOptions,
            _ => ViewModel.TagLanguageOptions.Select(option => option.Name).ToArray()
        };
        var selectedIndex = kind switch
        {
            ChoiceKind.TextFont => ViewModel.SelectedTextFontIndex,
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
        SettingsContainer.WidthRequest = Math.Min(680.0, Math.Max(0.0, width - 16.0));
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
