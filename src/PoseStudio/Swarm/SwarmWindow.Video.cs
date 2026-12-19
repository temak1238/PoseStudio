using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace PoseStudio.Swarm;

/// <summary>Video aus einem Ergebnis: Knopf „▶ Video“ öffnet <see cref="VideoWindow"/>, Auftrag läuft über die normale Warteschlange,
/// das Video landet mit Standbild (.poster) in der Ergebnisliste und wird per Klick in <see cref="VideoPlayerWindow"/> abgespielt.</summary>
public partial class SwarmWindow
{
    /// <summary>Neue LoRAs kennt das ComfyUI-Backend erst nach einem Neu-Einlesen („backend does not have that LoRA“) – einmal je Sitzung.</summary>
    private bool _videoRescanned;

    private async void Video_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not SwarmResultItem { LocalPath: { } path } item || !File.Exists(path) || item.IsVideo) return;
        if (_client == null) await ConnectAsync();
        if (_client == null) return;
        var videoModels = VideoModels.VideoModelsOf(_models);
        if (videoModels.Count == 0)
        {
            StatusText.Text = "Auf dem SwarmUI-Server ist kein Videomodell installiert (z. B. MiniMax H3 oder Wan 2.2).";
            return;
        }
        var ends = _results.Where(r => r.Done && r.IsImage && r != item && File.Exists(r.LocalPath)).Take(60).ToList();
        string imageModel = item.Sent?["model"]?.ToString() is { Length: > 0 } m ? m : _s.Model;
        var w = new VideoWindow(item, ends, videoModels, _loras, _s.Video, imageModel, async (p, what, poster, usesLora) =>
        {
            if (usesLora && !_videoRescanned && _client != null)
            {
                StatusText.Text = "Lese die LoRAs auf dem Server neu ein …";
                try { await _client.TriggerRefreshAsync(); _videoRescanned = true; } catch { }
            }
            Enqueue(p, 1, what, null, poster);
            _scene.SaveSettingsNow();
        }) { Owner = this };
        w.Show();
    }

    // ------------------------------------------------------------------ Testmodus --video-test

    internal SwarmResultItem ResultForTest(int index) => _results[index];

    /// <summary>Gespeichertes Ergebnis (Bild oder Video mit .poster) wie beim Laden der Liste hinzufügen.</summary>
    internal void AddStoredForTest(string path, string caption, JsonObject sent)
    {
        ResultStore.Save(path, caption, 777, sent, "View/local/raw/2026-12-19/test" + Path.GetExtension(path));
        var it = new SwarmResultItem { LocalPath = path, Caption = caption, Seed = 777, Sent = sent, Done = true };
        _results.Insert(0, it);
        it.Image = ThumbCache.Decode(File.ReadAllBytes(it.IsVideo ? ResultStore.PosterOf(path) : path), 600);
    }

    internal VideoWindow OpenVideoWindowForTest(SwarmResultItem item, List<SwarmModel> models, List<SwarmModel> loras, VideoWindow.Submit submit)
    {
        var ends = _results.Where(r => r.Done && r.IsImage && r != item).ToList();
        var w = new VideoWindow(item, ends, VideoModels.VideoModelsOf(models), loras, _s.Video, "Anima/test", submit) { Owner = this };
        w.Show();
        return w;
    }

    internal VideoPlayerWindow OpenPlayerForTest(SwarmResultItem item)
    {
        var w = new VideoPlayerWindow(item.LocalPath!, item.Caption, item.Image) { Owner = this };
        w.Show();
        return w;
    }

    /// <summary>Echter Lauf: Ergebnisbild → Videofenster → Warteschlange → Video in der Liste. Liefert eine Zeile fürs Protokoll.</summary>
    internal async Task<string> LiveVideoTestAsync(SwarmResultItem image, string prompt, double seconds, int shortSide)
    {
        if (_client == null) await ConnectAsync();
        if (_client == null) return "FEHLER keine Verbindung";
        var models = VideoModels.VideoModelsOf(_models);
        if (models.Count == 0) return "FEHLER kein Videomodell auf dem Server";
        int before = _results.Count;
        var tcs = new TaskCompletionSource<IReadOnlyList<SwarmResultItem>>();
        var w = new VideoWindow(image, new List<SwarmResultItem>(), models, _loras, _s.Video, image.Sent?["model"]?.ToString() ?? _s.Model, async (p, what, poster, usesLora) =>
        {
            if (usesLora && _client != null) await _client.TriggerRefreshAsync();
            Enqueue(p, 1, what, items => tcs.TrySetResult(items), poster);
        }) { Owner = this, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000 };
        w.Show();
        w.TestSet(prompt, seconds, shortSide);
        string state = w.TestState();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await w.TestGo();
        var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromMinutes(25))) == tcs.Task ? tcs.Task.Result : Array.Empty<SwarmResultItem>();
        var v = done.FirstOrDefault();
        bool ok = v is { IsVideo: true, LocalPath: { } lp } && File.Exists(lp) && File.Exists(ResultStore.PosterOf(lp)) && v.Image != null;
        return $"{(ok ? "ok    " : "FEHLER")} Live: {state} → {v?.LocalPath} ({(v?.LocalPath is { } l && File.Exists(l) ? new FileInfo(l).Length / 1024 : 0)} KB) nach {sw.Elapsed.TotalSeconds:F0} s, „{v?.Caption}“, Status „{StatusText.Text}“";
    }

    private void ShowVideo(SwarmResultItem item)
    {
        if (item.LocalPath == null || !File.Exists(item.LocalPath)) { StatusText.Text = "Videodatei fehlt."; return; }
        new VideoPlayerWindow(item.LocalPath, item.Caption, item.Image) { Owner = this }.Show();
    }
}
