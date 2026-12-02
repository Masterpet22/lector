using NebulaReader.Views;

namespace NebulaReader;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();

        Routing.RegisterRoute(nameof(ReaderPage), typeof(ReaderPage));
        Routing.RegisterRoute(nameof(EpubReaderPage), typeof(EpubReaderPage));
        Routing.RegisterRoute(nameof(PdfAdaptiveReaderPage), typeof(PdfAdaptiveReaderPage));
        Routing.RegisterRoute(nameof(SettingsPage), typeof(SettingsPage));
#if ANDROID
        Loaded += async (_, _) =>
        {
            if (MainActivity.ConsumeSettingsRestore())
                await GoToAsync(nameof(SettingsPage));
        };
#endif
    }
}
