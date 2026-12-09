using NebulaReader.Services;

namespace NebulaReader.Views;

/// <summary>
/// Barra compacta flotante de lectura en voz alta offline (TTS) compartida por EPUB y PDF adaptable.
/// </summary>
internal sealed class OfflineTtsBar : ContentView, IDisposable
{
    private readonly ContentPage _owner;
    private readonly OfflineTtsController _controller = new();
    private readonly Button _playPauseButton;
    private readonly Button _speedButton;
    private readonly Button _voiceButton;
    private readonly Label _statusLabel;

    public OfflineTtsBar(ContentPage owner)
    {
        _owner = owner;
        IsVisible = false;

        _playPauseButton = CreateActionButton("Leer", "Reproducir o pausar lectura en voz alta");
        _playPauseButton.Clicked += (_, _) => _controller.TogglePlayPause();

        var prev = CreateActionButton("‹", "Párrafo anterior", width: 42);
        prev.Clicked += (_, _) => _controller.PreviousParagraph();

        var next = CreateActionButton("›", "Párrafo siguiente", width: 42);
        next.Clicked += (_, _) => _controller.NextParagraph();

        _speedButton = CreateActionButton("1×", "Cambiar velocidad de lectura (0.75× a 2×)", width: 58);
        _speedButton.Clicked += (_, _) => _controller.CycleSpeed();

        _voiceButton = CreateActionButton("Voz", "Elegir voz local disponible");
        _voiceButton.Clicked += async (_, _) => await ChooseVoiceAsync();

        var close = new Button
        {
            ImageSource = "nebula_close.png",
            WidthRequest = 40,
            HeightRequest = 40,
            MinimumWidthRequest = 40,
            MinimumHeightRequest = 40,
            CornerRadius = 12,
            Padding = 8,
            BackgroundColor = NebulaTheme.ControlSurface,
            BorderColor = NebulaTheme.ControlBorder,
            BorderWidth = 1
        };
        SemanticProperties.SetDescription(close, "Detener y cerrar lectura en voz alta");
        ToolTipProperties.SetText(close, "Cerrar TTS");
        close.Clicked += (_, _) => StopAndHide();

        var controlsRow = new HorizontalStackLayout
        {
            Spacing = 6,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Children = { _playPauseButton, prev, next, _speedButton, _voiceButton, close }
        };

        _statusLabel = new Label
        {
            Text = "Listo para leer en voz alta",
            TextColor = NebulaTheme.TextSecondary,
            FontSize = 11.5,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1
        };

        var stack = new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = controlsRow },
                _statusLabel
            }
        };

        Content = new Border
        {
            Margin = new Thickness(10, 4, 10, 4),
            Padding = new Thickness(10, 6),
            BackgroundColor = NebulaTheme.HudOverlay,
            Stroke = NebulaTheme.NeonPurpleBright,
            StrokeThickness = 1.1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Content = stack
        };

        _controller.StateChanged += (_, _) =>
        {
            MainThread.BeginInvokeOnMainThread(SyncUi);
        };
    }

    public async Task StartReadingAsync(string? text)
    {
        if (!_controller.LoadText(text))
        {
            await NebulaDialog.ShowAlertAsync(_owner, "Sin texto para leer",
                "Esta página o capítulo no contiene texto disponible para lectura en voz alta.", "Cerrar");
            return;
        }
        IsVisible = true;
        _controller.Play();
        SyncUi();
    }

    public void StopAndHide()
    {
        _controller.Stop();
        IsVisible = false;
    }

    private async Task ChooseVoiceAsync()
    {
        var voices = await _controller.GetLocalVoicesAsync();
        if (voices.Count == 0)
        {
            await NebulaDialog.ShowAlertAsync(_owner, "Voces del sistema",
                "No se detectaron voces adicionales instaladas en este dispositivo.", "Cerrar");
            return;
        }

        var options = new List<NebulaDialogOption> { new("Voz predeterminada del sistema", "__default__") };
        foreach (var v in voices.Take(40))
        {
            var label = string.IsNullOrWhiteSpace(v.Country)
                ? $"{v.Name} ({v.Language})"
                : $"{v.Name} ({v.Language}-{v.Country})";
            options.Add(new NebulaDialogOption(label, v.Id ?? label));
        }

        var chosen = await NebulaDialog.ShowActionSheetAsync(
            _owner,
            "Voz local (offline)",
            "Cancelar",
            options,
            eyebrow: "LECTURA EN VOZ ALTA",
            activeValue: _controller.SelectedLocale?.Id ?? "__default__");

        if (string.IsNullOrWhiteSpace(chosen)) return;
        if (chosen == "__default__")
        {
            _controller.SelectVoice(null);
            return;
        }

        var matched = voices.FirstOrDefault(v =>
            string.Equals(v.Id, chosen, StringComparison.Ordinal) ||
            string.Equals(v.Name, chosen, StringComparison.Ordinal));
        _controller.SelectVoice(matched);
    }

    private void SyncUi()
    {
        if (AppLifetime.IsShuttingDown) return;
        _playPauseButton.Text = _controller.IsPlaying ? "Pausar" : "Leer";
        _speedButton.Text = _controller.SpeedLabel;
        _statusLabel.Text = _controller.StatusSummary;
    }

    private static Button CreateActionButton(string text, string description, double width = -1)
    {
        var btn = new Button
        {
            Text = text,
            FontSize = 12,
            HeightRequest = 40,
            MinimumHeightRequest = 40,
            MinimumWidthRequest = width > 0 ? width : 52,
            CornerRadius = 12,
            Padding = width > 0 ? new Thickness(4, 0) : new Thickness(10, 0),
            BackgroundColor = NebulaTheme.ControlSurface,
            BorderColor = NebulaTheme.ControlBorder,
            BorderWidth = 1,
            TextColor = NebulaTheme.TextPrimary
        };
        if (width > 0) btn.WidthRequest = width;
        SemanticProperties.SetDescription(btn, description);
        ToolTipProperties.SetText(btn, description);
        return btn;
    }

    public void Dispose() => _controller.Dispose();
}
