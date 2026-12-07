using NebulaReader.Models;
using NebulaReader.Services;

namespace NebulaReader.Views;

/// <summary>Shared dropdown font chooser with a single live preview sample and Apply/Cancel actions.</summary>
internal static class TextFontPicker
{
#if ANDROID
    private static readonly Lazy<Android.Graphics.Typeface?> CachedSerif = new(() =>
        LoadSystemFont("/system/fonts/NotoSerif-Regular.ttf", Android.Graphics.Typeface.Serif, "serif"));
    private static readonly Lazy<Android.Graphics.Typeface?> CachedSansSerif = new(() =>
        Android.Graphics.Typeface.SansSerif ?? Android.Graphics.Typeface.Create("sans-serif", Android.Graphics.TypefaceStyle.Normal));
    private static readonly Lazy<Android.Graphics.Typeface?> CachedMonospace = new(() =>
        LoadSystemFont("/system/fonts/DroidSansMono.ttf", Android.Graphics.Typeface.Monospace, "monospace"));

    private static Android.Graphics.Typeface? LoadSystemFont(string systemPath, Android.Graphics.Typeface? builtin, string cssName)
    {
        try
        {
            if (File.Exists(systemPath))
                return Android.Graphics.Typeface.CreateFromFile(systemPath);
        }
        catch { }
        return builtin ?? Android.Graphics.Typeface.Create(cssName, Android.Graphics.TypefaceStyle.Normal);
    }
#endif

    public static void ApplySystemTypeface(Label label)
    {
#if ANDROID
        void ApplyNow()
        {
            if (label.Handler?.PlatformView is not Android.Widget.TextView textView)
                return;

            var baseTypeface = label.FontFamily switch
            {
                "serif" => CachedSerif.Value,
                "sans-serif" => CachedSansSerif.Value,
                "monospace" => CachedMonospace.Value,
                _ => null
            };
            if (baseTypeface == null) return;

            var style = label.FontAttributes switch
            {
                FontAttributes.Bold => Android.Graphics.TypefaceStyle.Bold,
                FontAttributes.Italic => Android.Graphics.TypefaceStyle.Italic,
                FontAttributes.Bold | FontAttributes.Italic => Android.Graphics.TypefaceStyle.BoldItalic,
                _ => Android.Graphics.TypefaceStyle.Normal
            };
            var typeface = style == Android.Graphics.TypefaceStyle.Normal
                ? baseTypeface
                : Android.Graphics.Typeface.Create(baseTypeface, style);

            textView.SetTypeface(typeface, style);
            textView.Post(() =>
            {
                textView.SetTypeface(typeface, style);
                textView.Invalidate();
            });
        }

        label.HandlerChanged += (_, _) => ApplyNow();
        label.Loaded += (_, _) => ApplyNow();
        label.SizeChanged += (_, _) => ApplyNow();
        label.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(Label.FontFamily) or nameof(Label.FontAttributes))
                ApplyNow();
        };
        ApplyNow();
#endif
    }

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

        var optionsList = new VerticalStackLayout { Spacing = 8 };
        var optionCards = new List<(TextFontFamily Family, Border Card, Label Indicator, Label Status, Button Hit)>();
        var syncPreviewAction = new Action<TextFontFamily>(_ => { });

        foreach (var opt in TextFontCatalog.Options)
        {
            var family = opt.Family;
            var indicator = new Label
            {
                Text = "◉",
                TextColor = Color.FromArgb("#D884FF"),
                FontSize = 18,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center,
                InputTransparent = true
            };
            var nameLabel = new Label
            {
                Text = opt.DisplayName,
                TextColor = Color.FromArgb("#F5F3FF"),
                FontFamily = TextFontCatalog.GetUiFontFamily(family),
                FontSize = 15,
                VerticalTextAlignment = TextAlignment.Center,
                InputTransparent = true
            };
            ApplySystemTypeface(nameLabel);
            var statusLabel = new Label
            {
                TextColor = Color.FromArgb("#D884FF"),
                FontFamily = "OpenSansSemibold",
                FontSize = 11.5,
                FontAttributes = FontAttributes.Bold,
                VerticalTextAlignment = TextAlignment.Center,
                InputTransparent = true
            };
            var rowGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(new GridLength(24)),
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 10,
                VerticalOptions = LayoutOptions.Center
            };
            rowGrid.Add(indicator, 0, 0);
            rowGrid.Add(nameLabel, 1, 0);
            rowGrid.Add(statusLabel, 2, 0);

            var hitButton = new Button
            {
                BackgroundColor = Colors.Transparent,
                BorderWidth = 0,
                Padding = 0,
                Margin = new Thickness(-14, -10),
                MinimumHeightRequest = 48,
                CornerRadius = 12
            };
            var optionCard = new Border
            {
                BackgroundColor = Color.FromArgb("#1C1830"),
                Stroke = Color.FromArgb("#2A2346"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
                Padding = new Thickness(14, 10),
                MinimumHeightRequest = 48
            };
            var wrapper = new Grid();
            wrapper.Children.Add(hitButton);
            wrapper.Children.Add(rowGrid);
            optionCard.Content = wrapper;

            hitButton.Clicked += (_, _) => syncPreviewAction(family);
            hitButton.Focused += (_, _) =>
            {
                optionCard.BackgroundColor = Color.FromArgb("#272142");
                optionCard.Stroke = Color.FromArgb("#D884FF");
                optionCard.StrokeThickness = 2;
            };
            hitButton.Unfocused += (_, _) => syncPreviewAction(pendingFamily);

            optionsList.Children.Add(optionCard);
            optionCards.Add((family, optionCard, indicator, statusLabel, hitButton));
        }

        var previewLabel = new Label
        {
            Text = "Muestra de texto",
            FontSize = 12,
            TextColor = Color.FromArgb("#B8ACC9")
        };
        var sampleWeb = new WebView
        {
            HeightRequest = 86,
            BackgroundColor = Color.FromArgb("#1C1830"),
            InputTransparent = true
        };
        var sampleBorder = new Border
        {
            BackgroundColor = Color.FromArgb("#1C1830"),
            Stroke = Color.FromArgb("#2A2346"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = 2,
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
            foreach (var entry in optionCards)
            {
                var isSelected = entry.Family == candidate;
                var isCurrent = entry.Family == activeFamily;
                entry.Card.BackgroundColor = isSelected ? Color.FromArgb("#272142") : Color.FromArgb("#1C1830");
                entry.Card.Stroke = isSelected ? Color.FromArgb("#9D4EDD") : Color.FromArgb("#2A2346");
                entry.Card.StrokeThickness = isSelected ? 1.5 : 1;
                entry.Indicator.Opacity = isSelected ? 1 : 0.2;
                entry.Status.Text = isSelected ? (isCurrent ? "Activa" : "Vista previa") : (isCurrent ? "Actual" : string.Empty);
                var entryName = TextFontCatalog.GetDisplayName(entry.Family);
                SemanticProperties.SetDescription(entry.Hit,
                    isSelected ? $"Fuente {entryName}, seleccionada" : $"Elegir fuente {entryName}");
            }
            SemanticProperties.SetDescription(sampleBorder,
                $"Muestra de texto en fuente {candidateName}");
            sampleWeb.Source = new HtmlWebViewSource { Html = PreviewHtml(candidate) };
        }

        syncPreviewAction = SyncPreview;
        SyncPreview(activeFamily);

        var actionsRow = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 10
        };
        actionsRow.Add(cancelBtn, 0, 0);
        actionsRow.Add(applyBtn, 1, 0);

        var optionsScroll = new ScrollView
        {
            MaximumHeightRequest = 240,
            Content = optionsList
        };

        var stack = new VerticalStackLayout
        {
            Spacing = 10,
            Padding = new Thickness(16),
            Children = { headerRow, activeHint, optionsScroll, previewLabel, sampleBorder, note, actionsRow }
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

        owner.Disappearing += OnDisappearing;
        void OnDisappearing(object? sender, EventArgs args) => Finish(null);
        dismissReg = NebulaDialog.DismissCoordinator.Push(() => MainThread.BeginInvokeOnMainThread(() => Finish(null)));
        root.Children.Add(overlay);
        SyncCardWidth();
#if WINDOWS
        owner.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(45), () =>
        {
            if (result.Task.IsCompleted) return;
            var activeOption = optionCards.FirstOrDefault(entry => entry.Family == activeFamily);
            (activeOption.Hit ?? applyBtn).Focus();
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
