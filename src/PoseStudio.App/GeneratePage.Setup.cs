using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace PoseStudio.App;

/// <summary>Eigene Fenster aus dem Menü: SwarmUI-Server und die Werte, die sonst dem Standard folgen.</summary>
internal sealed partial class GeneratePage
{
    /// <summary>Adresse, Verbinden, Listen neu einlesen.</summary>
    public Task ShowServerAsync() { if (_hub.Link.Status == SwarmLink.State.Off) _ = ConnectAsync(false); return ShowSetupAsync("SwarmUI-Server", FillServer, false); }

    /// <summary>SwarmUI nach neuen Modellen und LoRAs suchen lassen.</summary>
    public async Task ReloadAsync()
    {
        _host.Say("SwarmUI sucht nach neuen Modellen und LoRAs …", 60); await ConnectAsync(true);
        if (_hub.Link.Status != SwarmLink.State.Ready) throw new InvalidOperationException(_hub.Link.Text);
        _host.Say($"Neu eingelesen: {_hub.Link.Models.Count} Modelle, {_hub.Link.Loras.Count} LoRAs.");
    }

    /// <summary>Was „Standard“ bei Schritten, CFG, Sampler und Scheduler bedeutet.</summary>
    public async Task ShowDefaultsAsync() { if (_hub.Link.Status == SwarmLink.State.Off) _ = ConnectAsync(false); await ShowSetupAsync("Standardwerte", FillDefaults, true); _params.Rebuild(); }

    private async Task ShowSetupAsync(string title, Action<Group> fill, bool lists)
    {
        var g = new Group(() => new Binder(_host, null), fill); g.Rebuild();
        void Changed() => Dispatcher.UIThread.Post(() => { if (lists && _hub.Link.Status == SwarmLink.State.Ready) g.Rebuild(); g.Bind.Refresh(); });
        _hub.Link.Changed += Changed;
        try { await _host.ShowAsync(title, g.Panel, false, ("Fertig", true)); }
        finally { _hub.Link.Changed -= Changed; Later(); }
    }

    private void FillServer(Group g)
    {
        var state = Kit.Text(""); g.Bind.OnRefresh(() => state.Text = _hub.Link.Text); state.Text = _hub.Link.Text;
        g.Add(Kit.Labeled("Adresse von SwarmUI", g.Bind.Text("Adresse von SwarmUI", () => S.Url, v => Set(() => S.Url = v), 1, "http://192.168.x.x:7801")), Kit.Button("Verbinden", () => _ = ConnectAsync(false)), state,
            g.Bind.Switch("Ordner nach Hoch, Quer und Quadrat trennen", () => _all.SortByShape, v => Set(() => _all.SortByShape = v)),
            Kit.Text("SwarmUI legt neue Bilder aus Pose Studio in passende Unterordner, z. B. raw/2027-01-02/Hoch. Der übrige Name folgt deinem Format in SwarmUI.", "dim"));
    }

    private void FillDefaults(Group g)
    {
        g.Add(Kit.Text("Gelten für jedes Bild, bei dem im Reiter „Modell“ Standard steht. Pro Bild kannst du dort jederzeit andere Werte einstellen.", "dim"),
            g.Bind.Slider("Schritte (0 = wie im Modell)", 0, 150, () => _all.DefaultSteps, v => Set(() => _all.DefaultSteps = (int)v), 60), g.Bind.Slider("CFG (0 = wie im Modell)", 0, 30, () => _all.DefaultCfg, v => Set(() => _all.DefaultCfg = v), 15, unit: 0.5),
            Kit.Labeled("Sampler", g.Bind.Pick("Sampler", () => _hub.Link.Values("sampler"), () => _all.DefaultSampler, v => Set(() => _all.DefaultSampler = v), "Wie im Modell")), Kit.Labeled("Scheduler", g.Bind.Pick("Scheduler", () => _hub.Link.Values("scheduler"), () => _all.DefaultScheduler, v => Set(() => _all.DefaultScheduler = v), "Wie im Modell")),
            Kit.Button("Alle wie im Modell", () => { Set(() => { _all.DefaultSteps = 0; _all.DefaultCfg = 0; _all.DefaultSampler = _all.DefaultScheduler = ""; }); g.Rebuild(); }));
        g.Bind.Refresh();
    }

}
