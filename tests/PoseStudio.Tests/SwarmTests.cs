using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using PoseStudio.App;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using PoseStudio.Swarm;

namespace PoseStudio.Tests;

/// <summary>Generieren gegen einen SwarmUI-Ersatz: Verbindung, Aufträge, Warteschlange, Ergebnisse und Oberfläche.</summary>
public sealed class SwarmTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pose-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSwarm _server = new();
    public SwarmTests() => SwarmHub.OldSettings = null;
    public void Dispose() { _server.Dispose(); try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch (IOException) { } }

    private static async Task Until(Func<bool> done, string what) { for (int i = 0; i < 400; i++) { if (done()) return; await Task.Delay(25); } Assert.Fail("Zeit abgelaufen: " + what); }
    private static JsonObject Job(string prompt, int count, long seed = -1) => new() { ["prompt"] = prompt, ["images"] = count, ["seed"] = seed, ["width"] = 512, ["height"] = 512 };

    private (SwarmLink, ResultList, GenQueue) Make(string? queue = null)
    {
        var s = new SwarmSettings { Url = _server.Url }; var link = new SwarmLink(() => s); var results = new ResultList(Path.Combine(_dir, "Ergebnisse"));
        return (link, results, new GenQueue(results, link.EnsureAsync, queue) { Poll = TimeSpan.FromMilliseconds(60), Settle = TimeSpan.FromMilliseconds(200) });
    }

    /// <summary>LoRAs und ControlNets kommen bei tiefen Anima-Modellen als passende Kopie an, auch wenn der Server gerade unvollständig antwortet oder eine alte Einstellung widerspricht.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("Typ fehlt")]
    [InlineData("Abfrage scheitert einmal")]
    [InlineData("Liste ohne Kopien")]
    [InlineData("alte Einstellung")]
    [InlineData("Modell anfangs nicht in der Liste")]
    public async Task Anima_Kopien_passen_zum_Modell(string trouble)
    {
        _server.Deep = trouble != "Modell anfangs nicht in der Liste"; _server.HideTypes = trouble == "Typ fehlt"; _server.HideCopies = trouble == "Liste ohne Kopien" ? 1 : 0;
        using var c = new SwarmClient(_server.Url) { ModelBlocks = trouble == "alte Einstellung" ? new Dictionary<string, int> { ["Anima/tief-52"] = 28, ["Anima/tief-40"] = 28 } : null };
        await c.ConnectAsync(); foreach (var t in new[] { "Stable-Diffusion", "LoRA", "ControlNet" }) await c.ListModelsAsync(t); _server.Deep = true;
        foreach (var (model, end) in new[] { ("Anima/tief-52", "-3.8B"), ("Anima/tief-40", "-2.9B"), ("Anima/klein", "") })
        {
            if (trouble == "Abfrage scheitert einmal") _server.FailHeaders = 1;
            // auch mit der falschen Kopie im Auftrag, z. B. nach einem Modellwechsel
            foreach (var lora in new[] { "Stil/a", "Stil/a-2.9B" })
            {
                var p = new JsonObject { ["model"] = model, ["prompt"] = "x <lora:Stil/a:0.5>", ["loras"] = new JsonArray(lora), ["controlnetmodel"] = "pose" };
                Assert.Empty(await c.PrepareAsync(p)); Assert.Equal("Stil/a" + end, p["loras"]![0]!.ToString()); Assert.Equal("pose" + end, p["controlnetmodel"]!.ToString()); Assert.Equal($"x <lora:Stil/a{end}:0.5>", p["prompt"]!.ToString());
            }
        }
        var other = new JsonObject { ["model"] = "Anima/sdxl", ["loras"] = new JsonArray("Stil/a") }; if (trouble == "Typ fehlt") { Assert.Empty(await c.PrepareAsync(other)); Assert.Equal("Stil/a", other["loras"]![0]!.ToString()); }
    }

    /// <summary>Ohne passende Kopie wird gewarnt, auch bei LoRAs ohne Typangabe; LoRAs, die schon für das tiefe Modell gemacht sind, bleiben ohne Warnung.</summary>
    [Fact]
    public Task Fehlende_Anima_Kopie_wird_gemeldet() => ViewTests.Run(async () =>
    {
        _server.Deep = true; var (_, _, queue) = Make(); var said = new List<string>(); queue.Warned += said.Add;
        JsonObject With(string model, params string[] loras) { var p = Job("eins", 1, 5); p["model"] = model; p["loras"] = new JsonArray(loras.Select(l => (JsonNode?)l).ToArray()); return p; }
        queue.Add(With("Anima/tief-40", "Stil/teil", "Stil/a", "Stil/eigen40"), 1, "a"); await Until(() => !queue.Running && queue.Waiting == 0, "Auftrag"); Assert.Contains("teil wirkt", Assert.Single(said)); Assert.DoesNotContain("eigen40", said[0]); Assert.Contains("-2.9B", said[0]);
        Assert.Equal(["Stil/teil", "Stil/a-2.9B", "Stil/eigen40"], _server.Jobs[^1]["loras"]!.AsArray().Select(l => l!.ToString()));
        queue.Add(With("Anima/klein", "Stil/teil", "Stil/a"), 1, "b"); await Until(() => _server.Jobs.Count == 2 && !queue.Running, "Auftrag 2"); Assert.Single(said);
        queue.Add(With("Anima/tief-52", "Stil/eigen40", "Stil/a"), 1, "c"); await Until(() => _server.Jobs.Count == 3 && !queue.Running, "Auftrag 3"); Assert.Contains("eigen40 (40 Blöcke) passt nicht", said[1]);
    });

    [Fact]
    public Task Aufträge_laufen_nacheinander_und_Ergebnisse_bleiben() => ViewTests.Run(async () =>
    {
        var (_, results, queue) = Make();
        queue.Add(Job("eins", 2, 100), 2, "erster"); queue.Add(Job("zwei", 1), 1, "zweiter"); Assert.Equal(3, results.Items.Count);
        await Until(() => !queue.Running && queue.Waiting == 0, "Warteschlange");
        Assert.Equal(["eins", "zwei"], _server.Jobs.Select(j => j["prompt"]!.ToString())); Assert.Equal(3, results.Done.Count()); Assert.Contains(results.Done, r => r.Seed == 101); Assert.Contains("Fertig", queue.Status);
        var again = new ResultList(results.Folder); Assert.Equal(results.Items.Select(i => i.File).Order(), again.Items.Select(i => i.File).Order()); Assert.Equal("eins", again.Items.First(i => i.Seed == 100).Sent!["prompt"]!.ToString());
        Assert.NotNull(await again.ThumbAsync(again.Items[0], Path.Combine(_dir, "klein")));
    });

    [Fact]
    public Task Nach_Verbindungsabbruch_werden_Bilder_geholt_und_fehlende_neu_gerechnet() => ViewTests.Run(async () =>
    {
        var (_, results, queue) = Make(); _server.DropAfter = 1; _server.Lose = 1;   // Bild 1 kommt an, Bild 2 geht verloren, 3 und 4 stehen nur in der Historie
        queue.Add(Job("abbruch", 4, 500), 4, "vier Bilder");
        await Until(() => results.Done.Count() == 4 && !queue.Running && queue.Recovering == 0, "Nachholen");
        Assert.Equal([500L, 501, 502, 503], results.Done.Select(r => r.Seed).Order()); Assert.Equal(2, _server.Jobs.Count); Assert.Equal("501", _server.Jobs[1]["seed"]!.ToString()); Assert.Equal("1", _server.Jobs[1]["images"]!.ToString());
        Assert.Equal(4, results.Done.Select(r => r.File).Distinct().Count());
    });

    [Fact]
    public Task Ohne_Server_hält_die_Warteschlange_an_und_übersteht_einen_Neustart() => ViewTests.Run(async () =>
    {
        string file = Path.Combine(_dir, "warteschlange.json"); Directory.CreateDirectory(_dir); var results = new ResultList(Path.Combine(_dir, "Ergebnisse"));
        var down = new GenQueue(results, () => throw new InvalidOperationException("Keine Verbindung"), file);
        down.Add(Job("später", 1, 7), 1, "wartet"); await Until(() => down.Paused, "Pause"); Assert.Equal(1, down.Waiting); Assert.Contains("angehalten", down.Status);
        await down.Saved; var open = GenQueue.Pending(file)!; Assert.Equal(1, GenQueue.CountOf(open));
        var (_, fresh, queue) = Make(file); queue.Restore(open, true); await Until(() => fresh.Done.Any(), "Fortsetzen");
        Assert.Equal(7, fresh.Done.Single().Seed); await Until(() => !queue.Running, "Ende"); await queue.Saved; Assert.Null(GenQueue.Pending(file));
        down.ClearWaiting(); Assert.Empty(results.Items);
    });

    [Fact]
    public Task Kopieren_in_vollen_Ordner_hält_die_Oberfläche_nicht_an() => ViewTests.Run(async () =>
    {
        // Wie Android: jeder Zugriff blockiert, und schon der Name einer Datei ist eine eigene Abfrage
        var target = SlowItem.Folder("Ergebnisse", 400); var root = SlowItem.Folder("Bilder"); SlowItem.Of(root).Files["Ergebnisse"] = target; var files = SlowItem.Of(target).Files; SlowItem.OnUi = 0;
        var gap = System.Diagnostics.Stopwatch.StartNew(); double longest = 0; var beat = new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(10), Avalonia.Threading.DispatcherPriority.Send, (_, _) => { longest = Math.Max(longest, gap.Elapsed.TotalMilliseconds); gap.Restart(); }); beat.Start();
        await Task.Delay(100); longest = 0;
        var into = await Folders.SubfolderAsync(root, "Ergebnisse"); Assert.Same(target, into);
        await Folders.WriteAsync(into, "neu.png", new byte[1 << 20]); await Folders.WriteAsync(into, "neu.png", new byte[5]); Assert.Equal(5, SlowItem.Of(files["neu.png"]).Data.Length); Assert.Equal(5, (await Folders.ReadAsync((Avalonia.Platform.Storage.IStorageFile)files["neu.png"])).Length);
        Assert.Equal(401, (await Folders.ListAsync(into)).Count); Assert.Null(await Folders.FindFolderAsync(root, "fehlt"));
        beat.Stop(); Assert.Equal(0, SlowItem.OnUi); Assert.True(longest < 400, $"Oberfläche stand {longest:0} ms");
    });

    [Fact]
    public Task Abbruch_Protokoll_im_Menü() => ViewTests.Run(async () =>
    {
        Device.Exits = () => "Pose Studio, Android 16\n" + string.Join("\n", Enumerable.Range(1, 60).Select(i => $"27.12.2026 08:{i % 60:00}:00: reagierte nicht, Speicher 900 MB"));
        try
        {
            var (win, view) = await ViewTests.Open(600, 900); view.OpenMenu(); await ViewTests.Settle(win); var item = view.MenuContent.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Letzte Abbrüche der App …");
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); await Task.Delay(100); await ViewTests.Settle(win); Assert.NotNull(view.Dialog); ViewTests.CheckFits(win); ViewTests.Shot(win, "abbrueche"); ((IHost)view).Close(null); win.Close();
        }
        finally { Device.Exits = null; }
    });

    [Fact]
    public Task Abbrechen_wirkt_auch_während_des_Verbindens() => ViewTests.Run(async () =>
    {
        var s = new SwarmSettings { Url = _server.Url }; var link = new SwarmLink(() => s); var results = new ResultList(Path.Combine(_dir, "Ergebnisse")); var gate = new TaskCompletionSource();
        var queue = new GenQueue(results, async () => { await gate.Task; return await link.EnsureAsync(); }, null); queue.Add(Job("eins", 1), 1, "a"); queue.Add(Job("zwei", 1), 1, "b"); await queue.CancelAsync(); gate.SetResult();
        await Until(() => !queue.Running && queue.Waiting == 0, "Ende"); Assert.Equal("zwei", Assert.Single(_server.Jobs)["prompt"]!.ToString()); Assert.Single(results.Items);
    });

    [Fact]
    public Task Große_Warteschlange_wird_im_Hintergrund_gesichert() => ViewTests.Run(async () =>
    {
        string file = Path.Combine(_dir, "warteschlange.json"); Directory.CreateDirectory(_dir); var (_, results, queue) = Make(file); _server.Hang = true; string image = "data:image/png;base64," + new string('+', 6_000_000); var clock = new System.Diagnostics.Stopwatch();
        for (int i = 0; i < 6; i++) { var p = Job("groß " + i, 1, i + 1); p["initimage"] = image; clock.Start(); queue.Add(p, 1, "Bild " + i); clock.Stop(); }
        Assert.True(clock.ElapsedMilliseconds < 400, $"Einreihen dauerte {clock.ElapsedMilliseconds} ms"); await queue.Saved;
        var open = GenQueue.Pending(file)!; Assert.Equal(6, GenQueue.CountOf(open)); Assert.Equal(image, open["waiting"]![0]!["p"]!["initimage"]!.ToString());
        queue.ClearWaiting(); await queue.CancelAsync(); await Until(() => !queue.Running, "Ende"); await queue.Saved; Assert.Null(GenQueue.Pending(file));
    });

    [Fact]
    public Task Neues_Fenster_zeigt_dieselbe_Oberfläche_weiter() => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "ein Test", Count = 1 };
        var (win, view) = await ViewTests.Open(1280, 800, s); view.GoTo(Area.Generate); await Until(() => view.Hub.Link.Status == SwarmLink.State.Ready, "Verbindung"); view.Hub.Replace(() => view.Hub.Link.UseModel(view.Hub.Link.Model("Illustrious/wai")!));
        _server.Hang = true; await view.Hub.GenerateAsync(); await Until(() => _server.Jobs.Count == 1, "Start"); view.Hidden();
        win.Content = null; win.Close(); _server.Hang = false; await Until(() => view.Hub.Results.Done.Count() == 1, "Bild ohne Fenster");
        var next = new Window { Width = 800, Height = 1280, Content = view }; next.Show(); await ViewTests.Settle(next); view.Resumed(); await Task.Delay(150); await ViewTests.Settle(next); ViewTests.CheckFits(next); Assert.Single(view.Generate.Strip); Assert.Equal(Area.Generate, view.Area); ViewTests.Shot(next, "neues-fenster");
        view.GoTo(Area.Pose); await ViewTests.Settle(next); view.GoTo(Area.Results); await Task.Delay(150); await ViewTests.Settle(next); Assert.Equal(1, view.Results.Shown); next.Close();
    });

    [Fact]
    public Task Geschrumpfte_Bildleiste_kommt_nach_einer_Pause_zurück() => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.Scale = 130; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "ein Test", Count = 1 };
        var (win, view) = await ViewTests.Open(800, 1280, s); view.GoTo(Area.Generate); await Until(() => view.Hub.Link.Status == SwarmLink.State.Ready, "Verbindung"); view.Hub.Replace(() => view.Hub.Link.UseModel(view.Hub.Link.Model("Illustrious/wai")!));
        for (int i = 1; i <= 2; i++) { await view.Hub.GenerateAsync(); await Until(() => view.Hub.Results.Done.Count() == i, "Bild " + i); }
        await Until(() => !view.Hub.Queue.Running, "Ende"); await Task.Delay(300); await ViewTests.Settle(win); var parts = view.Generate.Floating; var good = parts.Select(f => f.Bounds).ToList(); Assert.Equal(4, good.Count(b => b.Width > 0 && b.Height > 0));   // alles außer „Neueres Bild“
        void Break() { foreach (var f in parts) f.Arrange(default); Assert.All(parts, f => Assert.Equal(0, f.Bounds.Height)); }
        Break(); view.Resumed(); await ViewTests.Settle(win); Assert.Equal(good, parts.Select(f => f.Bounds));                    // Rückkehr in die App
        Break(); view.SaveButton.IsVisible = true; await ViewTests.Settle(win); Assert.Equal(good, parts.Select(f => f.Bounds));   // ohne Rückmeldung von Android: beim nächsten Layout
        foreach (var area in Enum.GetValues<Area>()) { view.GoTo(area); await ViewTests.Settle(win); int laid = 0; void Count(object? o, EventArgs e) => laid++; view.LayoutUpdated += Count; await Task.Delay(300); view.LayoutUpdated -= Count; Assert.True(laid < 4, $"{area}: Layout kommt nicht zur Ruhe ({laid})"); Assert.True(view.Fits(), $"{area}: meldet fehlende Teile"); }
        win.Close();
    });

    [Fact]
    public Task Abbrechen_verwirft_nur_den_laufenden_Auftrag() => ViewTests.Run(async () =>
    {
        var (_, results, queue) = Make(); _server.Hang = true; queue.Add(Job("hängt", 1), 1, "hängt"); queue.Add(Job("danach", 1), 1, "danach");
        await Until(() => _server.Jobs.Count == 1, "Start"); await queue.CancelAsync(); await Until(() => !queue.Running && queue.Waiting == 0, "zweiter Auftrag");
        Assert.Equal("danach", results.Done.Single().Sent!["prompt"]!.ToString());
    });

    [Fact]
    public Task Modellwechsel_nimmt_passendes_ControlNet_und_alte_Einstellungen_lassen_sich_lesen() => ViewTests.Run(async () =>
    {
        var s = new SwarmSettings { Url = _server.Url, Model = "Anima/base" }; var link = new SwarmLink(() => s); Assert.True(await link.ConnectAsync());
        Assert.Equal(2, link.Models.Count); Assert.Equal("anima_3dpose", s.ControlModel); Assert.Equal(["anima_3dpose"], link.ControlNetsFor(s.Model));
        Assert.Contains("SDXL", link.UseModel(link.Model("Illustrious/wai")!)); Assert.True(s.ControlFromImage); Assert.Equal("noob-depth", s.ControlModel);
        link.UseModel(link.Model("Anima/base")!); Assert.Equal("anima_3dpose", s.ControlModel);
        var bad = new SwarmLink(() => new SwarmSettings { Url = "http://localhost:1" }); Assert.False(await bad.ConnectAsync()); Assert.StartsWith("Keine Verbindung", bad.Text);
        var old = SwarmHub.Parse("""{"UiTheme":"Hell","Swarm":{"Url":"http://x:1","Model":"M","Loras":[{"Name":"a","Weight":0.5}],"Base":{"clipskip":2},"Profiles":{"P":{"Prompt":"hallo"}}}}""")!;
        Assert.Equal("a", old.Loras[0].Name); Assert.Equal("hallo", old.Profiles["P"].Prompt); Assert.Equal("2", old.Base!["clipskip"]!.ToString()); Assert.Null(SwarmHub.Parse("{}"));
    });

    [Fact]
    public Task Aufräumen_behält_neue_Bilder_und_Sterne() => ViewTests.Run(async () =>
    {
        var list = new ResultList(Path.Combine(_dir, "Ergebnisse")); var now = new DateTime(2026, 12, 26);
        async Task<ResultItem> Add(string day, bool star) { var i = list.AddPlaceholders(1, "")[0]; await list.FillAsync(i, FakeSwarm.Png, $"raw/{day}/b.png", 1, new JsonObject(), "Bild", 0); await list.SetStarAsync(i, star); return i; }
        var old = await Add("2026-11-01", false); var starred = await Add("2026-11-01", true); var fresh = await Add("2026-12-26", false); string orphan = Path.Combine(list.Folder, "alt.png"); File.WriteAllBytes(orphan, FakeSwarm.Png); File.SetLastWriteTime(orphan, now.AddDays(-90));
        await list.SyncAsync(); Assert.Equal(4, list.Items.Count); Assert.Equal(["alt.png", Path.GetFileName(old.File)], list.ToPrune(3, true, now).Select(i => Path.GetFileName(i.File)).Order());
        await list.DeleteAsync(list.ToPrune(3, true, now)); Assert.Equal([fresh, starred], list.Items); Assert.False(File.Exists(orphan) || File.Exists(old.File!) || File.Exists(old.File + ".json")); Assert.Equal(2, new ResultList(list.Folder).Items.Count);
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    public Task Oberfläche_generiert_zeigt_und_bessert_nach(int w, int h) => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "ein Test", Count = 2, Segments = { SegmentRefiners.FromPreset(SegmentRefiners.Presets[0], []) }, Loras = { new SwarmLora { Name = "Stil/tusche" } } };
        var (win, view) = await ViewTests.Open(w, h, s); view.GoTo(Area.Generate); await Until(() => view.Hub.Link.Status == SwarmLink.State.Ready, "Verbindung");
        await Assert.ThrowsAsync<InvalidOperationException>(() => view.Hub.GenerateAsync()); Assert.Empty(_server.Jobs); view.Hub.Replace(() => view.Hub.Link.UseModel(view.Hub.Link.Model("Illustrious/wai")!)); string size = w > h ? "quer" : "hoch";
        foreach (string tab in new[] { "Prompt", "Modell", "Vorlage", "Feinschliff" })
        {
            view.Side.GetVisualDescendants().OfType<RadioButton>().First(b => b.Content is string t && t == tab && b.IsEffectivelyVisible).IsChecked = true; await Task.Delay(180); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"gen-{size}-{tab}");
        }
        var box = view.Side.GetLogicalDescendants().OfType<TextBox>().First(t => t.Text == "ein Test"); box.Text = "etwas ganz anderes"; await ViewTests.Settle(win); Assert.Equal("etwas ganz anderes", s.Swarm.Prompt);
        view.Side.GetLogicalDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Prompt: Zurück").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); await ViewTests.Settle(win); Assert.Equal("ein Test", s.Swarm.Prompt);
        await view.Hub.GenerateAsync(); await Until(() => view.Hub.Results.Done.Count() == 2, "Bilder"); await Task.Delay(200); await ViewTests.Settle(win); ViewTests.Shot(win, $"gen-{size}-fertig");
        Assert.Contains("ein Test", _server.Jobs[0]["prompt"]!.ToString()); Assert.Contains("<segment:", _server.Jobs[0]["prompt"]!.ToString());
        view.GoTo(Area.Results); await Task.Delay(150); await ViewTests.Settle(win); ViewTests.CheckFits(win); Assert.Equal(2, view.Results.Shown); Assert.NotNull(view.Results.Selected); ViewTests.Shot(win, $"erg-{size}");
        await view.Hub.ToggleStarAsync(view.Results.Selected!); Assert.True(view.Results.Selected!.Starred);
        await view.Hub.RefineAsync(view.Results.Selected); await Until(() => view.Hub.Results.Done.Count() == 3, "Nachbessern"); Assert.True(_server.Jobs[^1].ContainsKey("refinerupscale")); Assert.Equal(view.Results.Selected.Seed.ToString(), _server.Jobs[^1]["seed"]!.ToString());
        _ = view.Results.OpenAsync(view.Results.Selected); await Task.Delay(150); await ViewTests.Settle(win); ViewTests.Shot(win, $"gross-{size}"); ((IHost)view).Close(null);
        view.SaveState(); Assert.Equal("ein Test", Settings.Load(_dir).Swarm!.Prompt);
        win.Close();
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    public Task Server_und_Standardwerte_in_eigenen_Fenstern(int w, int h) => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.GenerateTab = "Modell"; s.Swarm = new SwarmSettings { Url = "http://localhost:1", Prompt = "ein Test", Count = 1 };
        var (win, view) = await ViewTests.Open(w, h, s); string size = w > h ? "quer" : "hoch"; view.GoTo(Area.Generate); await Until(() => view.Hub.Link.Status == SwarmLink.State.Failed, "Fehlschlag"); await Task.Delay(200); await ViewTests.Settle(win);
        T Find<T>(string name) where T : Control => win.GetVisualDescendants().OfType<T>().First(c => c.IsEffectivelyVisible && (Avalonia.Automation.AutomationProperties.GetName(c) == name || (c as ContentControl)?.Content as string == name));
        void Press(string name) => Find<Button>(name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        ViewTests.CheckFits(win); Press("Keine Verbindung: Server einstellen …"); await ViewTests.Settle(win); Find<TextBox>("Adresse von SwarmUI").Text = _server.Url; await ViewTests.Settle(win); Press("Verbinden");
        await Until(() => view.Hub.Link.Status == SwarmLink.State.Ready, "Verbindung"); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"server-{size}"); Find<ToggleSwitch>("Ordner nach Hoch, Quer und Quadrat trennen").IsChecked = true; await ViewTests.Settle(win); Assert.True(s.SortByShape); Press("Fertig"); await ViewTests.Settle(win);
        await view.Generate.ReloadAsync(); Assert.Equal(1, _server.Refreshes);
        view.Hub.Replace(() => view.Hub.Link.UseModel(view.Hub.Link.Model("Illustrious/wai")!));
        var open = view.Generate.ShowDefaultsAsync(); await Task.Delay(200); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"werte-{size}");
        s.DefaultSteps = 31; s.DefaultCfg = 4.5; s.DefaultSampler = "euler"; Press("Fertig"); await open; await Task.Delay(200); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"modell-{size}");
        Assert.Contains(win.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Schritte (0 = Standard: 31)"); Assert.Equal(0, view.Hub.S.Steps);
        async Task<System.Text.Json.Nodes.JsonObject> Send() { int n = _server.Jobs.Count; await view.Hub.GenerateAsync(); await Until(() => _server.Jobs.Count == n + 1 && !view.Hub.Queue.Running, "Auftrag"); return _server.Jobs[^1]; }
        var p = await Send(); Assert.Equal("31", p["steps"]!.ToString()); Assert.Equal("4.5", p["cfgscale"]!.ToString()); Assert.Equal("euler", p["sampler"]!.ToString()); Assert.False(p.ContainsKey("scheduler"));
        view.Hub.S.Steps = 12; view.Hub.S.Sampler = "dpmpp_2m"; p = await Send(); Assert.Equal("12", p["steps"]!.ToString()); Assert.Equal("dpmpp_2m", p["sampler"]!.ToString()); Assert.Equal("4.5", p["cfgscale"]!.ToString());
        open = view.Generate.ShowDefaultsAsync(); await ViewTests.Settle(win); Press("Alle wie im Modell"); await ViewTests.Settle(win); Press("Fertig"); await open; view.Hub.S.Steps = 0; view.Hub.S.Sampler = ""; p = await Send(); Assert.False(p.ContainsKey("steps") || p.ContainsKey("cfgscale") || p.ContainsKey("sampler")); win.Close();
    });

    [Fact]
    public async Task Ordner_nach_Hoch_Quer_und_Quadrat()
    {
        Assert.Equal(["Hoch", "Quer", "Quadrat", "Quadrat", "Hoch"], new[] { (832, 1216), (1216, 832), (1024, 1024), (1024, 1040), (960, 1024) }.Select(x => SwarmClient.ShapeOf(x.Item1, x.Item2)));
        Assert.Equal("Hoch/[seed]", SwarmClient.WithFolder("[seed]", "Hoch")); Assert.Equal("raw/[day]/Quer/[seed]", SwarmClient.WithFolder("raw/[day]/[seed]", "Quer"));
        bool on = false; using var c = new SwarmClient(_server.Url) { SortByShape = () => on }; string? Sent() => _server.Jobs[^1]["overrideoutpathformat"]?.ToString();
        async Task Go(int w, int h, string? old = null) { var p = Job("x", 1, 5); p["width"] = w; p["height"] = h; if (old != null) p["overrideoutpathformat"] = old; await c.GenerateAsync(p, null, default); Assert.Equal(old, p["overrideoutpathformat"]?.ToString()); }
        await Go(832, 1216, "alt"); Assert.Null(Sent()); on = true; await Go(832, 1216); Assert.Equal("raw/[year]-[month]-[day]/Hoch/[seed]-[model]", Sent()); await Go(1216, 832, "alt"); Assert.Equal("raw/[year]-[month]-[day]/Quer/[seed]-[model]", Sent());
        _server.PathFormat = "[seed]"; await Go(512, 512); Assert.Equal("Quadrat/[seed]", Sent()); _server.PathFormat = null; await Go(832, 1216); Assert.Null(Sent());
        var t = new SwarmSettings(); t.ImportFrom(new JsonObject { ["prompt"] = "x", ["overrideoutpathformat"] = "alt" }, null); Assert.False(t.Base!.ContainsKey("overrideoutpathformat"));
    }

    [Fact]
    public void Text_Encoder_folgt_der_Modellfamilie()
    {
        const string key = "qwenmodel"; var s = new SwarmSettings { Model = "a", Prompt = "x" }; string Family(string id) => id switch { "a" => "anima", "z" => "z-image", _ => "stable-diffusion-xl-v1" };
        Assert.False(s.BuildParams("", 512, 512, null).ContainsKey(key)); s.TextEncoder = "hades"; var sent = s.BuildParams("", 512, 512, null); Assert.Equal("hades", sent[key]!.ToString()); Assert.Contains(ResultDetails.Rows(sent), r => r is { Label: "Text-Encoder", Value: "hades" });
        // Nachbessern: gleiche Familie behält ihn, eine andere mit eigenem Encoder bekommt den üblichen
        Assert.Equal("hades", s.BuildRefine(sent, 1, Family)[key]!.ToString()); s.RefinerModel = "i"; Assert.Equal("hades", s.BuildRefine(sent, 1, Family)[key]!.ToString()); s.RefinerModel = "z"; Assert.False(s.BuildRefine(sent, 1, Family).ContainsKey(key));
        var other = (JsonObject)sent.DeepClone(); other["model"] = "i"; other.Remove(key); s.RefinerModel = "a"; Assert.Equal("hades", s.BuildRefine(other, 1, Family)[key]!.ToString());
        // Wechsel der Familie, Profil und Übernahme
        s.SwitchFamily("anima", "stable-diffusion-xl-v1"); s.Model = "i"; Assert.Equal("", s.TextEncoder); Assert.Equal("hades", s.EncoderFor("anima", Family(s.Model))); Assert.Equal("hades", s.BuildRefine(other, 1, Family)[key]!.ToString());
        Assert.Equal("hades", s.CloneProfile().TextEncoderByFamily["anima"]); s.SwitchFamily("stable-diffusion-xl-v1", "anima"); Assert.Equal("hades", s.TextEncoder);
        var t = new SwarmSettings(); t.ImportFrom(sent, null); Assert.Equal("hades", t.TextEncoder); Assert.False(t.Base!.ContainsKey(key)); t.ImportFrom(other, null); Assert.Equal("", t.TextEncoder);
        // Bearbeiten: anderes Modell aus anderer Familie, fremdes Bild
        JsonObject Edit(Inpaint.Options o) => Inpaint.Build(sent, "b", "m", 512, 512, (10, 10, 50, 50), o); Assert.Equal("hades", Edit(new())[key]!.ToString()); Assert.False(Edit(new() { Model = "i", FamilyVae = "None" }).ContainsKey(key)); Assert.Equal("neu", Edit(new() { Model = "z", FamilyVae = "None", FamilyEncoder = "neu" })[key]!.ToString());
        Assert.False(Inpaint.ForeignBase(sent, other).ContainsKey(key)); Assert.Equal("hades", Inpaint.ForeignBase(sent, null)[key]!.ToString());
    }

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    public Task Text_Encoder_wählen(int w, int h) => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.GenerateTab = "Modell"; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "ein Test", Count = 1, Model = "Anima/base" };
        var (win, view) = await ViewTests.Open(w, h, s); view.GoTo(Area.Generate); await Until(() => view.Hub.Link.Status == SwarmLink.State.Ready, "Verbindung"); await Task.Delay(300); await ViewTests.Settle(win);
        ComboBox? Box() => win.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == "Text-Encoder");
        Assert.NotNull(Box()); int at = Box()!.Items.Cast<object>().ToList().FindIndex(i => i.ToString()!.Contains("HaDeS")); Assert.True(at > 0); Box()!.BringIntoView(); Box()!.SelectedIndex = at; await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"encoder-{w}");
        Assert.Equal("Qwen_HaDeS_T100", view.Hub.S.TextEncoder); await view.Hub.GenerateAsync(); await Until(() => view.Hub.Results.Done.Count() == 1 && !view.Hub.Queue.Running, "Bild"); Assert.Equal("Qwen_HaDeS_T100", _server.Jobs[^1]["qwenmodel"]!.ToString());
        view.Hub.Replace(() => view.Hub.Link.UseModel(view.Hub.Link.Model("Illustrious/wai")!)); await Task.Delay(300); await ViewTests.Settle(win); Assert.Null(Box()); await view.Hub.GenerateAsync(); await Until(() => view.Hub.Results.Done.Count() == 2 && !view.Hub.Queue.Running, "Bild 2"); Assert.False(_server.Jobs[^1].ContainsKey("qwenmodel")); win.Close();
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    [InlineData(600, 900)]
    public Task Generieren_blättert_per_Wischen_und_Pfeilknöpfen(int w, int h) => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "ein Test", Count = 3, Model = "Illustrious/wai" };
        var (win, view) = await ViewTests.Open(w, h, s); view.GoTo(Area.Generate); await view.Hub.GenerateAsync(); await Until(() => view.Hub.Results.Done.Count() == 3 && !view.Hub.Queue.Running, "Bilder"); await Task.Delay(300); await ViewTests.Settle(win);
        var page = view.Generate; var done = view.Hub.Results.Done.ToList(); int At() => done.IndexOf(page.ShownItem!); Button? Arrow(string name) => win.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == name);
        var viewer = win.GetVisualDescendants().OfType<ImageViewer>().First(v => v.IsEffectivelyVisible); var mid = Avalonia.VisualExtensions.TranslatePoint(viewer, new Avalonia.Point(viewer.Bounds.Width / 2, viewer.Bounds.Height / 2), win)!.Value;
        async Task Swipe(double dx) { var t = win.TouchBegin(mid); for (int i = 1; i <= 4; i++) win.TouchMove(t, mid + new Avalonia.Point(dx * i / 4, 0)); win.TouchEnd(t, mid + new Avalonia.Point(dx, 0)); await Task.Delay(350); await ViewTests.Settle(win); }
        Avalonia.Rect Where(Control c) => new(Avalonia.VisualExtensions.TranslatePoint(c, default, win)!.Value, c.Bounds.Size);
        async Task Click(string name) { var c = Where(Arrow(name)!).Center; win.MouseDown(c, Avalonia.Input.MouseButton.Left); win.MouseUp(c, Avalonia.Input.MouseButton.Left); await Task.Delay(350); await ViewTests.Settle(win); }
        page.Step(-5); await Task.Delay(350); await ViewTests.Settle(win); Assert.Equal(0, At()); Assert.Null(Arrow("Neueres Bild")); await Swipe(200); Assert.Equal(0, At()); await Swipe(-200); Assert.Equal(1, At()); Assert.False(Where(Arrow("Älteres Bild")!).Intersects(Where(view.FoldButton))); ViewTests.CheckFits(win); ViewTests.Shot(win, $"gen-pfeile-{w}");
        await Click("Älteres Bild"); Assert.Equal(2, At()); Assert.Null(Arrow("Älteres Bild")); await Click("Neueres Bild"); Assert.Equal(1, At()); await Swipe(200); Assert.Equal(0, At()); Assert.Single(win.GetVisualDescendants().OfType<ImageViewer>().Where(v => v.IsEffectivelyVisible)); win.Close();   // Wischen öffnet nicht die Großansicht
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    public Task Charakter_suchen_und_Prompt_verbessern(int w, int h) => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "1girl, red dress, day", AnimaDexUrl = _server.Url, AnimaDexWithTags = true, Llm = { Local = true, LocalUrl = _server.Url } };
        var (win, view) = await ViewTests.Open(w, h, s); string size = w > h ? "quer" : "hoch"; view.GoTo(Area.Generate); await Until(() => view.Hub.Link.Status == SwarmLink.State.Ready, "Verbindung"); await Task.Delay(200); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"prompt-{size}");
        T? Get<T>(string name) where T : Control => win.GetVisualDescendants().OfType<T>().LastOrDefault(c => c.IsEffectivelyVisible && (Avalonia.Automation.AutomationProperties.GetName(c) == name || (c as ContentControl)?.Content as string == name));
        async Task Press(string name) { Get<Button>(name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); await ViewTests.Settle(win); }
        await Press("Charakter suchen"); await Until(() => Get<Button>("Anna") != null, "erste Treffer"); Assert.Null(Get<Button>("Mehr zeigen")); Assert.Null(Get<Button>("Charakter entfernen")); Get<TextBox>("Suchen")!.Text = "frie"; await Until(() => Get<Button>("Frieren") != null, "Suche"); await Task.Delay(150); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"dex-{size}");
        await Press("Frieren"); Assert.Equal("frieren, sousou no frieren, white hair, elf", view.Hub.S.Character); Assert.Equal("frieren, sousou no frieren", view.Hub.S.CharacterTrigger); Assert.NotNull(Get<Button>("Charakter entfernen")); ViewTests.CheckFits(win); ViewTests.Shot(win, $"dexwahl-{size}"); await Press("Fertig"); await Task.Delay(200); await ViewTests.Settle(win); Assert.NotNull(Get<Button>("Charakter entfernen")); ViewTests.CheckFits(win); ViewTests.Shot(win, $"dexfeld-{size}");
        await Press("Künstler suchen"); await Until(() => Get<Button>("Maler") != null, "Künstler"); await Press("Maler"); Assert.Equal("@maler \\(stil\\)", view.Hub.S.Style);
        await Press("Künstler entfernen"); Assert.Equal("", view.Hub.S.Style); Assert.Null(Get<Button>("Künstler entfernen")); await Press("Maler"); await Press("Fertig"); await Task.Delay(200); await ViewTests.Settle(win);
        await Press("Künstler entfernen"); await Press("Charakter entfernen"); Assert.Equal(("", "", "", 0), (view.Hub.S.Style, view.Hub.S.Character, view.Hub.S.CharacterTrigger, view.Hub.S.CharacterTags.Count)); Assert.Equal("", Get<TextBox>("Charakter")!.Text ?? ""); Assert.Equal("", Get<TextBox>("Stil")!.Text ?? ""); Assert.Null(Get<Button>("Charakter entfernen"));
        await Press("Verbessern …"); await Until(() => Get<Button>("Modelle laden") != null, "Einrichtung"); await Press("Modelle laden"); await Until(() => view.Hub.S.Llm.LocalModel == "testmodell", "Modelle"); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"llm-{size}"); await Press("Fertig");
        await Until(() => Get<Button>("Vorschlag holen") != null, "Assistent"); await Press("Vorschlag holen"); await Until(() => Get<TextBox>("Vorschlag")?.Text?.Contains("quatschwort") == true, "Vorschlag"); await Task.Delay(100); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"assist-{size}");
        Assert.Contains("red dress", _server.Questions[0]); await Press("Unbekannte Tags entfernen"); await Press("Übernehmen"); Assert.Equal("1girl, red dress, night", view.Hub.S.Prompt); await Task.Delay(200); await Press("Prompt: Zurück"); Assert.Equal("1girl, red dress, day", view.Hub.S.Prompt);
        _ = view.Generate.AssistAsync(AssistPanel.ToJpeg(FakeSwarm.Png)); await Until(() => Get<Button>("Vorschlag holen") != null, "Bild"); await Press("Vorschlag holen"); await Until(() => _server.Questions.Count == 2 && Get<TextBox>("Vorschlag")?.Text != "", "Bildfrage"); Assert.Contains("image_url", _server.Questions[1]); ViewTests.Shot(win, $"bildprompt-{size}"); await Press("Anhängen"); Assert.StartsWith("1girl, red dress, day, night", view.Hub.S.Prompt);
        win.Close();
    });

    [Fact]
    public Task Charaktersuche_lädt_beim_Scrollen_nach() => ViewTests.Run(async () =>
    {
        _server.FailDexPage = 4; var s = Settings.Load(_dir); s.Swarm = new SwarmSettings { Url = _server.Url, AnimaDexUrl = _server.Url }; var (win, view) = await ViewTests.Open(1280, 800, s);
        var dex = new DexFinder(view.Hub, false, (_, _) => { }, _ => { }); _ = view.Hub.Host.ShowAsync("AnimaDex", dex, true, ("Fertig", true)); await Until(() => dex.Tiles.Any(), "Treffer"); await Task.Delay(400); await ViewTests.Settle(win);
        int first = dex.Tiles.Count(); Assert.True(first < 120, "nicht alles auf einmal laden"); var scroll = dex.GetVisualDescendants().OfType<ScrollViewer>().First(v => v.Content is StackPanel);
        async Task End() { scroll.Offset = new Avalonia.Vector(0, scroll.Extent.Height); await Task.Delay(150); await ViewTests.Settle(win); }
        Button? Again() => dex.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && b.Content as string == "Erneut versuchen");
        for (int i = 0; i < 20 && Again() == null; i++) await End();
        Assert.Equal(60, dex.Tiles.Count()); Assert.StartsWith("Suche fehlgeschlagen", dex.Status); await End(); Assert.Equal(1, _server.DexPages.Count(p => p == 4));
        Again()!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); for (int i = 0; i < 30 && dex.Tiles.Count() < 120; i++) await End();
        Assert.Equal(120, dex.Tiles.Count()); Assert.Equal([1, 2, 3, 4, 4, 5, 6], _server.DexPages); await End();
        Image Pic(Button b) => b.GetVisualDescendants().OfType<Image>().First(); await Until(() => Pic(dex.Tiles.Last()).Source != null, "letztes Bild"); Assert.Null(Pic(dex.Tiles.First()).Source);
        scroll.Offset = default; await Until(() => Pic(dex.Tiles.First()).Source != null, "erstes Bild wieder da"); Assert.Null(Pic(dex.Tiles.Last()).Source); win.Close();
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    [InlineData(500, 900)]
    public Task Ergebnisse_zeigen_ihr_Format_und_füllen_die_Breite(int w, int h) => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Swarm = new SwarmSettings { Url = "http://localhost:1" }; var (win, view) = await ViewTests.Open(w, h, s); (int W, int H)[] sizes = [(1712, 960), (1712, 960), (832, 1216), (1024, 1024), (832, 1216), (1712, 960), (832, 1216), (1712, 960), (2600, 600), (832, 1216), (832, 1216)];
        for (int i = 0; i < sizes.Length; i++)
        {
            var (a, b) = (sizes[i].W / 4, sizes[i].H / 4); var px = new byte[a * b * 4]; for (int y = 0; y < b; y++) for (int x = 0; x < a; x++) { int at = (y * a + x) * 4; bool edge = x < 8 || y < 8 || x >= a - 8 || y >= b - 8; px[at] = (byte)(edge ? 255 : x * 255 / a); px[at + 1] = (byte)(edge ? 200 : y * 255 / b); px[at + 2] = (byte)(edge ? 60 : 120); px[at + 3] = 255; }
            File.WriteAllBytes(Path.Combine(view.Hub.Results.Folder, $"swarm_20261227_1000{59 - i}_0.png"), Images.Encode(px, a, b, true));
        }
        await view.Hub.Results.SyncAsync(); view.Hub.Results.AddPlaceholders(1, "Wartet: 1712×960, Creativity 0.8, ControlNet 1", 0, Job("x", 1, 1)); view.GoTo(Area.Results); await Task.Delay(500); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"galerie-{w}");
        var tiles = view.Results.Tiles; Assert.Equal(12, tiles.Count); double full = ((Control)tiles[0].Parent!).Bounds.Width; Assert.Equal(1, tiles[0].Bounds.Width / tiles[0].Bounds.Height, 2);
        for (int i = 0; i < sizes.Length; i++) Assert.Equal(Math.Min(2.6, (double)sizes[i].W / sizes[i].H), tiles[i + 1].Bounds.Width / tiles[i + 1].Bounds.Height, 1);
        var rows = tiles.GroupBy(t => Math.Round(t.Bounds.Y)).OrderBy(g => g.Key).ToList(); Assert.All(rows.SkipLast(1), r => Assert.Equal(full, r.Max(t => t.Bounds.Right), 0)); Assert.All(rows, r => Assert.True(r.Max(t => t.Bounds.Right) <= full + 1 && r.First().Bounds.Height is > 90 and < 420, $"Reihe {r.First().Bounds}")); win.Close();
    });
    [Fact]
    public Task Ergebnisse_laden_beim_Scrollen_nach() => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Swarm = new SwarmSettings { Url = "http://localhost:1" }; var (win, view) = await ViewTests.Open(1280, 800, s);
        for (int i = 0; i < 200; i++) File.WriteAllBytes(Path.Combine(view.Hub.Results.Folder, $"swarm_20261227_10{i / 60:00}{i % 60:00}_0.png"), FakeSwarm.Png);
        await view.Hub.Results.SyncAsync(); view.GoTo(Area.Results); await Task.Delay(400); await ViewTests.Settle(win); var page = view.Results; Assert.InRange(page.Shown, 60, 120);
        var scroll = page.Main.GetVisualDescendants().OfType<ScrollViewer>().First(); Image Pic(Control c) => c.GetVisualDescendants().OfType<Image>().First();
        for (int i = 0; i < 30 && page.Shown < 200; i++) { scroll.Offset = new Avalonia.Vector(0, scroll.Extent.Height); await Task.Delay(100); await ViewTests.Settle(win); }
        Assert.Equal(200, page.Shown); scroll.Offset = new Avalonia.Vector(0, scroll.Extent.Height); await Until(() => Pic(page.Tiles[^1]).Source != null, "letztes Bild"); Assert.Null(Pic(page.Tiles[0]).Source); ViewTests.Shot(win, "ergebnisse-ende");
        scroll.Offset = default; await Until(() => Pic(page.Tiles[0]).Source != null, "erstes Bild wieder da"); Assert.Null(Pic(page.Tiles[^1]).Source); win.Close();
    });

    [Fact]
    public Task Spalten_bleiben_ausgeglichen_und_stabil() => ViewTests.Run(() =>
    {
        var p = new ColumnPanel { Columns = 2 }; double[] heights = [300, 100, 100, 50]; foreach (double y in heights) p.Children.Add(new Border { Height = y });
        void Lay() { p.Measure(new Avalonia.Size(800, double.PositiveInfinity)); p.Arrange(new Avalonia.Rect(p.DesiredSize)); }
        Lay(); Assert.Equal(300, p.DesiredSize.Height); Assert.Equal([0, 400, 400, 400], p.Children.Select(c => c.Bounds.X)); Assert.Equal([0, 0, 100, 200], p.Children.Select(c => c.Bounds.Y));
        ((Border)p.Children[0]).Height = 20; Lay(); Assert.Equal([0, 400, 400, 400], p.Children.Select(c => c.Bounds.X));
        p.Children[1].IsVisible = false; Lay(); Assert.Equal(0, p.Children[0].Bounds.X); Assert.Equal(400, p.Children[2].Bounds.X); p.Columns = 1; Lay(); Assert.All(p.Children.Where(c => c.IsVisible), c => Assert.Equal(0, c.Bounds.X)); return Task.CompletedTask;
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    public Task Video_aus_einem_Ergebnis(int w, int h) => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "ein Test", Count = 2, Model = "Illustrious/wai" };
        var (win, view) = await ViewTests.Open(w, h, s); string size = w > h ? "quer" : "hoch"; view.GoTo(Area.Generate); await view.Hub.GenerateAsync(); await Until(() => view.Hub.Results.Done.Count() == 2, "Bilder"); view.GoTo(Area.Results); await ViewTests.Settle(win);
        T? Get<T>(string name) where T : Control => win.GetVisualDescendants().OfType<T>().LastOrDefault(c => c.IsEffectivelyVisible && (Avalonia.Automation.AutomationProperties.GetName(c) == name || (c as ContentControl)?.Content as string == name));
        async Task Press(string name) { Get<Button>(name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); await ViewTests.Settle(win); }
        await Press("Video daraus …"); await Until(() => Get<Button>("Video erzeugen") != null, "Fenster"); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"video-{size}");
        await Press("Video erzeugen"); await Until(() => Get<Button>("Schließen") != null, "Hinweis ohne Prompt"); await Press("Schließen"); await Until(() => Get<Button>("+ winkt") != null, "Fenster wieder da"); await Press("+ winkt");
        await Press("Ergebnis …"); await Until(() => win.GetVisualDescendants().OfType<TilePicker>().Any(), "Auswahl"); win.GetVisualDescendants().OfType<TilePicker>().First().GetVisualDescendants().OfType<Button>().First(b => b.Content is StackPanel).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); await Task.Delay(200); await ViewTests.Settle(win);
        await Press("Video erzeugen"); await Until(() => view.Hub.Results.Done.Any(r => r.IsVideo), "Video"); var p = _server.Jobs[^1]; var made = view.Hub.Results.Done.First(r => r.IsVideo);
        Assert.Equal("Video/h3-fl2v", p["videomodel"]!.ToString()); Assert.Equal("4", p["videosteps"]!.ToString()); Assert.Equal("Illustrious/wai", p["model"]!.ToString()); Assert.Contains("waves at the camera", p["prompt"]!.ToString()); Assert.Contains("<video> <lora:Video/h3_fl2v_4step", p["prompt"]!.ToString()); Assert.True(p.ContainsKey("videoendimage")); Assert.Equal(1, _server.Refreshes);
        Assert.EndsWith(".mp4", made.File); Assert.True(File.Exists(ResultStore.PosterOf(made.File!))); Assert.NotNull(await view.Hub.ThumbAsync(made)); Assert.Equal("Video/h3-fl2v", view.Hub.S.Video.Model);
        view.Results.Select(made); await Task.Delay(150); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"videoerg-{size}"); win.Close();
    });

    [Fact]
    public Task Laufendes_Bild_steht_in_der_Leiste_und_drängt_sich_nicht_vor() => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "ein Test", Count = 1, Model = "Illustrious/wai" };
        var (win, view) = await ViewTests.Open(1280, 800, s); var g = view.Generate; view.GoTo(Area.Generate); void Press(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Press(g.GoButton); await Until(() => view.Hub.Results.Done.Count() == 1, "erstes Bild"); var first = view.Hub.Results.Done.Single(); await Until(() => g.ShownItem == first, "fertiges Bild gezeigt");
        _server.KeepDrawing = true; Press(g.GoButton); await Until(() => view.Hub.Queue.Current?.Preview != null, "Vorschau"); var now = view.Hub.Queue.Current!; await Until(() => g.ShownItem == now, "läuft mit"); Press(g.GoButton); await Until(() => view.Hub.Queue.Waiting == 1, "wartet"); await Task.Delay(200); await ViewTests.Settle(win); ViewTests.Shot(win, "leiste");
        Assert.True(g.GoButton.Bounds.Width > 150, "Einreihen ist zusammengedrückt"); ViewTests.CheckFits(win);
        Assert.Equal(3, g.Strip.Count); Assert.Same(now, g.Strip[0].Item); Assert.False(g.Strip[1].Item.Done); Assert.Same(first, g.Strip[2].Item);
        Press(g.Strip[2].Tile); await Task.Delay(500); Assert.Same(first, g.ShownItem); Assert.Equal(3, g.Strip[2].Tile.BorderThickness.Left);   // trotz neuer Vorschauen
        Press(g.Strip[0].Tile); await Until(() => g.ShownItem == now, "wieder mitlaufen"); Press(g.Strip[2].Tile);
        _server.KeepDrawing = false; await Until(() => view.Hub.Results.Done.Count() == 3 && !view.Hub.Queue.Running, "Ende"); await Task.Delay(200); Assert.Same(first, g.ShownItem); Assert.All(g.Strip, t => Assert.True(t.Item.Done));
        Press(g.GoButton); await Until(() => view.Hub.Results.Done.Count() == 4, "neuer Lauf"); await Until(() => g.ShownItem == view.Hub.Results.Done.First(), "neues Bild gezeigt"); win.Close();
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    public Task LoRAs_zeigen_zugeklappt_nur_Bild_und_Name(int w, int h) => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.GenerateTab = "Modell"; s.Swarm = new SwarmSettings { Url = _server.Url, Model = "Illustrious/wai", Loras = { new SwarmLora { Name = "Stil/tusche" }, new SwarmLora { Name = "Figur/ritter" }, new SwarmLora { Name = "Alt/weg" } } };
        var (win, view) = await ViewTests.Open(w, h, s); string size = w > h ? "quer" : "hoch"; view.GoTo(Area.Generate); await Until(() => view.Hub.Link.Status == SwarmLink.State.Ready, "Verbindung"); await Task.Delay(250); await ViewTests.Settle(win);
        int Sliders() => view.Side.GetVisualDescendants().OfType<NumberSlider>().Count(c => c.IsEffectivelyVisible && c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Stärke")); Button Head(string name) => view.Side.GetVisualDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Einstellungen von " + name); void Press(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, Sliders()); Assert.True(Head("tusche").IsEffectivelyVisible && Head("ritter").IsEffectivelyVisible); Assert.Contains(view.Side.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "Auf dem Server nicht gefunden."); ViewTests.CheckFits(win); ViewTests.Shot(win, $"loras-{size}");
        Press(Head("tusche")); await ViewTests.Settle(win); Assert.Equal(1, Sliders()); ViewTests.CheckFits(win); ViewTests.Shot(win, $"loraauf-{size}"); view.SaveState(); Assert.Equal(["Stil/tusche"], Settings.Load(_dir).OpenLoras); Press(Head("tusche")); await ViewTests.Settle(win); Assert.Equal(0, Sliders()); win.Close();
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    [InlineData(600, 900)]
    public Task Kürzel_in_der_Kopfleiste_und_Schließen_per_Tippen(int w, int h) => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "ein Test", Count = 2, Model = "Illustrious/wai" };
        var (win, view) = await ViewTests.Open(w, h, s); var g = view.Generate; void Press(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Assert.False(g.Actions.IsVisible); view.GoTo(Area.Generate); await ViewTests.Settle(win); Assert.True(g.Actions.IsVisible && !view.SaveButton.IsVisible); Assert.False(g.StarButton.IsEnabled || g.RefineButton.IsEnabled);
        await view.Hub.GenerateAsync(); await Until(() => view.Hub.Results.Done.Count() == 2 && !view.Hub.Queue.Running, "Bilder"); await Task.Delay(200); await ViewTests.Settle(win); ViewTests.CheckFits(win); Assert.True(g.StarButton.IsEnabled && g.RefineButton.IsEnabled);
        var older = g.Strip[1]; Press(older.Tile); Press(g.StarButton); await Until(() => older.Item.Starred, "Stern"); await Until(() => g.StarButton.Content as string == "★", "Anzeige"); ViewTests.Shot(win, $"kuerzel-{w}"); Press(g.StarButton); await Until(() => !older.Item.Starred, "Stern weg");
        Press(g.EditButton); await Until(() => win.GetVisualDescendants().OfType<EditorPage>().Any(e => e.IsEffectivelyVisible), "Bearbeiten"); Assert.Equal(Area.Generate, s.Area); view.Hub.Host.Close(null); await ViewTests.Settle(win); Assert.Empty(win.GetVisualDescendants().OfType<EditorPage>());
        Press(g.RefineButton); await Until(() => view.Hub.Results.Done.Count() == 3 && !view.Hub.Queue.Running, "Nachbessern"); Assert.Equal(older.Item.Seed.ToString(), _server.Jobs[^1]["seed"]!.ToString()); Assert.Same(older.Item, g.ShownItem);
        // Nachgebesserte Bilder tragen ein Zeichen, und über dem Bild steht die Beschriftung wie in der Großansicht
        bool Marked(Avalonia.Visual v) => v.GetVisualDescendants().OfType<RefinedMark>().Any(m => m.IsEffectivelyVisible); await Until(() => g.CaptionText.StartsWith("3 / 3"), "Beschriftung"); Assert.DoesNotContain("Nachgebessert", g.CaptionText); await ViewTests.Settle(win);
        Assert.Equal([true, false, false], g.Strip.Select(x => Marked(x.Tile))); Press(g.Strip[0].Tile); Assert.StartsWith("1 / 3   Nachgebessert (Seed", g.CaptionText); await Task.Delay(200); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"nachgebessert-{w}");
        view.GoTo(Area.Results); await ViewTests.Settle(win); Assert.Equal([true, false, false], view.Results.Tiles.Select(Marked)); ViewTests.Shot(win, $"nachgebessert-ergebnisse-{w}"); view.Results.Select(older.Item); ImageViewer? Big() => win.GetVisualDescendants().OfType<ImageViewer>().LastOrDefault(v => v.IsEffectivelyVisible); async Task Show() { _ = view.Results.OpenAsync(older.Item); await Until(() => Big()?.Image != null, "groß"); await ViewTests.Settle(win); }
        var mid = new Avalonia.Point(w / 2, h / 2); void Click() { win.MouseDown(mid, Avalonia.Input.MouseButton.Left); win.MouseUp(mid, Avalonia.Input.MouseButton.Left); }
        await Show(); Click(); await Until(() => Big() == null, "Klick schließt");
        await Show(); win.MouseWheel(mid, new Avalonia.Vector(0, 2)); Click(); await Task.Delay(400); Assert.NotNull(Big()); win.KeyPressQwerty(Avalonia.Input.PhysicalKey.Escape, Avalonia.Input.RawInputModifiers.None); await Until(() => Big() == null, "Esc schließt");
        await Show(); var a = win.TouchBegin(mid); var b = win.TouchBegin(mid + new Avalonia.Point(60, 0)); win.TouchMove(b, mid + new Avalonia.Point(160, 0)); win.TouchEnd(b, mid + new Avalonia.Point(160, 0)); win.TouchEnd(a, mid); await Task.Delay(400); Assert.True(Big()!.Zoom > 1.5); var t = win.TouchBegin(mid); win.TouchEnd(t, mid); await Task.Delay(400); Assert.NotNull(Big()); ((IHost)view).Close(null); await ViewTests.Settle(win);
        await Show(); t = win.TouchBegin(mid); win.TouchEnd(t, mid); await Until(() => Big() == null, "Tippen schließt"); await Task.Delay(600); await Show(); Click(); Click(); await Task.Delay(400); Assert.True(Big()?.Zoom > 2, "Doppelklick vergrößert"); win.Close();
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(600, 900)]
    public Task Groß_ansehen_blättert_per_Wischen_und_Pfeilen(int w, int h) => ViewTests.Run(async () =>
    {
        var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "ein Test", Count = 3, Model = "Illustrious/wai" };
        var (win, view) = await ViewTests.Open(w, h, s); await view.Hub.GenerateAsync(); await Until(() => view.Hub.Results.Done.Count() == 3 && !view.Hub.Queue.Running, "Bilder"); view.GoTo(Area.Results); await ViewTests.Settle(win);
        _ = view.Results.OpenAsync(view.Hub.Results.Done.First()); ImageViewer? Big() => win.GetVisualDescendants().OfType<ImageViewer>().LastOrDefault(v => v.IsEffectivelyVisible); await Until(() => Big()?.Image != null, "groß"); await ViewTests.Settle(win);
        Button? Arrow(string name) => win.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == name); bool At(int n) => win.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith($"{n} / 3") == true);
        var mid = new Avalonia.Point(w / 2, h / 2);
        async Task Swipe(double dx, double dy = 0) { var old = Big()!.Image; var t = win.TouchBegin(mid); for (int i = 1; i <= 4; i++) win.TouchMove(t, mid + new Avalonia.Point(dx * i / 4, dy * i / 4)); win.TouchEnd(t, mid + new Avalonia.Point(dx, dy)); await Task.Delay(450); Assert.NotNull(Big()); }
        Assert.True(At(1)); Assert.Null(Arrow("Vorheriges Bild")); ViewTests.Shot(win, $"blaettern-{w}");
        await Swipe(200); Assert.True(At(1)); await Swipe(-25); Assert.True(At(1)); await Swipe(-60, 200); Assert.True(At(1)); await Swipe(-200); Assert.True(At(2)); ViewTests.Shot(win, $"blaettern-mitte-{w}");
        var left = Arrow("Vorheriges Bild")!; var right = Arrow("Nächstes Bild")!; double X(Button b) => Avalonia.VisualExtensions.TranslatePoint(b, new Avalonia.Point(b.Bounds.Width / 2, b.Bounds.Height / 2), win)!.Value.X; Assert.True(X(left) < 60 && X(right) > w - 60); ViewTests.CheckFits(win);
        void Click(Button b) { var c = Avalonia.VisualExtensions.TranslatePoint(b, new Avalonia.Point(b.Bounds.Width / 2, b.Bounds.Height / 2), win)!.Value; win.MouseDown(c, Avalonia.Input.MouseButton.Left); win.MouseUp(c, Avalonia.Input.MouseButton.Left); }
        Click(right); await Task.Delay(450); Assert.True(At(3)); Assert.Null(Arrow("Nächstes Bild")); await Swipe(200); Assert.True(At(2));
        win.MouseWheel(mid, new Avalonia.Vector(0, 4)); await Swipe(-200); Assert.True(At(2) && Big()!.Zoom > 1.5, "vergrößert verschiebt Ziehen nur"); win.Close();
    });

    [Fact]
    public Task Generieren_blättert_mit_Mausrad_und_Pfeiltasten() => ViewTests.Run(async () =>
    {
        string dir = Path.Combine(_dir, "Ergebnisse"); Directory.CreateDirectory(dir); var names = Enumerable.Range(0, 30).Select(i => $"2026010{i / 10 + 1}-0000{i % 10}0-1.png").Reverse().ToList();
        foreach (var n in names) File.WriteAllBytes(Path.Combine(dir, n), FakeSwarm.Png);
        var s = Settings.Load(_dir); s.ResultsFolder = dir; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "ein Test", Model = "Illustrious/wai" }; var (win, view) = await ViewTests.Open(1280, 800, s); view.GoTo(Area.Generate); await ViewTests.Settle(win);
        var page = view.Generate; var done = view.Hub.Results.Done.ToList(); Assert.Equal(30, done.Count); int At() => done.IndexOf(page.ShownItem!); var viewer = win.GetVisualDescendants().OfType<ImageViewer>().First(v => v.IsEffectivelyVisible);
        var mid = Avalonia.VisualExtensions.TranslatePoint(viewer, new Avalonia.Point(viewer.Bounds.Width / 2, viewer.Bounds.Height / 2), win)!.Value;
        void Wheel(double y) => win.MouseWheel(mid, new Avalonia.Vector(0, y)); void Key(Avalonia.Input.PhysicalKey k) => win.KeyPressQwerty(k, Avalonia.Input.RawInputModifiers.None);
        Assert.Equal(0, At()); Wheel(1); Assert.Equal(0, At()); Wheel(-1); Assert.Equal(1, At()); Assert.Equal(1, viewer.Zoom); Wheel(-0.5); Assert.Equal(1, At()); Wheel(-0.5); Assert.Equal(2, At()); Wheel(1); Assert.Equal(1, At());
        Key(Avalonia.Input.PhysicalKey.ArrowRight); Assert.Equal(2, At()); Key(Avalonia.Input.PhysicalKey.ArrowLeft); Key(Avalonia.Input.PhysicalKey.ArrowLeft); Key(Avalonia.Input.PhysicalKey.ArrowLeft); Assert.Equal(0, At());
        // Im Prompt gehören die Pfeile dem Text, nach dem Mausrad über dem Bild wieder dem Bild
        var box = win.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible); box.Focus(); Key(Avalonia.Input.PhysicalKey.ArrowRight); Assert.Equal(0, At()); Wheel(-1); Key(Avalonia.Input.PhysicalKey.ArrowRight); Assert.Equal(2, At());
        for (int i = 0; i < 40; i++) Wheel(-1); Assert.Equal(29, At()); await ViewTests.Settle(win); var tile = page.Strip.Single(t => ReferenceEquals(t.Item, page.ShownItem)).Tile; double x = Avalonia.VisualExtensions.TranslatePoint(tile, default, win)!.Value.X; Assert.InRange(x, 0, 900); await Until(() => viewer.Image != null, "Bild"); ViewTests.Shot(win, "generieren-blaettern");
        // Angeklickt öffnet sich die Großansicht, dort vergrößert das Rad
        win.MouseDown(mid, Avalonia.Input.MouseButton.Left); win.MouseUp(mid, Avalonia.Input.MouseButton.Left); ImageViewer? Big() => win.GetVisualDescendants().OfType<ImageViewer>().LastOrDefault(v => v.IsEffectivelyVisible && !ReferenceEquals(v, viewer)); await Until(() => Big()?.Image != null, "groß");
        Wheel(2); Assert.True(Big()!.Zoom > 1.3); Assert.Equal(29, At()); Key(Avalonia.Input.PhysicalKey.ArrowLeft); Assert.Equal(29, At()); await Until(() => win.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith("29 / 30") == true), "Pfeil in der Großansicht"); win.Close();
    });

    [Fact]
    public async Task Vorschaubild_mehrfach_zugleich_angefordert()
    {
        string cache = Path.Combine(_dir, "klein"), png = Path.Combine(_dir, "gross.png"); Directory.CreateDirectory(_dir); File.WriteAllBytes(png, FakeSwarm.Png); var item = new ResultItem { File = png, Done = true }; var list = new ResultList(Path.Combine(_dir, "liste"));
        for (int i = 0; i < 20; i++) { var all = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => list.ThumbAsync(item, cache))); Assert.All(all, b => Assert.True(b is { Length: > 100 })); Assert.Single(Directory.GetFiles(cache)); Directory.Delete(cache, true); }
    }

    [Fact]
    public void Refiner_für_Bereiche_bekommen_kein_ControlNet()
    {
        var s = new SwarmSettings { Prompt = "1girl", Model = "Anima/tief", UseControlNet = true, ControlModel = "pose", Loras = { new SwarmLora { Name = "Stil/a", Weight = 0.4 } } };
        Assert.False(s.BuildParams("", 512, 512, "bild").ContainsKey("segmentmodel"));   // ohne Bereiche unnötig
        s.Segments.Add(new SegmentRefiner { Name = "Gesicht", Target = "yolo-face.pt" }); var p = s.BuildParams("", 512, 512, "bild"); Assert.Equal("Anima/tief", p["segmentmodel"]!.ToString());
        Assert.False(s.BuildParams("", 512, 512, null).ContainsKey("segmentmodel"));     // ohne ControlNet auch
        s.RefinerModel = "Illustrious/wai"; Assert.False(s.BuildRefine(p, 1).ContainsKey("segmentmodel"));
        var next = new SwarmSettings(); next.ImportFrom(p, null); Assert.False(next.Base!.ContainsKey("segmentmodel"));   // klebt nicht am nächsten Modell
        p["segmentmodel"] = "Anima/anderes"; next.ImportFrom(p, null); next.UseControlNet = true; next.ControlModel = "pose"; Assert.Equal("Anima/anderes", next.BuildParams("", 512, 512, "bild")["segmentmodel"]!.ToString());
    }
}
