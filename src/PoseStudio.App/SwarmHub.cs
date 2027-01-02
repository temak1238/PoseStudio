using Avalonia.Platform.Storage;
using System.Text.Json;
using System.Text.Json.Nodes;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Verbindet Einstellungen, Szene, SwarmUI-Verbindung, Warteschlange und Ergebnisse. Die Bereiche „Generieren“ und „Ergebnisse“ zeigen nur, was hier passiert.</summary>
internal sealed class SwarmHub
{
    private readonly Settings _s;
    private readonly PosePage _pose;
    private readonly Dictionary<string, byte[]> _web = new();
    private readonly SemaphoreSlim _load = new(4);

    public SwarmHub(Settings s, IHost host, PosePage pose)
    {
        _s = s; Host = host; _pose = pose;
        s.Swarm ??= FromOldProgram(OldSettings) ?? new SwarmSettings(); s.Swarm.MigrateTriggers();
        string data = s.DataFolder ?? Path.Combine(Path.GetTempPath(), "PoseStudio-Neu", Guid.NewGuid().ToString("N"));
        string own = s.ResultsFolder ?? (s.OldResults && OperatingSystem.IsWindows() ? pose.Folders.OldResults : Path.Combine(data, "Ergebnisse"));
        Link = new SwarmLink(() => S) { SortByShape = () => s.SortByShape }; Results = new ResultList(own, s.DataFolder == null ? null : Path.Combine(data, "Vorschau", OperatingSystem.IsWindows() ? $"liste-{Environment.MachineName}.json" : "liste.json"), OtherLocal(own, data)); _cache = Path.Combine(data, "Vorschau", "Ergebnisse");
        QueueFile = s.DataFolder is { } d ? Path.Combine(d, "warteschlange.json") : null;
        Queue = new GenQueue(Results, Link.EnsureAsync, QueueFile);
        Queue.Warned += t => host.Say(t, 12);
        Results.Finished += r => { if (Sharing) SyncAsync().ContinueWith(_ => { }, TaskScheduler.Default); };
    }

    private readonly string _cache;
    public string? QueueFile { get; }
    public IHost Host { get; }
    public Settings All => _s;
    public SwarmSettings S => _s.Swarm!;
    public Scene Scene => _pose.Scene;
    public SwarmLink Link { get; }
    public ResultList Results { get; }
    public GenQueue Queue { get; }

    /// <summary>Einstellungen von außen ersetzt (Profil, Historie): alle Felder neu zeigen.</summary>
    public event Action? Replaced;
    public void Replace(Action change) { change(); _pose.Dirty = true; Replaced?.Invoke(); }
    public void Touch() => _pose.Dirty = true;

    // ================================================================= Übernahme aus den heutigen Programmen

    /// <summary>Einstellungen des heutigen Windows-Programms; für Tests änderbar.</summary>
    internal static string? OldSettings { get; set; } = OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PoseStudio", "settings.json") : null;

    /// <summary>SwarmUI-Teil aus settings.json (PC) oder der Sicherung der Swarm-App (Tablet) lesen; die Datei bleibt unverändert.</summary>
    public static SwarmSettings? FromOldProgram(string? file)
    {
        try { return file != null && File.Exists(file) ? Parse(File.ReadAllText(file)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static SwarmSettings? Parse(string json) => JsonNode.Parse(json) is JsonObject o && o["Swarm"] is JsonObject swarm ? swarm.Deserialize(SettingsJson.Default.SwarmSettings) : null;

    // ================================================================= Generieren

    /// <summary>Seitenverhältnis des nächsten Bildes.</summary>
    public double Aspect()
    {
        if (_s.Source == GenSource.Scene) return _pose.SceneAspect;
        if (_s.Source == GenSource.Image && _s.SourceImage is { } f && File.Exists(f))
        {
            if (_aspectOf != f) try { var (w, h) = Images.SizeOf(File.ReadAllBytes(f)); (_aspectOf, _aspect) = (f, (double)w / h); } catch (InvalidDataException) { return 1; }
            return _aspect;
        }
        return AspectFormat.All.FirstOrDefault(x => x.Key == _s.GenFormat)?.Aspect(3, 4) ?? 0.75;
    }

    private string? _aspectOf; private double _aspect;

    public (int W, int H) Size() => S.SizeFor(Aspect());

    private SwarmSettings Copy()
    {
        S.CharacterEdited(); if (S.TakeSegmentsFromPrompt(true)) Replaced?.Invoke();   // eingefügte <segment:…> werden zu Refinern
        var c = S.CloneProfile(); c.LoraTagChoices = S.LoraTagChoices;
        // „Standard“ heißt: Wert aus dem Fenster „Standardwerte“
        if (c.Steps <= 0) c.Steps = _s.DefaultSteps; if (c.Cfg <= 0) c.Cfg = _s.DefaultCfg; if (string.IsNullOrEmpty(c.Sampler)) c.Sampler = _s.DefaultSampler; if (string.IsNullOrEmpty(c.Scheduler)) c.Scheduler = _s.DefaultScheduler;
        return c;
    }

    public async Task GenerateAsync()
    {
        if (Queue.Paused && Queue.Waiting > 0) { Queue.Resume(); return; }
        if (string.IsNullOrWhiteSpace(S.Model)) throw new InvalidOperationException("Bitte zuerst unter „Modell“ ein Modell wählen.");
        await Link.EnsureAsync();
        var s = Copy(); var source = _s.Source; var (w, h) = Size(); GenRequest.SceneImages? scene = null; byte[]? image = null;
        if (source == GenSource.Scene) { await _pose.Ready; scene = await _pose.View.RenderAsync(r => GenRequest.Render(r, Scene, s, w, h)); }
        else if (source == GenSource.Image && _s.SourceImage is { } f && File.Exists(f)) image = await File.ReadAllBytesAsync(f);
        bool unused = GenRequest.PoseUnused(s, source); string family = Link.FamilyOf(s.Model);
        var (p, what) = await Task.Run(() => GenRequest.Build(s, source, w, h, scene, image, family));
        Queue.Add(p, Math.Clamp(s.Count, 1, 16), what);
        if (unused) Host.Say("Init-Bild und ControlNet sind aus: Die Pose geht nicht in dieses Bild ein.", 7);
    }

    // ================================================================= Gemeinsamer Ordner

    /// <summary>Unterordner im gemeinsamen Ordner: Jedes Gerät schreibt nur in seinen, gelesen werden alle.</summary>
    public const string PcName = "SwarmUI", TabletName = Takeover.TabletResults;

    /// <summary>PC: Ergebnisse des Tablets, neben den eigenen oder im dafür gewählten Ordner, und was früher im Datenordner lag.</summary>
    private Dictionary<string, string> OtherLocal(string own, string data)
    {
        var all = new Dictionary<string, string>(); if (Device.OpenTree != null) return all;
        string? chosen = _s.OtherPcFolders?.FirstOrDefault(p => p.Key.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)).Value;
        if (chosen != null) all[TabletName] = Directory.Exists(Path.Combine(chosen, TabletName)) ? Path.Combine(chosen, TabletName) : chosen;
        else if (Path.GetFileName(own).Equals(PcName, StringComparison.OrdinalIgnoreCase)) all[TabletName] = Path.Combine(Path.GetDirectoryName(own)!, TabletName);
        string old = Path.Combine(data, "Ergebnisse"); if (!old.Equals(own, StringComparison.OrdinalIgnoreCase) && Directory.Exists(old)) all["Ergebnisse"] = old;
        foreach (var (name, path) in all.ToList()) if (Path.GetFullPath(path).Equals(Path.GetFullPath(own), StringComparison.OrdinalIgnoreCase)) all.Remove(name);
        return all;
    }

    /// <summary>Dieses Gerät legt seine Ergebnisse in einen von Android freigegebenen Ordner.</summary>
    public bool Sharing => _s.CopyResults && (SharedForTest != null || Device.OpenTree != null && !NeedsFolder);
    /// <summary>Am Tablet muss der Ordner einmal gewählt sein.</summary>
    public bool NeedsFolder => _s.CopyFolder == null && _pose.Folders.NeedsChoice;
    internal Func<Task<SharedFolders>>? SharedForTest { get; set; }
    private SharedFolders? _shared;

    private async Task<SharedFolders> OpenSharedAsync()
    {
        if (SharedForTest != null) return await SharedForTest();
        if (_shared is { Own: not null, Others.Count: > 0 }) return _shared;
        var st = Host.Storage ?? throw new IOException("Der gemeinsame Ordner ist nicht erreichbar.");
        async Task<Avalonia.Platform.Storage.IStorageFolder?> Open(string? mark) { try { return mark == null ? null : await st.OpenFolderBookmarkAsync(mark); } catch (Exception e) when (e is not OutOfMemoryException) { return null; } }
        var root = (_s.CopyFolder != null ? await Open(_s.CopyFolder) : await _pose.Folders.OpenAsync()) ?? throw new IOException("Der gemeinsame Ordner ist nicht erreichbar.");
        string mine = _s.CopyName ?? TabletName; IResultFolder Tree(Avalonia.Platform.Storage.IStorageFolder f) => Device.OpenTree!(f.Path.OriginalString);
        static async Task<Avalonia.Platform.Storage.IStorageFolder?> Find(Avalonia.Platform.Storage.IStorageFolder? at, string name) => at == null ? null : await Task.Run(() => at.Name).ConfigureAwait(true) is var n && n.Equals(name, StringComparison.OrdinalIgnoreCase) ? at : await Folders.FindFolderAsync(at, name);
        var own = await Find(root, mine); var others = new List<(string, IResultFolder)>();
        var extra = await Open(_s.OtherFolder); var poses = _s.Folder != _s.CopyFolder ? await Open(_s.Folder) : null;
        foreach (var name in new[] { PcName, TabletName, "Ergebnisse" })
        {
            if (name == mine || name == "Ergebnisse" && _s.CopyName != null) continue;
            var f = name == PcName && extra != null ? await Find(extra, PcName) ?? extra : await Find(root, name) ?? (name == PcName ? await Find(poses, name) : null);
            if (f != null) others.Add((name, Tree(f)));
        }
        return _shared = new SharedFolders(own == null ? null : Tree(own), async () => { _shared = null; return Tree(await Folders.SubfolderAsync(root, mine)); }, others);
    }

    /// <summary>Warum der letzte Abgleich nicht ging; leer = alles in Ordnung.</summary>
    public string SyncError { get; private set; } = "";
    public event Action? Synced;
    private bool _syncing, _again;

    /// <summary>Liste mit den Ordnern abgleichen. Läuft schon einer, folgt danach noch einer.</summary>
    public async Task SyncAsync()
    {
        if (_syncing) { _again = true; return; }
        _syncing = true;
        try
        {
            do
            {
                _again = false;
                try { await Results.SyncAsync(Sharing ? await OpenSharedAsync() : null); SyncError = ""; }
                catch (Exception e) when (e is not OutOfMemoryException) { SyncError = e is IOException or UnauthorizedAccessException ? e.Message : e.GetType().Name + ": " + e.Message; _shared = null; }
            } while (_again);
        }
        finally { _syncing = false; }
        Synced?.Invoke();
    }

    /// <summary>Gemeinsamen Ordner am Tablet wählen: den, in dem auch „SwarmUI“ vom PC liegt.</summary>
    public async Task<bool> ChooseSharedAsync()
    {
        if (Host.Storage is not { CanPickFolder: true } s) return false;
        var picked = await s.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = "Gemeinsamer Ordner (darin liegt „SwarmUI“ vom PC)" }); if (picked.Count == 0) return false;
        _s.CopyFolder = await picked[0].SaveBookmarkAsync() ?? throw new IOException("Der Zugriff auf diesen Ordner lässt sich nicht merken."); _s.CopyResults = true; _shared = null; Touch(); Results.ForgetShared(); await SyncAsync(); return true;
    }

    /// <summary>Ordner mit den Ergebnissen des anderen Geräts wählen, wenn er woanders liegt. Am PC gilt er nach dem nächsten Start.</summary>
    public async Task<bool> ChooseOtherAsync()
    {
        if (Host.Storage is not { CanPickFolder: true } s) return false;
        var picked = await s.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = "Ordner mit den Ergebnissen des anderen Geräts" }); if (picked.Count == 0) return false;
        if (Device.OpenTree != null) { _s.OtherFolder = await picked[0].SaveBookmarkAsync(); _shared = null; }
        else if (picked[0].TryGetLocalPath() is { } path) { (_s.OtherPcFolders ??= new())[Environment.MachineName] = path; Results.UseOther(OtherLocal(Results.Folder, _s.DataFolder ?? Results.Folder)); }
        Touch(); await SyncAsync(); return true;
    }

    /// <summary>Woher die Bilder der Liste kommen.</summary>
    public string Origin()
    {
        string Count(int n) => n == 1 ? "1 Bild" : $"{n} Bilder"; var by = Results.Done.GroupBy(i => i.Place).ToDictionary(x => x.Key, x => x.Count());
        string text = $"Dieses Gerät: {Count(by.GetValueOrDefault(""))}"; string other = Device.OpenTree != null || SharedForTest != null ? PcName : TabletName;
        text += $"\n{(other == PcName ? "PC" : "Tablet")} („{other}“): " + (by.TryGetValue(other, out int n) ? Count(n) : "nichts gefunden"); foreach (var (place, k) in by) if (place != "" && place != other) text += $"\n„{place}“: {Count(k)}";
        return text;
    }

    public async Task DeleteAsync(IEnumerable<ResultItem> items) => await Results.DeleteAsync(items);

    /// <summary>Dasselbe Bild noch einmal, verfeinert und hochskaliert.</summary>
    public async Task RefineAsync(ResultItem r)
    {
        await Results.NeedAsync(r);
        var sent = await Task.Run(() => r.Sent) ?? throw new InvalidOperationException("Zu diesem Bild sind keine Einstellungen gespeichert.");
        await Link.EnsureAsync();
        var turbo = TurboModels.Lookup(Link.Models); string? own = null;
        // Bearbeitete Bilder: das fertige Bild nachbessern, nicht nur den Ausschnitt der Maske
        if (Inpaint.IsInpaint(sent) && r.File is { } f) own = "data:image/png;base64," + Convert.ToBase64String(await File.ReadAllBytesAsync(f));
        var p = S.BuildRefine(sent, r.Seed, id => Link.Model(id)?.Family, turbo, own);
        Queue.Add(p, 1, $"{ResultItem.RefinedCaption} (Seed {r.Seed}, ×{GenRequest.F(S.RefinerUpscale)}, Refiner {GenRequest.F(S.RefinerControl * 100)} %" + (S.RefinerModel != "" ? ", Modell " + Path.GetFileName(S.RefinerModel) : "") + (S.RefineTurbo(sent, turbo) ? S.RefineTurboNote(p) : "") + ")");
    }

    /// <summary>Ergebnis im Bearbeiter öffnen; Grundlage sind die Angaben, mit denen es entstand.</summary>
    public async Task EditAsync(ResultItem r) { await Results.NeedAsync(r); await Host.ShowFullAsync(new EditorPage(this, await File.ReadAllBytesAsync(r.File!), await Task.Run(() => r.Sent) ?? Current(), "")); }

    /// <summary>Fremdes Bild öffnen. Prompt, Modell und LoRAs kommen aus dem Bild, wenn es sie enthält, sonst aus den aktuellen Einstellungen.</summary>
    public async Task EditFileAsync(byte[] data)
    {
        var meta = ImageMeta.Read(data); var (file, note) = await Task.Run(() => EditLayers.Prepare(data)); string about = ImageMeta.Describe(meta);
        await Host.ShowFullAsync(new EditorPage(this, file, Inpaint.ForeignBase(Current(), meta), string.Join(" ", new[] { note, meta == null ? "Das Bild enthält keine Angaben, es gilt dein aktuelles Modell." : about }.Where(t => t != ""))));
    }

    private System.Text.Json.Nodes.JsonObject Current() { var s = Copy(); s.UseInitImage = s.UseControlNet = false; return s.BuildParams("", 1024, 1024, null); }

    private bool _videoRead;

    /// <summary>Video aus einem Ergebnis: Fenster zeigen und den Auftrag einreihen. Falsch = abgebrochen.</summary>
    public async Task<bool> VideoAsync(ResultItem r)
    {
        var c = await Link.EnsureAsync();
        if (Link.Videos.Count == 0) { await Host.MessageAsync("Video", "Auf dem SwarmUI-Server ist kein Videomodell installiert, z. B. MiniMax H3 oder Wan 2.2."); return false; }
        await Results.NeedAsync(r);
        var panel = new VideoPanel(this, r, await File.ReadAllBytesAsync(r.File!));
        while (await Host.ShowAsync("Video aus dem Bild", panel, true, ("Abbrechen", null), ("Video erzeugen", true)) is true)
        {
            try
            {
                var (p, what, lora) = await panel.BuildAsync();
                // Neu installierte LoRAs kennt der Server erst nach dem Neu-Einlesen (einmal je Sitzung)
                if (lora && !_videoRead) { Host.Say("SwarmUI liest die LoRAs neu ein …", 60); await c.TriggerRefreshAsync(); _videoRead = true; }
                Queue.Add(p, 1, what); Host.Say("Video ist eingereiht."); return true;
            }
            catch (InvalidOperationException ex) { await Host.MessageAsync("Video", ex.Message); }
        }
        return false;
    }

    // ================================================================= Ergebnisse

    public async Task ToggleStarAsync(ResultItem r)
    {
        if (r.ServerPath == null) throw new InvalidOperationException("Zu diesem Bild ist der Ort in SwarmUI nicht bekannt.");
        await Results.SetStarAsync(r, await (await Link.EnsureAsync()).ToggleStarAsync(r.ServerPath));
    }

    /// <summary>In SwarmUI gesetzte oder entfernte Sterne übernehmen.</summary>
    public async Task SyncStarsAsync()
    {
        if (Link.Client is not { } c || Link.Status != SwarmLink.State.Ready) return;
        try { var set = await c.ListStarredAsync(); foreach (var r in Results.Done.Where(r => r.ServerPath != null).ToList()) await Results.SetStarAsync(r, set.Contains(c.RelativePath(r.ServerPath!)), false); Results.Remember(); }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or OperationCanceledException or JsonException or IOException) { }   // Sterne sind nur Zusatz
    }

    public Task<byte[]?> ThumbAsync(ResultItem r) => Results.ThumbAsync(r, _cache);

    /// <summary>Bild vom Server für eine Kachel, verkleinert und für diese Sitzung gemerkt.</summary>
    public async Task<byte[]?> WebAsync(string? url)
    {
        if (url == null || Link.Client is not { } c) return null;
        if (_web.TryGetValue(url, out var known)) return known;
        await _load.WaitAsync();
        try
        {
            var data = await c.DownloadAsync(url);
            return _web[url] = await Task.Run(() => { var p = Images.Decode(data, 340, false); return Images.Encode(p.Data, p.Width, p.Height, false, 86); });
        }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException or OperationCanceledException or FormatException) { return null; }
        finally { _load.Release(); }
    }

    /// <summary>Entbehrliches wegwerfen, solange die App nicht zu sehen ist: Android beendet große Apps im Hintergrund zuerst.</summary>
    public void Trim() => _web.Clear();

    public string Import(byte[] file) { Images.SizeOf(file); return Images.Import(_s.DataFolder ?? Path.Combine(Path.GetTempPath(), "PoseStudio-Neu"), file); }
}
