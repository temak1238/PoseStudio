using Android.App;
using Android.Content;
using Android.Content.PM;

namespace PoseStudio.Tablet;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void AttachBaseContext(Context? @base) => base.AttachBaseContext(PoseStudio.Mobile.UiScale.Wrap(@base));

    /// <summary>App neu starten (MAUI übernimmt eine andere Bildschirmdichte nur beim Start).</summary>
    public static void Restart()
    {
        var ctx = Android.App.Application.Context;
        var start = ctx.PackageManager?.GetLaunchIntentForPackage(ctx.PackageName!)?.Component is { } c ? Intent.MakeRestartActivityTask(c) : null;
        if (start == null) return;
        ctx.StartActivity(start);
        Android.OS.Process.KillProcess(Android.OS.Process.MyPid());
    }

    private const int PickTreeRequest = 4711;
    private static TaskCompletionSource<Android.Net.Uri?>? _pickTree;

    /// <summary>Ordner über den System-Dialog wählen (Storage Access Framework); Lese- und Schreibrecht bleiben über Neustarts erhalten (Schreiben für den Ergebnis-Ordner).</summary>
    public static Task<Android.Net.Uri?> PickTreeAsync()
    {
        var act = Platform.CurrentActivity as MainActivity ?? throw new InvalidOperationException("Keine Activity.");
        _pickTree?.TrySetResult(null);
        _pickTree = new TaskCompletionSource<Android.Net.Uri?>();
        var intent = new Intent(Intent.ActionOpenDocumentTree);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantPersistableUriPermission);
        act.StartActivityForResult(intent, PickTreeRequest);
        return _pickTree.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != PickTreeRequest) return;
        var uri = resultCode == Result.Ok ? data?.Data : null;
        if (uri != null)
            try { ContentResolver?.TakePersistableUriPermission(uri, ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission); }
            catch { try { ContentResolver?.TakePersistableUriPermission(uri, ActivityFlags.GrantReadUriPermission); } catch { } }
        _pickTree?.TrySetResult(uri);
        _pickTree = null;
    }
}
