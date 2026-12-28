using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using PoseStudio.Update;

namespace PoseStudio.App;

/// <summary>Beim Start: Übernahme melden, Warteschlange anbieten, nach Updates sehen.</summary>
public sealed partial class MainView
{
    /// <summary>Für Tests austauschbar.</summary>
    internal Func<Task<UpdateInfo>> LatestRelease { get; set; } = () => UpdateChecker.GetLatestAsync();
    private bool _updating;

    public async Task StartAsync()
    {
        if (_settings.TakenOver)
        {
            _settings.TakenOver = false; SaveState();
            int images = _hub.Results.Done.Count(), profiles = _hub.S.Profiles.Count;
            await this.MessageAsync("Bisherige Daten übernommen", $"Pose Studio hat deine bisherigen Einstellungen übernommen: SwarmUI-Server, {(profiles == 1 ? "1 Profil" : profiles + " Profile")}, {(images == 1 ? "1 Ergebnis" : images + " Ergebnisse")} und deine Ordner.\n\nDie alten Einstellungen liegen zusätzlich als Sicherung im Datenordner unter „{Takeover.BackupName}“."
                + (OperatingSystem.IsAndroid() ? "\n\nEinen API-Schlüssel für das Sprachmodell musst du einmal neu eintragen (Menü → Sprachmodell)." : ""));
        }
        StartLooking();
        await RestoreQueueAsync();
        if (Edition.Final) { if (OperatingSystem.IsWindows()) UpdateInstaller.CleanupOld(Edition.ProgramFolder); if (_settings.CheckUpdates) await CheckUpdateAsync(false); }
    }

    /// <param name="asked">Über das Menü: meldet auch „aktuell“ und Fehler und beachtet „überspringen“ nicht.</param>
    internal async Task CheckUpdateAsync(bool asked)
    {
        if (_updating) return;
        _updating = true;
        try
        {
            UpdateInfo info;
            try { info = await LatestRelease(); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException) { if (asked) await this.MessageAsync("Update", "Die Suche nach Updates hat nicht geklappt: " + (e is OperationCanceledException ? "GitHub antwortet nicht." : e.Message)); return; }
            if (!UpdateChecker.IsNewer(info, Edition.Version)) { if (asked) await this.MessageAsync("Update", $"Pose Studio ist aktuell (Version {Edition.Version.ToString(3)})."); return; }
            if (!asked && (_settings.SkipUpdate == info.Tag || _hub.Queue.Running)) return;
            bool here = OperatingSystem.IsWindows() && info.WindowsZip != null && UpdateInstaller.CanWrite(Edition.ProgramFolder);
            var text = Kit.Text(UpdateChecker.ShortNotes(info.Notes, 3000)); var hint = Kit.Text(here ? "Lädt das Paket von GitHub, ersetzt die Programmdateien und startet Pose Studio neu. Einstellungen und Vorlagen bleiben." : OperatingSystem.IsAndroid() ? "Aktualisiere über Obtainium oder lade die APK von der Release-Seite." : "Lade das Paket von der Release-Seite und entpacke es in deinen Programmordner.", "dim");
            var answer = await ShowAsync($"Pose Studio {info.VersionText} ist da", new StackPanel { Spacing = 14, Children = { text, hint } }, false, ("Überspringen", "nie"), ("Später", null), (here ? "Aktualisieren" : "Seite öffnen", "ja"));
            if (answer is "nie") { _settings.SkipUpdate = info.Tag; SaveState(); }
            if (answer is not "ja") return;
            if (!here) { OpenUrl(info.PageUrl); return; }
            await InstallAsync(info);
        }
        finally { _updating = false; }
    }

    internal static void OpenUrl(string url) { if (Device.OpenUrl is { } open) open(url); else if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }

    private async Task InstallAsync(UpdateInfo info)
    {
        using var stop = new CancellationTokenSource(); var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 6, MinHeight = 6 }; var state = Kit.Text("Paket wird geladen …"); string zip = Path.Combine(Path.GetTempPath(), "PoseStudioUpdate", info.WindowsZip!.Name);
        var dialog = ShowAsync("Update", new StackPanel { Spacing = 14, Children = { state, bar } }, false, ("Abbrechen", "stopp")); _ = dialog.ContinueWith(_ => { try { stop.Cancel(); } catch (ObjectDisposedException) { } });
        try
        {
            await UpdateChecker.DownloadAsync(info.WindowsZip!, zip, new Progress<double>(v => bar.Value = v), stop.Token);
            stop.Token.ThrowIfCancellationRequested(); state.Text = "Wird eingespielt …"; await Task.Run(() => UpdateInstaller.Apply(zip, Edition.ProgramFolder, info.Version)); File.Delete(zip);
            SaveState(); Process.Start(new ProcessStartInfo(Path.Combine(Edition.ProgramFolder, UpdateInstaller.ExeName)) { UseShellExecute = true, WorkingDirectory = Edition.ProgramFolder });
            (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException) { if (!dialog.IsCompleted) Close(null); await this.MessageAsync("Update", "Das Update hat nicht geklappt, die bisherige Version bleibt erhalten: " + e.Message); }
    }
}
