using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using NebulaReader.Services;
using NebulaReader.ViewModels;
using NebulaReader.Views;
using SkiaSharp.Views.Maui.Controls.Hosting;

namespace NebulaReader;

/// <summary>
/// Punto de configuración principal de .NET MAUI y contenedor de inyección de dependencias.
/// </summary>
public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseSkiaSharp()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                fonts.AddFont("Literata-Regular.ttf", "Literata");
                fonts.AddFont("Merriweather-Regular.ttf", "Merriweather");
                fonts.AddFont("Inter-Regular.ttf", "Inter");
                fonts.AddFont("AtkinsonHyperlegible-Regular.ttf", "AtkinsonHyperlegible");
                fonts.AddFont("OpenDyslexic-Regular.otf", "OpenDyslexic");
                fonts.AddFont("JetBrainsMono-Regular.ttf", "JetBrainsMono");
            });

        TextFontCatalog.FontAssetLoader = LoadBundledFontBytes;

#if WINDOWS
        builder.ConfigureLifecycleEvents(events => events.AddWindows(windows =>
            windows.OnLaunched((app, args) => WindowsFileActivation.Initialize())));
#endif

#if ANDROID
        // Elimina los márgenes internos (insetTop/insetBottom) de MaterialButton para evitar
        // que los botones se vean recortados verticalmente o comprimidos en resoluciones móviles.
        Microsoft.Maui.Handlers.ButtonHandler.Mapper.AppendToMapping("ZeroVerticalInset", (handler, view) =>
        {
            if (handler.PlatformView is Google.Android.Material.Button.MaterialButton materialButton)
            {
                materialButton.InsetTop = 0;
                materialButton.InsetBottom = 0;
            }
        });
#endif

        // Servicios compartidos (Singleton)
        builder.Services.AddSingleton<IBookSourceFactory, BookSourceFactory>();
        builder.Services.AddSingleton<ExternalDocumentOpenService>();
        builder.Services.AddSingleton(_ =>
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("NebulaReader/2.1 (metadata lookup)");
            return client;
        });
        builder.Services.AddSingleton<IOnlineTagService, OnlineTagService>();
        builder.Services.AddSingleton<IOnlineTagSettings, OnlineTagSettings>();
        builder.Services.AddSingleton<ITagLocalizationService, TagLocalizationService>();
        builder.Services.AddSingleton<ILibraryDatabase, LibraryDatabase>();
        builder.Services.AddSingleton<ICoverThumbnailService, CoverThumbnailService>();
        builder.Services.AddSingleton<ILibraryService, LibraryService>();
        builder.Services.AddSingleton<ILibraryBackupService, LibraryBackupService>();
        builder.Services.AddSingleton<IFilePickerService, FilePickerService>();
        builder.Services.AddSingleton<IImportedFolderStore, ImportedFolderStore>();
        builder.Services.AddSingleton<LibrarySyncService>();
        builder.Services.AddSingleton<IPageCacheService, PageCacheService>();
        builder.Services.AddSingleton<IReaderSettingsService, ReaderSettingsService>();
        builder.Services.AddSingleton<IOrientationService, OrientationService>();
        builder.Services.AddSingleton<IFullScreenService, FullScreenService>();
        builder.Services.AddSingleton(PlayIntegrityConfig.Default);
        builder.Services.AddSingleton<IPlayIntegrityService, PlayIntegrityService>();
        builder.Services.AddSingleton<IPlayIntegrityCacheStore, SecureStoragePlayIntegrityCacheStore>();
        builder.Services.AddSingleton<IPlayIntegrityConnectivity, MauiPlayIntegrityConnectivity>();
        builder.Services.AddSingleton<IPlayIntegrityBackendClient, PlayIntegrityBackendClient>();
        builder.Services.AddSingleton<IPlayIntegrityCoordinator>(sp => new PlayIntegrityCoordinator(
            sp.GetRequiredService<IPlayIntegrityService>(),
            sp.GetRequiredService<IPlayIntegrityBackendClient>(),
            sp.GetRequiredService<IPlayIntegrityCacheStore>(),
            sp.GetRequiredService<IPlayIntegrityConnectivity>(),
            appVersionProvider: () => $"{AppInfo.Current.VersionString}+{AppInfo.Current.BuildString}",
            deviceIdProvider: PlayIntegrityBackendClient.GetOrCreateAnonymousInstallId,
            log: DiagnosticLog.Write));
        builder.Services.AddSingleton<IPlayIntegrityRemediationFlow, PlayIntegrityRemediationFlow>();

        // ViewModels (Transient)
        builder.Services.AddTransient<LibraryViewModel>();
        builder.Services.AddTransient<ReaderViewModel>();
        builder.Services.AddTransient<SettingsViewModel>();

        // Páginas / Vistas (Transient)
        builder.Services.AddTransient<LibraryPage>();
        builder.Services.AddTransient<ReaderPage>();
        builder.Services.AddTransient<EpubReaderPage>();
        builder.Services.AddTransient<PdfAdaptiveReaderPage>();
        builder.Services.AddSingleton<PdfOcrService>();
        builder.Services.AddTransient<SettingsPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }

    private static byte[]? LoadBundledFontBytes(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        try
        {
#if ANDROID
            using var stream = Android.App.Application.Context.Assets?.Open(fileName);
            if (stream == null) return null;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
#elif WINDOWS
            var direct = Path.Combine(AppContext.BaseDirectory, fileName);
            if (File.Exists(direct)) return File.ReadAllBytes(direct);
            var nested = Path.Combine(AppContext.BaseDirectory, "Resources", "Fonts", fileName);
            if (File.Exists(nested)) return File.ReadAllBytes(nested);
            return null;
#else
            return null;
#endif
        }
        catch
        {
            return null;
        }
    }
}
