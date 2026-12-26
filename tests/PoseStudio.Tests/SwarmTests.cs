using System.Text.Json.Nodes;
using Avalonia.Controls;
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

    [Fact]
    public Task Aufträge_laufen_nacheinander_und_Ergebnisse_bleiben() => ViewTests.Run(async () =>
    {
        var (_, results, queue) = Make();
        queue.Add(Job("eins", 2, 100), 2, "erster"); queue.Add(Job("zwei", 1), 1, "zweiter"); Assert.Equal(3, results.Items.Count);
        await Until(() => !queue.Running && queue.Waiting == 0, "Warteschlange");
        Assert.Equal(["eins", "zwei"], _server.Jobs.Select(j => j["prompt"]!.ToString())); Assert.Equal(3, results.Done.Count()); Assert.Contains(results.Done, r => r.Seed == 101); Assert.Contains("Fertig", queue.Status);
        var again = new ResultList(results.Folder); Assert.Equal(results.Items.Select(i => i.File), again.Items.Select(i => i.File)); Assert.Equal("eins", again.Items.First(i => i.Seed == 100).Sent!["prompt"]!.ToString());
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
        var open = GenQueue.Pending(file)!; Assert.Equal(1, GenQueue.CountOf(open));
        var (_, fresh, queue) = Make(file); queue.Restore(open, true); await Until(() => fresh.Done.Any(), "Fortsetzen");
        Assert.Equal(7, fresh.Done.Single().Seed); await Until(() => !queue.Running, "Ende"); Assert.Null(GenQueue.Pending(file));
        down.ClearWaiting(); Assert.Empty(results.Items);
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
    public void Auftrag_aus_der_Szene_enthält_Bild_Steuerbild_Figuren_und_Trigger()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var egl = EglOffscreen.Create(); using var r = new SceneRenderer(egl.Gl);
        var scene = new Scene(new Settings()); var p = Presets.All[0].ToPose(); p.Figure = new FigureData { Style = FigureStyle.Mannequin }; scene.Start([(Scene.Build(p), null)], 0); scene.AddFigure(); scene.Camera.Yaw = 0; scene.FitAll(1);
        var s = new SwarmSettings { Prompt = "2girls", SideLength = 512, UseControlNet = true, ControlModel = "anima_3dpose", InitNoise = 0.5, Loras = { new SwarmLora { Name = "x", Trigger = true } } };
        s.TagChoice("x", true)!.Tags.Add("trigger_wort"); s.FigurePromptAt(0).Text = "red hair"; s.FigurePromptAt(1).Text = "blue hair";
        var images = GenRequest.Render(r, scene, s, 512, 512); Assert.Equal(2, images.Regions!.Count); Assert.NotNull(images.Mask);
        var (q, what) = GenRequest.Build(s, GenSource.Scene, 512, 512, images, null, "anima");
        string prompt = q["prompt"]!.ToString(); foreach (var word in new[] { "2girls", "trigger_wort", "red hair", "blue hair" }) Assert.Contains(word, prompt);
        Assert.StartsWith("data:image/jpeg;base64,", q["initimage"]!.ToString()); Assert.StartsWith("data:image/png;base64,", q["controlnetimageinput"]!.ToString()); Assert.Equal("None", q["controlnetpreprocessor"]!.ToString()); Assert.Contains("Prompt je Figur (2)", what);
        s.ControlFromImage = true; s.TemplateControlKind = 2; (q, what) = GenRequest.Build(s, GenSource.Scene, 512, 512, GenRequest.Render(r, scene, s, 512, 512), null, "anima"); Assert.Equal("DepthAnythingV2Preprocessor", q["controlnetpreprocessor"]!.ToString()); Assert.Contains("Tiefe", what);
        (q, _) = GenRequest.Build(s.CloneProfile(), GenSource.PromptOnly, 512, 768, null, null, ""); Assert.False(q.ContainsKey("initimage") || q.ContainsKey("controlnetimageinput")); Assert.Equal("768", q["height"]!.ToString());
        Assert.Throws<InvalidOperationException>(() => GenRequest.Build(s.CloneProfile(), GenSource.Image, 512, 512, null, null, ""));
        s = new SwarmSettings { UseControlNet = true }; Assert.Throws<InvalidOperationException>(() => GenRequest.Build(s, GenSource.Scene, 512, 512, GenRequest.Render(r, scene, s, 512, 512), null, ""));
    }

    [Fact]
    public Task Aufräumen_behält_neue_Bilder_und_Sterne() => ViewTests.Run(async () =>
    {
        var list = new ResultList(Path.Combine(_dir, "Ergebnisse")); var now = new DateTime(2026, 12, 26);
        async Task<ResultItem> Add(string day, bool star) { var i = list.AddPlaceholders(1, "")[0]; await list.FillAsync(i, FakeSwarm.Png, $"raw/{day}/b.png", 1, new JsonObject(), "Bild", 0); ResultList.SetStar(i, star); return i; }
        var old = await Add("2026-11-01", false); var starred = await Add("2026-11-01", true); var fresh = await Add("2026-12-26", false); string orphan = Path.Combine(list.Folder, "alt.png"); File.WriteAllBytes(orphan, FakeSwarm.Png); File.SetLastWriteTime(orphan, now.AddDays(-90));
        var (items, files) = list.ToPrune(3, true, now); Assert.Equal([old], items); Assert.Equal([orphan], files);
        list.Prune(3, true, now); Assert.Equal([fresh, starred], list.Items); Assert.False(File.Exists(orphan) || File.Exists(old.File!) || File.Exists(old.File + ".json")); Assert.Equal(2, new ResultList(list.Folder).Items.Count);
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
        await Until(() => view.Hub.Link.Status == SwarmLink.State.Ready, "Verbindung"); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"server-{size}"); Press("Fertig"); await ViewTests.Settle(win);
        await view.Generate.ReloadAsync(); Assert.Equal(1, _server.Refreshes);
        view.Hub.Replace(() => view.Hub.Link.UseModel(view.Hub.Link.Model("Illustrious/wai")!)); Assert.Equal("", view.Generate.OwnValues);
        var open = view.Generate.ShowDefaultsAsync(); await Task.Delay(200); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"werte-{size}");
        view.Hub.S.Steps = 31; view.Hub.S.Sampler = "euler"; Press("Fertig"); await open; await Task.Delay(200); await ViewTests.Settle(win); ViewTests.Shot(win, $"modell-{size}");
        Assert.Contains(win.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text?.StartsWith("Eigene Werte: Schritte 31 · euler") == true);
        await view.Hub.GenerateAsync(); await Until(() => _server.Jobs.Count == 1, "Auftrag"); Assert.Equal("31", _server.Jobs[0]["steps"]!.ToString()); Assert.Equal("euler", _server.Jobs[0]["sampler"]!.ToString());
        open = view.Generate.ShowDefaultsAsync(); await ViewTests.Settle(win); Press("Alle auf Standard"); await ViewTests.Settle(win); Assert.Equal("", view.Generate.OwnValues); Press("Fertig"); await open; win.Close();
    });
}
