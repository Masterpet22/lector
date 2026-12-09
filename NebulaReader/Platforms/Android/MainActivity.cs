using Android.App;
using Android.Content;
using Android.Content.PM;
using AndroidX.AppCompat.App;
using NebulaReader.Services;

namespace NebulaReader;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataSchemes = ["content", "file"], DataMimeTypes = ["application/pdf", "application/epub+zip", "application/vnd.comicbook+zip",
        "application/vnd.comicbook-rar", "application/vnd.comicbook+rar", "application/x-cbz", "application/x-cbr",
        "application/x-cb7", "application/x-7z-compressed", "application/vnd.comicbook+7z",
        "application/x-cbt", "application/x-tar",
        "application/zip", "application/x-zip-compressed", "application/vnd.rar", "application/x-rar", "application/x-rar-compressed"])]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataSchemes = ["content", "file"], DataHost = "*", DataMimeType = "application/octet-stream",
    DataPathPatterns = [".*\\.cbz", ".*\\.CBZ", ".*\\.cbr", ".*\\.CBR", ".*\\.cb7", ".*\\.CB7", ".*\\.cbt", ".*\\.CBT", ".*\\.pdf", ".*\\.PDF", ".*\\.epub", ".*\\.EPUB"])]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = "file", DataHost = "*",
    DataPathPatterns = [".*\\.cbz", ".*\\.CBZ", ".*\\.cbr", ".*\\.CBR", ".*\\.cb7", ".*\\.CB7", ".*\\.cbt", ".*\\.CBT", ".*\\.pdf", ".*\\.PDF", ".*\\.epub", ".*\\.EPUB"])]
public class MainActivity : MauiAppCompatActivity
{
    private static int _restoreSettingsAfterScale;
    internal static Func<Android.Views.MotionEvent, bool>? SelectionTouchHandler;

    public override bool DispatchTouchEvent(Android.Views.MotionEvent? e)
    {
        if (e != null && SelectionTouchHandler?.Invoke(e) == true) return true;
        return base.DispatchTouchEvent(e);
    }

    public static void RestoreSettingsAfterScale() =>
        System.Threading.Interlocked.Exchange(ref _restoreSettingsAfterScale, 1);

    public static bool ConsumeSettingsRestore() =>
        System.Threading.Interlocked.Exchange(ref _restoreSettingsAfterScale, 0) == 1;

    protected override void AttachBaseContext(Context? baseContext)
    {
        if (baseContext == null) { base.AttachBaseContext(baseContext); return; }
        var percent = InterfaceScaleSettings.Read(baseContext);
        var density = baseContext.Resources?.Configuration?.DensityDpi ?? 0;
        if (percent == 100 || density <= 0) { base.AttachBaseContext(baseContext); return; }

        var configuration = new Android.Content.Res.Configuration(baseContext.Resources!.Configuration);
        configuration.DensityDpi = (int)Math.Round(density * percent / 100.0);
        base.AttachBaseContext(baseContext.CreateConfigurationContext(configuration));
    }

    protected override void OnCreate(Android.OS.Bundle? savedInstanceState)
    {
        AppCompatDelegate.DefaultNightMode = AppCompatDelegate.ModeNightYes;
        var background = Android.Graphics.Color.Rgb(8, 7, 14);
        base.OnCreate(savedInstanceState);
        Delegate?.SetLocalNightMode(AppCompatDelegate.ModeNightYes);
        AndroidEdgeToEdge.Apply(Window, background);
        if (Window != null) AndroidSafeArea.Attach(Window);
        if (savedInstanceState == null) ExternalDocumentIntent.Handle(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        ExternalDocumentIntent.Handle(intent);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        FilePickerService.TryCompleteFolderPickResult(requestCode, resultCode, data);
        FilePickerService.TryCompleteBookPickResult(requestCode, resultCode, data);
        FilePickerService.TryCompleteBackupSaveResult(requestCode, resultCode, data);
    }

    public override void OnActionModeStarted(Android.Views.ActionMode? mode)
    {
        base.OnActionModeStarted(mode);
        if (mode != null && Views.TextWebInteraction.ShouldSuppressNativeActionMode(CurrentFocus))
        {
            mode.Menu?.Clear();
            mode.Title = null;
            mode.Subtitle = null;
            if (OperatingSystem.IsAndroidVersionAtLeast(23))
                mode.InvalidateContentRect();
        }
    }

    public override bool DispatchKeyEvent(Android.Views.KeyEvent? e)
    {
        if (e is { Action: Android.Views.KeyEventActions.Down })
        {
            if (e.KeyCode == Android.Views.Keycode.Escape && Views.NebulaDialog.TryDismissActive())
                return true;
            if (Views.NebulaDialog.HasActive)
                return base.DispatchKeyEvent(e);

            var activeReader = Views.ReaderPage.ActiveInstance ??
                Microsoft.Maui.Controls.Shell.Current?.CurrentPage as Views.ReaderPage;
            if (activeReader != null)
            {
                if (e.IsCtrlPressed && e.KeyCode == Android.Views.Keycode.C &&
                    activeReader.TryHandlePdfSelectionKey(Views.PdfSelectionKeyAction.Copy, false))
                    return true;
                if (e.IsCtrlPressed && e.KeyCode == Android.Views.Keycode.F &&
                    activeReader.TryHandlePdfSelectionKey(Views.PdfSelectionKeyAction.Search, false))
                    return true;
                if (e.KeyCode == Android.Views.Keycode.Escape &&
                    activeReader.TryHandlePdfSelectionKey(Views.PdfSelectionKeyAction.Clear, false))
                    return true;
                var arrow = e.KeyCode switch
                {
                    Android.Views.Keycode.DpadLeft => Views.PdfSelectionKeyAction.Left,
                    Android.Views.Keycode.DpadRight => Views.PdfSelectionKeyAction.Right,
                    Android.Views.Keycode.DpadUp when e.IsShiftPressed => Views.PdfSelectionKeyAction.Up,
                    Android.Views.Keycode.DpadDown when e.IsShiftPressed => Views.PdfSelectionKeyAction.Down,
                    _ => (Views.PdfSelectionKeyAction?)null
                };
                if (arrow is { } action && activeReader.TryHandlePdfSelectionKey(action, e.IsShiftPressed))
                    return true;
            }
        }

        if (e is { KeyCode: Android.Views.Keycode.VolumeUp or Android.Views.Keycode.VolumeDown })
        {
            var readerPage = Views.ReaderPage.ActiveInstance ?? Microsoft.Maui.Controls.Shell.Current?.CurrentPage as Views.ReaderPage;
            if (readerPage is { CanHandleVolumePageNavigation: true })
            {
                if (e.Action == Android.Views.KeyEventActions.Down)
                {
                    var isVolumeUp = e.KeyCode == Android.Views.Keycode.VolumeUp;
                    if (readerPage.TryHandleVolumePageNavigation(isVolumeUp))
                    {
                        return true;
                    }
                }
                else if (e.Action == Android.Views.KeyEventActions.Up)
                {
                    return true;
                }
            }
        }

        return base.DispatchKeyEvent(e);
    }
}
