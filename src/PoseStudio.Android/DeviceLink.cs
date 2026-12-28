using Android.Content;
using Android.Content.PM;
using Android.Provider;
using AndroidX.Core.Content;
using PoseStudio.App;
using PoseStudio.Swarm;

namespace PoseStudio.Droid;

/// <summary>Verbindet die gemeinsame Oberfläche mit Android: Hintergrunddienst, Galerie, Teilen und Öffnen.</summary>
internal static class DeviceLink
{
    private static string? _text;
    private static bool _asked;
    private static Context Ctx => Android.App.Application.Context;

    /// <summary>Vor der Oberfläche anmelden: Das Menü fragt beim Aufbau, ob es das Protokoll gibt.</summary>
    public static void Register() { Device.OpenTree = uri => new TreeFolder(Android.Net.Uri.Parse(uri)!); if (OperatingSystem.IsAndroidVersionAtLeast(30)) Device.Exits = Exits; }

    public static void Attach(Android.App.Activity activity)
    {
        Device.KeepAlive = text =>
        {
            if (text == _text) return;
            _text = text;
            if (text == null) { GenerationService.Stop(); return; }
            // Ab Android 13 braucht die Benachrichtigung eine Erlaubnis; ohne sie läuft der Dienst trotzdem
            if (!_asked && OperatingSystem.IsAndroidVersionAtLeast(33)) { _asked = true; if (ContextCompat.CheckSelfPermission(activity, Android.Manifest.Permission.PostNotifications) != Permission.Granted) activity.RequestPermissions([Android.Manifest.Permission.PostNotifications], 1); }
            GenerationService.Show(text);
        };
        Device.SaveToGallery = file =>
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(29) && ContextCompat.CheckSelfPermission(activity, Android.Manifest.Permission.WriteExternalStorage) != Permission.Granted)
            {
                activity.RequestPermissions([Android.Manifest.Permission.WriteExternalStorage], 2);
                throw new InvalidOperationException("Bitte den Zugriff auf den Speicher erlauben und dann noch einmal tippen.");
            }
            return Task.Run(() => SaveToGallery(file));
        };
        Device.Share = file => { activity.StartActivity(Intent.CreateChooser(For(Intent.ActionSend, file), "Teilen")); return Task.CompletedTask; };
        Device.OpenUrl = url => activity.StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse(url)));
        Device.Open = file =>
        {
            try { activity.StartActivity(For(Intent.ActionView, file)); } catch (ActivityNotFoundException) { throw new InvalidOperationException("Auf diesem Gerät ist kein Programm für diese Datei installiert."); }
            return Task.CompletedTask;
        };
    }

    /// <summary>Androids eigenes Protokoll: Grund, Zeitpunkt und Speicherbedarf der letzten Abbrüche, bei „reagiert nicht“ auch, wo die App hing.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("android30.0")]
    private static string Exits()
    {
        var text = new System.Text.StringBuilder("Pose Studio " + MainView.Version + ", Android " + Android.OS.Build.VERSION.Release + ", " + Android.OS.Build.Model + "\n");
        text.Append($"Jetzt belegt: {System.Environment.WorkingSet >> 20} MB, davon .NET {GC.GetTotalMemory(false) >> 20} MB\n");
        var list = ((Android.App.ActivityManager)Ctx.GetSystemService(Context.ActivityService)!).GetHistoricalProcessExitReasons(null, 0, 10);
        if (list.Count == 0) text.Append("\nAndroid hat keine Abbrüche vermerkt.");
        foreach (var e in list)
        {
            string why = (int)e.Reason switch
            {
                1 => "hat sich selbst beendet", 2 => "vom System abgebrochen (Signal " + e.Status + ")", 3 => "zu wenig Speicher auf dem Tablet", 4 => "Absturz", 5 => "Absturz im Systemteil", 6 => "reagierte nicht",
                7 => "Start fehlgeschlagen", 8 => "Berechtigung geändert", 9 => "zu viel Verbrauch im Hintergrund", 10 => "vom Benutzer beendet", 11 => "Benutzer abgemeldet", 12 => "abhängiger Dienst beendet", 14 => "eingefroren und beendet", 15 or 16 => "App aktualisiert", _ => "anderer Grund (" + (int)e.Reason + ")",
            };
            text.Append($"\n{DateTimeOffset.FromUnixTimeMilliseconds(e.Timestamp).LocalDateTime:dd.MM.yyyy HH:mm:ss}: {why}\n   Speicher {e.Rss / 1024} MB, {(e.Importance <= 100 ? "sichtbar" : e.Importance <= 125 ? "im Hintergrund mit Benachrichtigung" : "im Hintergrund")}{(string.IsNullOrEmpty(e.Description) ? "" : "\n   " + e.Description)}\n");
            if ((int)e.Reason == 6) try { text.Append(MainThread(e)); } catch (Exception x) when (x is IOException or Java.Lang.Throwable) { }
        }
        return text.ToString();
    }

    /// <summary>Aufrufliste des Oberflächen-Threads aus dem Bericht zu „reagiert nicht“.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("android30.0")]
    private static string MainThread(Android.App.ApplicationExitInfo e)
    {
        using var s = e.TraceInputStream; if (s == null) return "";
        using var r = new StreamReader(s); var text = new System.Text.StringBuilder(); bool on = false; int n = 0;
        while (r.ReadLine() is { } line)
        {
            if (!on) { on = line.StartsWith("\"main\""); continue; }
            if (line.Length == 0 || n++ > 40) break;
            if (line.TrimStart().StartsWith("at ") || line.TrimStart().StartsWith("native:")) text.Append("      ").Append(line.Trim()).Append('\n');
        }
        return text.ToString();
    }

    private static string Mime(string file) => ResultStore.IsVideo(file) ? "video/mp4" : Path.GetExtension(file).ToLowerInvariant() switch { ".jpg" => "image/jpeg", ".webp" => "image/webp", _ => "image/png" };

    private static Intent For(string action, string file)
    {
        var uri = FileProvider.GetUriForFile(Ctx, Ctx.PackageName + ".dateien", new Java.IO.File(file))!; var i = new Intent(action);
        if (action == Intent.ActionSend) { i.SetType(Mime(file)); i.PutExtra(Intent.ExtraStream, uri); i.ClipData = ClipData.NewRawUri("", uri); } else i.SetDataAndType(uri, Mime(file));
        i.AddFlags(ActivityFlags.GrantReadUriPermission); return i;
    }

    private static void SaveToGallery(string file)
    {
        var resolver = Ctx.ContentResolver!; bool video = ResultStore.IsVideo(file); string name = Path.GetFileName(file);
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            var v = new ContentValues(); v.Put(MediaStore.IMediaColumns.DisplayName, name); v.Put(MediaStore.IMediaColumns.MimeType, Mime(file)); v.Put(MediaStore.IMediaColumns.RelativePath, video ? "Movies/PoseStudio" : "Pictures/PoseStudio");
            var uri = resolver.Insert(video ? MediaStore.Video.Media.ExternalContentUri! : MediaStore.Images.Media.ExternalContentUri!, v) ?? throw new IOException("Die Galerie nimmt das Bild nicht an.");
            using var to = resolver.OpenOutputStream(uri) ?? throw new IOException("Die Galerie ist nicht beschreibbar."); using var from = File.OpenRead(file); from.CopyTo(to);
            return;
        }
#pragma warning disable CA1422, CS0618
        string dir = Path.Combine(Android.OS.Environment.GetExternalStoragePublicDirectory(video ? Android.OS.Environment.DirectoryMovies : Android.OS.Environment.DirectoryPictures)!.AbsolutePath, "PoseStudio");
#pragma warning restore CA1422, CS0618
        Directory.CreateDirectory(dir); File.Copy(file, Path.Combine(dir, name), true);
    }
}
