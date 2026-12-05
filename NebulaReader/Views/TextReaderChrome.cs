namespace NebulaReader.Views;

/// <summary>Common reader controls used by reflowed PDF and EPUB pages.</summary>
internal static class TextReaderChrome
{
    private static readonly Color Background = Color.FromArgb("#E60D0B18");
    private static readonly Color Surface = Color.FromArgb("#1C1830");
    private static readonly Color BorderColor = Color.FromArgb("#2A2346");

    public static Button Icon(string image, string description)
    {
        var button = new Button
        {
            ImageSource = image,
            BackgroundColor = Surface,
            BorderColor = BorderColor,
            BorderWidth = 1,
            CornerRadius = 14,
            Padding = 10,
            WidthRequest = 44,
            HeightRequest = 44,
            MinimumWidthRequest = 44,
            MinimumHeightRequest = 44
        };
        SemanticProperties.SetDescription(button, description);
        ToolTipProperties.SetText(button, description);
        return button;
    }

    public static Button Labeled(string text, string image, string description)
    {
        var button = new Button
        {
            Text = text,
            ImageSource = image,
            ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 6),
            FontSize = 12,
            TextColor = Colors.White,
            BackgroundColor = Surface,
            BorderColor = BorderColor,
            BorderWidth = 1,
            CornerRadius = 14,
            Padding = new Thickness(11, 6),
            HeightRequest = 44,
            MinimumHeightRequest = 44
        };
        SemanticProperties.SetDescription(button, description);
        ToolTipProperties.SetText(button, description);
        return button;
    }

    public static Border Header(Label title, params Button[] actions)
    {
        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (var i = 0; i < actions.Length - 1; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.Add(actions[0], 0, 0);
        grid.Add(title, 1, 0);
        for (var i = 1; i < actions.Length; i++) grid.Add(actions[i], i + 1, 0);
        return Bar(grid, new Thickness(10, 6, 10, 4), new Thickness(8, 6));
    }

    public static Border Navigation(Label position, Button previous, Button next, params View[] sliders)
    {
        var stack = new VerticalStackLayout { Spacing = 2 };
        foreach (var slider in sliders) stack.Children.Add(slider);
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        row.Add(previous, 0, 0);
        row.Add(position, 1, 0);
        row.Add(next, 2, 0);
        stack.Children.Add(row);
        return Bar(stack, new Thickness(10, 4, 10, 8), new Thickness(8, 6));
    }

    public static Border Options(params Button[] actions)
    {
        var row = new HorizontalStackLayout { Spacing = 6 };
        foreach (var action in actions) row.Children.Add(action);
        var border = Bar(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = row },
            new Thickness(10, 0, 10, 2), new Thickness(8, 5));
        border.IsVisible = false;
        return border;
    }

    public static void SetSelected(Button button, bool selected, string enabledDescription,
        string disabledDescription)
    {
        var desc = selected ? enabledDescription : disabledDescription;
        button.BackgroundColor = selected ? Color.FromArgb("#62358B") : Surface;
        button.BorderColor = selected ? Color.FromArgb("#C084FC") : BorderColor;
        SemanticProperties.SetDescription(button, desc);
        ToolTipProperties.SetText(button, desc);
    }

    private static Border Bar(View content, Thickness margin, Thickness padding) => new()
    {
        Content = content,
        BackgroundColor = Background,
        Stroke = BorderColor,
        StrokeThickness = 1,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
        Margin = margin,
        Padding = padding
    };
}
