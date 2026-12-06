using System.Diagnostics;
using System.Runtime.InteropServices;
using NebulaReader.Services;
using NebulaReader.Views;

namespace NebulaReader;

public partial class App : Application
{
#if WINDOWS
	private const int DwmwaUseImmersiveDarkMode = 20;
	private Microsoft.UI.Xaml.Window? _nativeWindow;
	private bool _windowClosing;

	[DllImport("kernel32.dll")]
	private static extern IntPtr GetCurrentProcess();

	[DllImport("kernel32.dll")]
	private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

	[DllImport("dwmapi.dll")]
	private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

	private static void ApplyWindowsDarkChrome(Microsoft.UI.Xaml.Window nativeWindow)
	{
		try
		{
			var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(nativeWindow);
			if (hwnd != IntPtr.Zero)
			{
				var dark = 1;
				_ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
			}

			if (nativeWindow.Content is Microsoft.UI.Xaml.FrameworkElement rootElement)
				rootElement.RequestedTheme = Microsoft.UI.Xaml.ElementTheme.Dark;

			if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
			{
				var bar = nativeWindow.AppWindow.TitleBar;
				var surface = global::Windows.UI.Color.FromArgb(255, 18, 16, 30);
				var inactiveBg = global::Windows.UI.Color.FromArgb(255, 14, 12, 26);
				var text = global::Windows.UI.Color.FromArgb(255, 245, 243, 255);
				var muted = global::Windows.UI.Color.FromArgb(255, 169, 159, 200);
				var hoverBg = global::Windows.UI.Color.FromArgb(255, 39, 33, 66);
				var pressedBg = global::Windows.UI.Color.FromArgb(255, 124, 58, 237);

				bar.BackgroundColor = surface;
				bar.ForegroundColor = text;
				bar.InactiveBackgroundColor = inactiveBg;
				bar.InactiveForegroundColor = muted;
				bar.ButtonBackgroundColor = surface;
				bar.ButtonForegroundColor = text;
				bar.ButtonHoverBackgroundColor = hoverBg;
				bar.ButtonHoverForegroundColor = global::Windows.UI.Color.FromArgb(255, 255, 255, 255);
				bar.ButtonPressedBackgroundColor = pressedBg;
				bar.ButtonPressedForegroundColor = global::Windows.UI.Color.FromArgb(255, 255, 255, 255);
				bar.ButtonInactiveBackgroundColor = inactiveBg;
				bar.ButtonInactiveForegroundColor = muted;
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write("No se pudo aplicar el tema oscuro a la ventana de Windows", ex);
		}
	}
#endif

	public App()
	{
		InitializeComponent();
		UserAppTheme = AppTheme.Dark;
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		var window = new Window(new AppShell());
#if ANDROID
		var services = Handler?.MauiContext?.Services;
		var integrityService = services?.GetService<IPlayIntegrityService>();
		var integrityCoordinator = services?.GetService<IPlayIntegrityCoordinator>();
		if (integrityService != null || integrityCoordinator != null)
		{
			_ = Task.Run(async () =>
			{
				try
				{
					if (integrityService != null)
						await integrityService.WarmUpAsync().ConfigureAwait(false);
					if (integrityCoordinator != null)
						await integrityCoordinator.TryTriggerBackgroundRefreshIfOnlineAsync().ConfigureAwait(false);
				}
				catch (Exception ex)
				{
					DiagnosticLog.Write("PlayIntegrity: fallo en tarea de precalentamiento/revalidación inicial", ex);
				}
			});
		}
#endif
#if WINDOWS
		window.HandlerChanged += (_, _) =>
		{
			if (window.Handler?.PlatformView is not Microsoft.UI.Xaml.Window nativeWindow ||
				ReferenceEquals(_nativeWindow, nativeWindow)) return;
			_nativeWindow = nativeWindow;
			ApplyWindowsDarkChrome(nativeWindow);
			if (nativeWindow.Content is Microsoft.UI.Xaml.UIElement rootUi)
			{
				rootUi.PreviewKeyDown += (_, keyArgs) =>
				{
					if (keyArgs.Key == global::Windows.System.VirtualKey.Escape && NebulaDialog.TryDismissActive())
						keyArgs.Handled = true;
				};
			}
			nativeWindow.AppWindow.Closing += (_, _) =>
			{
				if (_windowClosing) return;
				_windowClosing = true;
				AppLifetime.BeginShutdown();
				try
				{
					if (window.Page is AppShell shell)
					{
						foreach (var page in shell.Navigation.NavigationStack)
						{
							if (page is ReaderPage readerPage)
								readerPage.PrepareForShutdown();
							else if (page is LibraryPage libraryPage)
								libraryPage.PrepareForShutdown();
						}

						if (shell.CurrentPage is ReaderPage currentReader)
							currentReader.PrepareForShutdown();
						else if (shell.CurrentPage is LibraryPage currentLibrary)
							currentLibrary.PrepareForShutdown();
					}
				}
				catch (Exception ex)
				{
					DiagnosticLog.Write("Error al guardar la lectura antes de cerrar", ex);
					Trace.TraceError("Error al guardar la lectura antes de cerrar: {0}", ex);
				}
			};
			nativeWindow.Closed += (_, _) =>
			{
				AppLifetime.BeginShutdown();
				var watchdog = new Thread(() =>
				{
					Thread.Sleep(800);
					TerminateProcess(GetCurrentProcess(), 0);
				})
				{
					IsBackground = true,
					Name = "NebulaReaderShutdownWatchdog"
				};
				watchdog.Start();
			};
		};
#endif
		return window;
	}
}
