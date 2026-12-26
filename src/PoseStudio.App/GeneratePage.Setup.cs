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

    /// <summary>Schritte, CFG, Sampler und Scheduler.</summary>
    public Task ShowDefaultsAsync() { if (_hub.Link.Status == SwarmLink.State.Off) _ = ConnectAsync(false); return ShowSetupAsync("Schritte, CFG und Sampler", FillDefaults, true); }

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
        g.Add(Kit.Labeled("Adresse von SwarmUI", g.Bind.Text("Adresse von SwarmUI", () => S.Url, v => Set(() => S.Url = v), 1, "http://192.168.x.x:7801")), Kit.Button("Verbinden", () => _ = ConnectAsync(false)), state);
    }

    private void FillDefaults(Group g)
    {
        g.Add(Kit.Text("Auf Standard gilt, was im Modell oder in SwarmUI hinterlegt ist. Geänderte Werte bleiben, bis du sie hier zurücksetzt.", "dim"),
            g.Bind.Slider("Schritte (0 = Standard)", 0, 150, () => S.Steps, v => Set(() => S.Steps = (int)v), 60), g.Bind.Slider("CFG (0 = Standard)", 0, 30, () => S.Cfg, v => Set(() => S.Cfg = v), 15, unit: 0.5),
            Kit.Labeled("Sampler", g.Bind.Pick("Sampler", () => _hub.Link.Values("sampler"), () => S.Sampler, v => Set(() => S.Sampler = v), "Standard")), Kit.Labeled("Scheduler", g.Bind.Pick("Scheduler", () => _hub.Link.Values("scheduler"), () => S.Scheduler, v => Set(() => S.Scheduler = v), "Standard")),
            Kit.Button("Alle auf Standard", () => { Set(() => { S.Steps = 0; S.Cfg = 0; S.Sampler = ""; S.Scheduler = ""; }); g.Rebuild(); }));
        g.Bind.Refresh();
    }

    /// <summary>Was vom Standard abweicht, z. B. „Schritte 30 · CFG 5“; leer = alles Standard.</summary>
    internal string OwnValues => string.Join(" · ", new[] { S.Steps > 0 ? $"Schritte {S.Steps}" : "", S.Cfg > 0 ? $"CFG {GenRequest.F(S.Cfg)}" : "", string.IsNullOrEmpty(S.Sampler) ? "" : S.Sampler, string.IsNullOrEmpty(S.Scheduler) ? "" : S.Scheduler }.Where(t => t != ""));
}
