namespace NebulaReader.Services;

public static class InterfaceScaleSettings
{
    public const int MinimumPercent = 85;
    public const int MaximumPercent = 115;
    private const string PreferenceFile = "interface_scale";
    private const string PreferenceKey = "percent";

#if ANDROID
    public static int Read(Android.Content.Context context) => Math.Clamp(
        context.GetSharedPreferences(PreferenceFile, Android.Content.FileCreationMode.Private)
            ?.GetInt(PreferenceKey, 100) ?? 100, MinimumPercent, MaximumPercent);

    public static void Write(Android.Content.Context context, int percent)
    {
        using var editor = context.GetSharedPreferences(PreferenceFile, Android.Content.FileCreationMode.Private)?.Edit();
        editor?.PutInt(PreferenceKey, Math.Clamp(percent, MinimumPercent, MaximumPercent));
        editor?.Commit();
    }
#else
    public static int Read() => Math.Clamp(AppPreferences.Get(PreferenceKey, 100), MinimumPercent, MaximumPercent);
    public static void Write(int percent) => AppPreferences.Set(PreferenceKey,
        Math.Clamp(percent, MinimumPercent, MaximumPercent));
#endif
}
