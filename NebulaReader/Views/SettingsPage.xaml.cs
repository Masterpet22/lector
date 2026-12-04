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
    }

    private async void OnRegisterFileAssociationsClicked(object sender, EventArgs e)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
#if WINDOWS
            WindowsFileAssociations.Register();
#endif
            await DisplayAlertAsync("Formatos registrados",
                "Selecciona Nebula Reader en Aplicaciones predeterminadas y asígnale .cbz, .cbr, .pdf y .epub. Tus elecciones actuales se conservan hasta que las cambies.", "Continuar");
            await Launcher.Default.OpenAsync("ms-settings:defaultapps");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("No se pudieron registrar los formatos", ex.Message, "Aceptar");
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

    private enum ChoiceKind { LayoutMode, PageFitMode, TagLanguage }

    private void OnLayoutModeClicked(object sender, EventArgs e) => ShowChoices(ChoiceKind.LayoutMode);
    private void OnPageFitModeClicked(object sender, EventArgs e) => ShowChoices(ChoiceKind.PageFitMode);
    private void OnTagLanguageClicked(object sender, EventArgs e) => ShowChoices(ChoiceKind.TagLanguage);
    private void OnChoiceCancelClicked(object sender, EventArgs e) => CloseChoices();
    private void OnChoiceBackdropTapped(object sender, TappedEventArgs e) => CloseChoices();

    private void ShowChoices(ChoiceKind kind)
    {
        SettingsChoiceTitle.Text = kind switch
        {
            ChoiceKind.LayoutMode => "Modo de vista",
            ChoiceKind.PageFitMode => "Ajuste de página",
            _ => "Idioma de las etiquetas"
        };

        var options = kind switch
        {
            ChoiceKind.LayoutMode => ViewModel.LayoutModeOptions,
            ChoiceKind.PageFitMode => ViewModel.PageFitModeOptions,
            _ => ViewModel.TagLanguageOptions.Select(option => option.Name).ToArray()
        };
        var selectedIndex = kind switch
        {
            ChoiceKind.LayoutMode => ViewModel.SelectedLayoutModeIndex,
            ChoiceKind.PageFitMode => ViewModel.SelectedPageFitModeIndex,
            _ => ViewModel.TagLanguageOptions.ToList().IndexOf(ViewModel.SelectedTagLanguage!)
        };

        SettingsChoiceItems.Children.Clear();
        for (var index = 0; index < options.Count; index++)
        {
            var optionIndex = index;
            var isSelected = index == selectedIndex;
            var cardContent = new Grid
            {
                ColumnDefinitions =
                [
                    new ColumnDefinition { Width = new GridLength(28) },
                    new ColumnDefinition { Width = GridLength.Star }
                ],
                ColumnSpacing = 10
            };
            cardContent.Add(new Label
            {
                Text = isSelected ? "◉" : "○",
                TextColor = Color.FromArgb(isSelected ? "#D884FF" : "#A99FC8"),
                FontSize = 22,
                VerticalTextAlignment = TextAlignment.Center
            }, 0, 0);
            cardContent.Add(new Label
            {
                Text = options[index],
                TextColor = Color.FromArgb("#F5F3FF"),
                FontFamily = "OpenSansSemibold",
                FontSize = 14,
                LineBreakMode = LineBreakMode.WordWrap,
                VerticalTextAlignment = TextAlignment.Center
            }, 1, 0);
            var optionButton = new Button
            {
                BackgroundColor = Colors.Transparent,
                BorderWidth = 0,
                Padding = 0,
                MinimumHeightRequest = 52
            };
            SemanticProperties.SetDescription(optionButton, $"{options[index]}{(isSelected ? ", seleccionado" : string.Empty)}");
            optionButton.Clicked += (_, _) => SelectChoice(kind, optionIndex);
            Grid.SetColumnSpan(optionButton, 2);
            cardContent.Children.Add(optionButton);

            var optionCard = new Border
            {
                BackgroundColor = Color.FromArgb(isSelected ? "#272142" : "#1C1830"),
                Stroke = Color.FromArgb(isSelected ? "#9D4EDD" : "#2A2346"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
                Padding = new Thickness(12, 6),
                MinimumHeightRequest = 52,
                Content = cardContent
            };
            SettingsChoiceItems.Children.Add(optionCard);
        }

        SettingsChoiceOverlay.IsVisible = true;
        _ = SettingsChoiceScroll.ScrollToAsync(0, 0, false);
    }

    private void SelectChoice(ChoiceKind kind, int index)
    {
        switch (kind)
        {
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
        CloseChoices();
    }

    private void CloseChoices() => SettingsChoiceOverlay.IsVisible = false;

    protected override bool OnBackButtonPressed()
    {
        if (!SettingsChoiceOverlay.IsVisible) return base.OnBackButtonPressed();
        CloseChoices();
        return true;
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width <= 0 || SettingsContainer == null)
        {
            return;
        }

        var compact = width < 480 || height < 500;
        SettingsChoiceCard.WidthRequest = Math.Min(540, Math.Max(0, width - 40));
        SettingsChoiceScroll.MaximumHeightRequest = Math.Max(120, Math.Min(360, height - 180));
        SettingsContainer.WidthRequest = Math.Min(680.0, Math.Max(0.0, width - 16.0));
        SettingsContainer.Padding = compact ? new Thickness(10, 10) : new Thickness(20, 18);
        var panelPadding = compact ? new Thickness(14) : new Thickness(20);
        AppearancePanel.Padding = panelPadding;
        LayoutPanel.Padding = panelPadding;
        WindowPanel.Padding = panelPadding;
        OnlineTagsPanel.Padding = panelPadding;
        CachePanel.Padding = panelPadding;
        ImportedFoldersPanel.Padding = panelPadding;
    }
}
