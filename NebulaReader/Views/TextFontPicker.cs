using NebulaReader.Models;

namespace NebulaReader.Views;

/// <summary>Shared visual font chooser for reflowed PDF and EPUB text.</summary>
internal static class TextFontPicker
{
    private static readonly (TextFontFamily Family, string Name)[] Choices =
    [
        (TextFontFamily.Serif, "Serif"),
        (TextFontFamily.SansSerif, "Sin serifas"),
        (TextFontFamily.Monospace, "Monoespaciada")
    ];

    public static string PreviewHtml(TextFontFamily family, double size = 25)
    {
        var cssFamily = family switch
        {
            TextFontFamily.SansSerif => "Arial,Roboto,sans-serif",
            TextFontFamily.Monospace => "Consolas,monospace",
            _ => "Georgia,serif"
        };
        return $"<html><head><meta name='viewport' content='width=device-width,initial-scale=1'>" +
            $"<style>html,body{{margin:0;background:#100c1a;color:white}}body{{padding:3px 12px;font-family:{cssFamily};font-size:{size.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}px}}</style>" +
            "</head><body>El rápido zorro · 123</body></html>";
    }

    public static async Task<TextFontFamily?> ChooseAsync(ContentPage owner, TextFontFamily selected)
    {
        var result = new TaskCompletionSource<TextFontFamily?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stack = new VerticalStackLayout { Spacing = 12, Padding = new Thickness(20) };
        stack.Children.Add(new Label { Text = "Elegir fuente", FontSize = 23, TextColor = Colors.White });
        stack.Children.Add(new Label { Text = "Vista previa · Las fuentes del sistema pueden variar entre Android y Windows.",
            FontSize = 13, TextColor = Color.FromArgb("#B8ACC9") });
        if (owner.Content is not Grid root) return null;
        var overlay = new Grid { BackgroundColor = Color.FromArgb("#E6100C1A"),
            VerticalOptions = LayoutOptions.Fill, HorizontalOptions = LayoutOptions.Fill };
        var card = new Border { BackgroundColor = Color.FromArgb("#100C1A"),
            Stroke = Color.FromArgb("#45315D"), StrokeThickness = 1,
            MaximumWidthRequest = 620, VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(12), Content = new ScrollView { Content = stack } };
        overlay.Children.Add(card);
        Grid.SetRowSpan(overlay, Math.Max(1, root.RowDefinitions.Count));
        Grid.SetColumnSpan(overlay, Math.Max(1, root.ColumnDefinitions.Count));
        void Finish(TextFontFamily? family)
        {
            if (result.TrySetResult(family)) root.Children.Remove(overlay);
        }
        foreach (var choice in Choices)
        {
            var button = new Button { Text = $"{(choice.Family == selected ? "● " : "○ ")}{choice.Name}",
                BackgroundColor = Color.FromArgb(choice.Family == selected ? "#352347" : "#211A31"),
                TextColor = Colors.White };
            SemanticProperties.SetDescription(button, choice.Name + (choice.Family == selected ? ", seleccionada" : ""));
            var sample = new WebView
            {
                Source = new HtmlWebViewSource { Html = PreviewHtml(choice.Family) },
                HeightRequest = 52,
                InputTransparent = true
            };
            button.Clicked += (_, _) => Finish(choice.Family);
            stack.Children.Add(button);
            stack.Children.Add(sample);
        }
        var cancel = new Button { Text = "Cancelar" };
        cancel.Clicked += (_, _) => Finish(null);
        stack.Children.Add(cancel);
        owner.Disappearing += OnDisappearing;
        void OnDisappearing(object? sender, EventArgs args) => Finish(null);
        root.Children.Add(overlay);
        try { return await result.Task; }
        finally { owner.Disappearing -= OnDisappearing; }
    }
}
