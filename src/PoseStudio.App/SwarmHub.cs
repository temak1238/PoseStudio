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
    private readonly SemaphoreSlim _load = new(4), _copy = new(1);

    public SwarmHub(Settings s, IHost host, PosePage pose)
    {
        _s = s; Host = host; _pose = pose;
        s.Swarm ??= FromOldProgram(OldSettings) ?? new SwarmSettings(); s.Swarm.MigrateTriggers();
        string data = s.DataFolder ?? Path.Combine(Path.GetTempPath(), "PoseStudio-Neu", Guid.NewGuid().ToString("N"));
        Link = new SwarmLink(() => S); Results = new ResultList(s.ResultsFolder ?? (s.OldResults && OperatingSystem.IsWindows() ? pose.Folders.OldResults : Path.Combine(data, "Ergebnisse"))); _cache = Path.Combine(data, "Vorschau", "Ergebnisse");
        QueueFile = s.DataFolder is { } d ? Path.Combine(d, "warteschlange.json") : null;
        Queue = new GenQueue(Results, Link.EnsureAsync, QueueFile);
        Queue.Warned += t => host.Say(t, 12);
        Results.Finished += r => host.Run(() => CopyAsync(r));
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

    /// <summary>Am Tablet muss der Speicherordner einmal gewählt sein.</summary>
    public bool NeedsFolder => _s.CopyFolder == null && _pose.Folders.NeedsChoice;

    private async Task<Avalonia.Platform.Storage.IStorageFolder?> CopyTargetAsync()
    {
        Avalonia.Platform.Storage.IStorageFolder? root = _s.CopyFolder is { } own && Host.Storage is { } st ? await st.OpenFolderBookmarkAsync(own) : null; root ??= await _pose.Folders.OpenAsync();
        return root == null ? null : await Folders.SubfolderAsync(root, _s.CopyName ?? "Ergebnisse");
    }

    /// <summary>Bilder aus dem Ordner der Kopien in die Liste holen, z. B. nach einer Neuinstallation oder von einem anderen Gerät. Liefert die Anzahl.</summary>
    public async Task<int> ReadCopiesAsync()
    {
        if (NeedsFolder && !await _pose.Folders.ChooseAsync()) return 0;
        if (await CopyTargetAsync() is not { } from) throw new IOException("Der Ordner ist nicht erreichbar.");
        var files = await Folders.ListAsync(from);
        int n = 0;
        foreach (var name in files.Keys.Where(k => ResultPrune.IsResultImage(k) && !File.Exists(Path.Combine(Results.Folder, k))).ToList())
        {
            foreach (var part in new[] { name + ".json", ResultStore.PosterOf(name), name }) if (files.GetValueOrDefault(part) is Avalonia.Platform.Storage.IStorageFile f) await File.WriteAllBytesAsync(Path.Combine(Results.Folder, part), await Folders.ReadAsync(f));
            n++;
        }
        if (n > 0) Results.Merge(); return n;
    }
    public Task ChooseFolderAsync() => _pose.Folders.ChooseAsync();

    /// <summary>Dasselbe Bild noch einmal, verfeinert und hochskaliert.</summary>
    public async Task RefineAsync(ResultItem r)
    {
        var sent = await Task.Run(() => r.Sent) ?? throw new InvalidOperationException("Zu diesem Bild sind keine Einstellungen gespeichert.");
        await Link.EnsureAsync();
        var turbo = TurboModels.Lookup(Link.Models); string? own = null;
        // Bearbeitete Bilder: das fertige Bild nachbessern, nicht nur den Ausschnitt der Maske
        if (Inpaint.IsInpaint(sent) && r.File is { } f) own = "data:image/png;base64," + Convert.ToBase64String(await File.ReadAllBytesAsync(f));
        var p = S.BuildRefine(sent, r.Seed, id => Link.Model(id)?.Family, turbo, own);
        Queue.Add(p, 1, $"{ResultItem.RefinedCaption} (Seed {r.Seed}, ×{GenRequest.F(S.RefinerUpscale)}, Refiner {GenRequest.F(S.RefinerControl * 100)} %" + (S.RefinerModel != "" ? ", Modell " + Path.GetFileName(S.RefinerModel) : "") + (S.RefineTurbo(sent, turbo) ? S.RefineTurboNote(p) : "") + ")");
    }

    /// <summary>Ergebnis im Bearbeiter öffnen; Grundlage sind die Angaben, mit denen es entstand.</summary>
    public async Task EditAsync(ResultItem r) => await Host.ShowFullAsync(new EditorPage(this, await File.ReadAllBytesAsync(r.File!), await Task.Run(() => r.Sent) ?? Current(), ""));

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
        await ResultList.SetStarAsync(r, await (await Link.EnsureAsync()).ToggleStarAsync(r.ServerPath));
    }

    /// <summary>In SwarmUI gesetzte oder entfernte Sterne übernehmen.</summary>
    public async Task SyncStarsAsync()
    {
        if (Link.Client is not { } c || Link.Status != SwarmLink.State.Ready) return;
        try { var set = await c.ListStarredAsync(); foreach (var r in Results.Done.Where(r => r.ServerPath != null).ToList()) await ResultList.SetStarAsync(r, set.Contains(c.RelativePath(r.ServerPath!))); }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or OperationCanceledException or JsonException) { }   // Sterne sind nur Zusatz
    }

    private async Task CopyAsync(ResultItem r)
    {
        if (!_s.CopyResults || r.File == null || NeedsFolder) return;
        await _copy.WaitAsync();   // eins nach dem anderen, ein langsamer Speicher soll sich nicht verschlucken
        try
        {
            if (await CopyTargetAsync() is not { } to) return;
            // Mit den Angaben zum Bild, damit es sich später wieder einlesen lässt
            foreach (var f in new[] { r.File, r.File + ".json", ResultStore.PosterOf(r.File) }) if (File.Exists(f)) await Folders.WriteAsync(to, Path.GetFileName(f), await File.ReadAllBytesAsync(f));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Host.Say("Die Kopie im gewählten Ordner hat nicht geklappt: " + e.Message, 7); }
        finally { _copy.Release(); }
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
