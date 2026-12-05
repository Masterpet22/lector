using Android.App;
using Android.Runtime;
using AndroidX.AppCompat.App;

namespace NebulaReader;

[Application]
public class MainApplication : MauiApplication
{
	public MainApplication(IntPtr handle, JniHandleOwnership ownership)
		: base(handle, ownership)
	{
	}

	public override void OnCreate()
	{
		AppCompatDelegate.DefaultNightMode = AppCompatDelegate.ModeNightYes;
		base.OnCreate();
	}

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
