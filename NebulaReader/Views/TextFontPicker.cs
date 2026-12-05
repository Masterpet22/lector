using NebulaReader.Models;
using NebulaReader.Services;

namespace NebulaReader.Views;

/// <summary>Shared dropdown font chooser with a single live preview sample and Apply/Cancel actions.</summary>
internal static class TextFontPicker
{
    public static string PreviewHtml(TextFontFamily family, double size = 22) =>
        TextFontCatalog.BuildPreviewHtml(family, size);

    public static async Task<TextFontFamily?> ChooseAsync(ContentPage owner, TextFontFamily activeFamily)
    {
        if (owner.Content is not Grid root) return null;
        var result = new TaskCompletionSource<TextFontFamily?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingFamily = activeFamily;

        var title = new Label
        {
            Text = "Elegir fuente",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            TextColor = Colors.White,
            VerticalTextAlignment = TextAlignment.Center
        };
        var closeBtn = new Button
        {
            ImageSource = "nebula_close.png",
            WidthRequest = 40,
            HeightRequest = 40,
            MinimumWidthRequest = 40,
            MinimumHeightRequest = 40,
            CornerRadius = 12,
            Padding = 8,
            BackgroundColor = Color.FromArgb("#211C35"),
            BorderColor = Color.FromArgb("#3A2F5E"),
            BorderWidth = 1
        };
        SemanticProperties.SetDescription(closeBtn, "Cerrar selector de fuente");
        ToolTipProperties.SetText(closeBtn, "Cancelar");

        var headerRow = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 8
        };
        headerRow.Add(title, 0, 0);
        headerRow.Add(closeBtn, 1, 0);

        var activeHint = new Label
        {
            FontSize = 12,
            TextColor = Color.FromArgb("#D884FF")
        };

        var pickerItems = TextFontCatalog.Options
            .Select(opt => opt.Family == activeFamily ? $"{opt.DisplayName} (activa)" : opt.DisplayName)
            .ToList();
        var picker = new Picker
        {
            Title = "Familia de fuente",
            ItemsSource = pickerItems,
            SelectedIndex = TextFontCatalog.IndexOf(activeFamily),
            TextColor = Colors.White,
            TitleColor = Color.FromArgb("#B8ACC9"),
            BackgroundColor = Colors.Transparent,
            HorizontalOptions = LayoutOptions.Fill,
            HeightRequest = 44,
            MinimumHeightRequest = 44
        };
        SemanticProperties.SetDescription(picker,
            $"Familia de fuente, opción activa: {TextFontCatalog.GetDisplayName(activeFamily)}");

        var chevron = new Image
        {
            Source = "nebula_chevron_down.png",
            WidthRequest = 18,
            HeightRequest = 18,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true
        };
        var pickerGrid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 6
        };
        pickerGrid.Add(picker, 0, 0);
        pickerGrid.Add(chevron, 1, 0);
        var pickerBorder = new Border
        {
            BackgroundColor = Color.FromArgb("#1C1830"),
            Stroke = Color.FromArgb("#3A2F5E"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(10, 2),
            Content = pickerGrid
        };

        var previewLabel = new Label
        {
            Text = "Muestra de texto",
            FontSize = 12,
            TextColor = Color.FromArgb("#B8ACC9")
        };
        var sampleWeb = new WebView
        {
            HeightRequest = 86,
            BackgroundColor = Color.FromArgb("#161224"),
            InputTransparent = true
        };
        var sampleBorder = new Border
        {
            BackgroundColor = Color.FromArgb("#161224"),
            Stroke = Color.FromArgb("#2F274D"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = 0,
            Content = sampleWeb
        };

        var note = new Label
        {
            Text = "Las fuentes del sistema pueden variar entre Android y Windows.",
            FontSize = 11,
            TextColor = Color.FromArgb("#9C92B8")
        };

        var cancelBtn = new Button
        {
            Text = "Cancelar",
            FontSize = 13,
            HeightRequest = 44,
            MinimumHeightRequest = 44,
            CornerRadius = 12,
            BackgroundColor = Color.FromArgb("#211C35"),
            BorderColor = Color.FromArgb("#3A2F5E"),
            BorderWidth = 1.2,
            TextColor = Colors.White
        };
        SemanticProperties.SetDescription(cancelBtn, "Cancelar y conservar la fuente anterior");
        cancelBtn.Focused += (_, _) => { cancelBtn.BorderColor = Colors.White; cancelBtn.BorderWidth = 2; };
        cancelBtn.Unfocused += (_, _) => { cancelBtn.BorderColor = Color.FromArgb("#3A2F5E"); cancelBtn.BorderWidth = 1.2; };

        var applyBtn = new Button
        {
            Text = "Aplicar",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            HeightRequest = 44,
            MinimumHeightRequest = 44,
            CornerRadius = 12,
            BackgroundColor = Color.FromArgb("#B026FF"),
            BorderColor = Color.FromArgb("#D884FF"),
            BorderWidth = 1.2,
            TextColor = Colors.White
        };
        SemanticProperties.SetDescription(applyBtn, "Aplicar la fuente seleccionada");
        applyBtn.Focused += (_, _) => { applyBtn.BorderColor = Colors.White; applyBtn.BorderWidth = 2; };
        applyBtn.Unfocused += (_, _) => { applyBtn.BorderColor = Color.FromArgb("#D884FF"); applyBtn.BorderWidth = 1.2; };

        void SyncPreview(TextFontFamily candidate)
        {
            pendingFamily = candidate;
            var candidateName = TextFontCatalog.GetDisplayName(candidate);
            var activeName = TextFontCatalog.GetDisplayName(activeFamily);
            activeHint.Text = candidate == activeFamily
                ? $"● Opción activa: {activeName}"
                : $"Vista previa: {candidateName} · Activa: {activeName}";
            SemanticProperties.SetDescription(picker,
                $"Familia de fuente, seleccionada para vista previa: {candidateName}. Opción activa: {activeName}");
            SemanticProperties.SetDescription(sampleBorder,
                $"Muestra de texto en fuente {candidateName}");
            sampleWeb.Source = new HtmlWebViewSource { Html = PreviewHtml(candidate) };
        }

        picker.SelectedIndexChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0)
                SyncPreview(TextFontCatalog.FamilyAt(picker.SelectedIndex));
        };
        SyncPreview(activeFamily);

        var actionsRow = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 10
        };
        actionsRow.Add(cancelBtn, 0, 0);
        actionsRow.Add(applyBtn, 1, 0);

        var stack = new VerticalStackLayout
        {
            Spacing = 10,
            Padding = new Thickness(16),
            Children = { headerRow, activeHint, pickerBorder, previewLabel, sampleBorder, note, actionsRow }
        };

        var overlay = new Grid
        {
            ZIndex = 40,
            BackgroundColor = Color.FromArgb("#D908070E"),
            Padding = new Thickness(16),
            VerticalOptions = LayoutOptions.Fill,
            HorizontalOptions = LayoutOptions.Fill
        };
        var card = new Border
        {
            BackgroundColor = Color.FromArgb("#12101E"),
            Stroke = Color.FromArgb("#9D4EDD"),
            StrokeThickness = 1.5,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 20 },
            MaximumWidthRequest = 480,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center,
            Shadow = new Shadow { Brush = Color.FromArgb("#B026FF"), Offset = new Point(0, 8), Radius = 24, Opacity = 0.32f },
            Content = stack
        };
        card.GestureRecognizers.Add(new TapGestureRecognizer());
        var backdrop = new ContentView { BackgroundColor = Colors.Transparent };
        overlay.Children.Add(backdrop);
        overlay.Children.Add(card);
        Grid.SetRowSpan(overlay, Math.Max(1, root.RowDefinitions.Count));
        Grid.SetColumnSpan(overlay, Math.Max(1, root.ColumnDefinitions.Count));

        void SyncCardWidth()
        {
            var w = overlay.Width > 0 ? overlay.Width : owner.Width;
            if (w > 0) card.WidthRequest = Math.Min(480, Math.Max(260, w - 32));
        }
        overlay.SizeChanged += (_, _) => SyncCardWidth();

        IDisposable? dismissReg = null;
        void Finish(TextFontFamily? chosen)
        {
            dismissReg?.Dispose();
            dismissReg = null;
            if (result.TrySetResult(chosen)) root.Children.Remove(overlay);
        }

        var backdropTap = new TapGestureRecognizer();
        backdropTap.Tapped += (_, _) => Finish(null);
        backdrop.GestureRecognizers.Add(backdropTap);
        closeBtn.Clicked += (_, _) => Finish(null);
        cancelBtn.Clicked += (_, _) => Finish(null);
        applyBtn.Clicked += (_, _) => Finish(pendingFamily);
        picker.Focused += (_, _) => { pickerBorder.Stroke = Color.FromArgb("#D884FF"); pickerBorder.StrokeThickness = 1.8; };
        picker.Unfocused += (_, _) => { pickerBorder.Stroke = Color.FromArgb("#3A2F5E"); pickerBorder.StrokeThickness = 1; };

        owner.Disappearing += OnDisappearing;
        void OnDisappearing(object? sender, EventArgs args) => Finish(null);
        dismissReg = NebulaDialog.DismissCoordinator.Push(() => MainThread.BeginInvokeOnMainThread(() => Finish(null)));
        root.Children.Add(overlay);
        SyncCardWidth();
#if WINDOWS
        owner.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(45), () =>
        {
            if (!result.Task.IsCompleted) picker.Focus();
        });
#endif
        try { return await result.Task; }
        finally
        {
            owner.Disappearing -= OnDisappearing;
            dismissReg?.Dispose();
            dismissReg = null;
        }
    }
}
