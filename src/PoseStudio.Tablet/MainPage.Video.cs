using System.Text.Json.Nodes;
using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>Video aus einem Ergebnis (Stufe 2, wie am PC): Videoseite öffnen, Auftrag einreihen, fertige Videos abspielen.
/// Abgespielt wird im Videoplayer des Tablets; in der Kachel steht das Startbild als Standbild (.poster).</summary>
public sealed partial class MainPage
{
    private async Task VideoAsync(ResultItem item)
    {
        if (item.LocalPath == null || !File.Exists(item.LocalPath)) { _status.Text = "Die Bilddatei fehlt."; return; }
        if (_videoModels.Count == 0 && !await EnsureClientAsync()) return;
        if (_videoModels.Count == 0)
        {
            await DisplayAlertAsync("Video", "Auf dem SwarmUI-Server ist kein Videomodell installiert (z. B. MiniMax H3 oder Wan 2.2). Siehe README von Pose Studio.", "OK");
            return;
        }
        ReadUi();
        var ends = _results.Where(r => r.CanImage && r != item && r.LocalPath != null).ToList();
        string imageModel = item.Sent?["model"]?.ToString() is { Length: > 0 } m ? m : S.Model;
        try
        {
            await VideoPage.ShowAsync(Navigation, item, ends, _videoModels, _loras, S.Video, imageModel, async (p, what, usesLora) =>
            {
                if (!await EnsureClientAsync()) throw new InvalidOperationException("Keine Verbindung zu SwarmUI.");
                // neu installierte LoRAs kennt das Backend erst nach einem Neueinlesen (einmal je Sitzung)
                if (usesLora && !_videoRescanned && _client != null)
                {
                    _status.Text = "Lese die LoRAs auf dem Server neu ein …";
                    try { await _client.TriggerRefreshAsync(); _videoRescanned = true; } catch { }
                }
                await RunAsync(p, 1, what);
                _t.Save();
            }, async () => await PickImageFileAsync("Endbild") is { } f ? (await ReadAllAsync(f), f.FileName) : null);
        }
        catch (Exception ex) { _status.Text = "Video: " + ex.Message; }
    }

    /// <summary>Fertiges Video: abspielen (Player des Tablets), teilen, in die Galerie, Details oder aus der Liste nehmen.</summary>
    private async Task OpenVideoAsync(ResultItem r)
    {
        if (r.LocalPath is not { } path || !File.Exists(path)) { _status.Text = "Die Videodatei fehlt."; return; }
        const string play = "Abspielen", share = "Teilen", gallery = "In Galerie (Filme/PoseStudio)", details = "Details", remove = "Aus Liste entfernen";
        string? how = await DisplayActionSheetAsync(r.Caption, "Schließen", null, play, share, gallery, details, remove);
        try
        {
            switch (how)
            {
                case play: await Launcher.Default.OpenAsync(new OpenFileRequest("Video abspielen", new ReadOnlyFile(path, "video/mp4"))); break;
                case share: await Share.Default.RequestAsync(new ShareFileRequest { Title = "Video teilen", File = new ShareFile(path, "video/mp4") }); break;
                case gallery:
                    if (!OperatingSystem.IsAndroidVersionAtLeast(29) && await Permissions.RequestAsync<Permissions.StorageWrite>() != PermissionStatus.Granted) return;
                    AndroidStore.SaveToGallery(path);
                    _status.Text = "Video gespeichert unter Filme/PoseStudio.";
                    break;
                case details: await DetailsPage.ShowAsync(Navigation, r); break;
                case remove:
                    _results.Remove(r);
                    if (_t.ResultFolder != null && ResultMirror.HasAccess(_t.ResultFolder)) DeleteLocal(r);
                    SaveIndex();
                    break;
            }
        }
        catch (Exception ex) { _status.Text = "Video: " + ex.Message; }
    }

    /// <summary>Standbild eines Videos = das gesendete Startbild (Init-Bild als data-URL).</summary>
    private static byte[]? PosterFrom(JsonObject? sent)
    {
        try
        {
            string? url = sent?["initimage"]?.ToString();
            if (url == null || !url.StartsWith("data:")) return null;
            return Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]);
        }
        catch { return null; }
    }
}
