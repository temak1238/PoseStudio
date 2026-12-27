using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using AndroidX.Core.View;
using Avalonia;
using Avalonia.Android;

namespace PoseStudio.Droid;

[Activity(Theme = "@style/PoseStudio.Start", Icon = "@mipmap/appicon", MainLauncher = true, Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.UiMode | ConfigChanges.Density)]
public class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        SetTheme(Resource.Style.PoseStudio);
        base.OnCreate(savedInstanceState);
        DeviceLink.Attach(this); KeyVault.Register();
        PoseStudio.App.App.DarkChanged += ShowBars;
        ShowBars(PoseStudio.App.App.IsDark);
    }

    protected override void OnDestroy()
    {
        PoseStudio.App.App.DarkChanged -= ShowBars;
        base.OnDestroy();
    }

    /// <summary>Uhr und Akku auf hellem Grund dunkel zeichnen und umgekehrt.</summary>
    private void ShowBars(bool dark)
    {
        if (Window is not { } w || WindowCompat.GetInsetsController(w, w.DecorView) is not { } bars) return;
        bars.AppearanceLightStatusBars = bars.AppearanceLightNavigationBars = !dark;
    }
}

[Application]
public class MainApplication(nint handle, JniHandleOwnership transfer) : AvaloniaAndroidApplication<PoseStudio.App.App>(handle, transfer)
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        // Ablage der Swarm-App, die diese Ausgabe ablöst
        if (PoseStudio.App.Edition.Final && FilesDir?.AbsolutePath is { } files) PoseStudio.App.Device.OldData = new(files, true, GetExternalFilesDir(null)?.AbsolutePath is { } ext ? System.IO.Path.Combine(ext, "SwarmUI") : null, null);
        DeviceLink.Register();
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}
