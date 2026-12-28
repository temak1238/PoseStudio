using Avalonia.Controls;
using Avalonia.VisualTree;
using PoseStudio.App;
using PoseStudio.Swarm;

namespace PoseStudio.Tests;

/// <summary>PC und Tablet mit demselben synchronisierten Ordner. Der Ordner ist hier ein gewöhnlicher, Syncthing entfällt: Beide sehen Änderungen sofort.</summary>
public sealed class SharedTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pose-geteilt-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Pc => Path.Combine(_dir, "Sync", "SwarmUI");
    private string Tab => Path.Combine(_dir, "Sync", "SwarmUI-Tablet");
    private string Inside => Path.Combine(_dir, "intern");

    private static void Put(string dir, string name, string caption, bool star = false) { Directory.CreateDirectory(dir); string f = Path.Combine(dir, name); File.WriteAllBytes(f, FakeSwarm.Png); ResultStore.Save(f, caption, 7, new() { ["prompt"] = caption }, "raw/2026-12-01/" + name, star); }
    private static string[] Names(ResultList l) => l.Done.Select(i => Path.GetFileName(i.File!)).ToArray();
    private static async Task<ResultItem> Fill(ResultList l, string caption) { var i = l.AddPlaceholders(1, "")[0]; await l.FillAsync(i, FakeSwarm.Png, "raw/2026-12-28/x.png", 9, new() { ["prompt"] = caption }, caption, 0); return i; }

    private ResultList OnPc() => new(Pc, Path.Combine(_dir, "pc.json"), new Dictionary<string, string> { ["SwarmUI-Tablet"] = Tab });
    private ResultList OnTablet() => new(Inside, Path.Combine(_dir, "tablet.json"));
    private SharedFolders Shared() => new(Directory.Exists(Tab) ? new LocalFolder(Tab) : null, () => { Directory.CreateDirectory(Tab); return Task.FromResult<IResultFolder>(new LocalFolder(Tab)); }, Directory.Exists(Pc) ? [("SwarmUI", new LocalFolder(Pc))] : []);

    [Fact]
    public Task Bestand_beider_Geräte_wird_eine_Liste_ohne_doppelte_Bilder() => ViewTests.Run(async () =>
    {
        Put(Pc, "swarm_20261201_100000_0.png", "PC alt"); Put(Pc, "swarm_20261203_100000_0.png", "PC neu", true);
        // Wie bisher am Tablet: jedes Bild intern und als Kopie, eines noch ohne Kopie
        Put(Inside, "swarm_20261202_100000_0.png", "Tablet"); Put(Inside, "swarm_20261204_100000_0.png", "nur intern"); Directory.CreateDirectory(Tab);
        foreach (var e in new[] { "", ".json" }) File.Copy(Path.Combine(Inside, "swarm_20261202_100000_0.png" + e), Path.Combine(Tab, "swarm_20261202_100000_0.png" + e));
        File.WriteAllBytes(Path.Combine(Pc, "swarm_20261201_100000_0.sync-conflict-20261228-101010-ABCDEFG.png"), FakeSwarm.Png);
        string[] all = ["swarm_20261204_100000_0.png", "swarm_20261203_100000_0.png", "swarm_20261202_100000_0.png", "swarm_20261201_100000_0.png"];
        var tablet = OnTablet(); await tablet.SyncAsync(Shared()); Assert.Equal(all, Names(tablet)); Assert.Equal(["nur intern", "PC neu", "Tablet", "PC alt"], tablet.Done.Select(i => i.Caption)); Assert.True(tablet.Done.ElementAt(1).Starred);
        var pc = OnPc(); await pc.SyncAsync(); Assert.Equal(all, Names(pc)); Assert.True(File.Exists(Path.Combine(Tab, all[0] + ".json")));
        // Der nächste Start kommt aus der Merkdatei
        await tablet.Saved; Assert.Equal(all, Names(OnTablet())); await pc.Saved; Assert.Equal(all, Names(OnPc()));
        // Fernes Bild: erst beim Ansehen auf dem Gerät, das Vorschaubild ohne das große
        var far = tablet.Done.Last(); Assert.False(File.Exists(far.File)); Assert.NotNull(await tablet.ThumbAsync(far, Path.Combine(_dir, "klein"))); Assert.False(File.Exists(far.File)); Assert.NotNull(far.Aspect);
        await tablet.NeedAsync(far); Assert.True(File.Exists(far.File)); Assert.Equal("PC alt", far.Sent!["prompt"]!.ToString());
    });

    [Fact]
    public Task Neue_und_gelöschte_Bilder_und_Sterne_wandern_hin_und_her() => ViewTests.Run(async () =>
    {
        Directory.CreateDirectory(Pc); var pc = OnPc(); var tablet = OnTablet(); var a = await Fill(pc, "vom PC"); var b = await Fill(tablet, "Nachgebessert vom Tablet");
        await tablet.SyncAsync(Shared()); await pc.SyncAsync(); Assert.Equal(2, pc.Done.Count()); Assert.Equal(2, tablet.Done.Count()); Assert.True(pc.Done.Single(i => i.Place != "").Refined);
        // Stern am Tablet auf ein Bild des PCs
        var far = tablet.Done.Single(i => i.Place != ""); await tablet.SetStarAsync(far, true); await pc.SyncAsync(); Assert.True(a.Starred); await tablet.SyncAsync(Shared()); Assert.True(far.Starred); Assert.Equal(2, tablet.Done.Count());
        // Löschen gilt überall, in beide Richtungen, und kommt nicht zurück
        await tablet.DeleteAsync([far]); await pc.SyncAsync(); Assert.Same(b.Caption, b.Caption); Assert.Single(pc.Done); Assert.Empty(Directory.GetFiles(Pc)); await tablet.SyncAsync(Shared()); Assert.Equal([b], tablet.Done);
        await pc.DeleteAsync(pc.Done.ToList()); await tablet.SyncAsync(Shared()); Assert.Empty(tablet.Items); Assert.Empty(Directory.GetFiles(Tab)); Assert.Empty(Directory.GetFiles(Inside)); await tablet.SyncAsync(Shared()); await pc.SyncAsync(); Assert.Empty(pc.Items);
    });

    [Fact]
    public Task Fehlende_Karte_löscht_nichts_und_der_Zwischenspeicher_bleibt_klein() => ViewTests.Run(async () =>
    {
        var tablet = OnTablet(); for (int i = 0; i < 6; i++) Put(Inside, $"swarm_2026120{i + 1}_100000_0.png", "Bild " + i); tablet = new ResultList(Inside, Path.Combine(_dir, "tablet.json")) { CacheLimit = 1, CacheRest = TimeSpan.Zero };
        await tablet.SyncAsync(Shared()); Assert.Equal(6, Directory.GetFiles(Tab, "*.png").Length); Assert.Equal(6, Directory.GetFiles(Inside, "*.png").Length);   // erst beim nächsten Abgleich bestätigt
        await Task.Delay(30); File.WriteAllBytes(Path.Combine(Tab, "swarm_20261201_100000_0.png"), [1, 2, 3]);   // abgebrochen übertragen: neu schreiben, nicht wegräumen
        await tablet.SyncAsync(Shared()); Assert.Equal(FakeSwarm.Png.Length, new FileInfo(Path.Combine(Tab, "swarm_20261201_100000_0.png")).Length);
        await tablet.SyncAsync(Shared()); Assert.Empty(Directory.GetFiles(Inside, "*.png")); Assert.Equal(6, tablet.Done.Count()); Assert.All(Directory.GetFiles(Tab, "*.png"), f => Assert.Equal(FakeSwarm.Png.Length, new FileInfo(f).Length));
        // Karte weg
        Directory.Move(Tab, Tab + "-weg"); await Assert.ThrowsAsync<IOException>(() => tablet.SyncAsync(Shared())); Assert.Equal(6, tablet.Done.Count()); Assert.False(Directory.Exists(Tab)); Directory.Move(Tab + "-weg", Tab); await tablet.SyncAsync(Shared()); Assert.Equal(6, tablet.Done.Count());
        // Aufräumen richtet sich nach dem Datum im Namen, auch ohne Datei auf dem Gerät
        foreach (var i in tablet.Done) i.ServerPath = null; Assert.Equal(4, tablet.ToPrune(3, true, new DateTime(2026, 12, 7)).Count);
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    public Task Oberfläche_zeigt_Bilder_beider_Geräte(int w, int h) => ViewTests.Run(async () =>
    {
        for (int i = 0; i < 4; i++) Put(Pc, $"swarm_2026120{i + 1}_100000_0.png", i == 3 ? "Nachgebessert (PC)" : "PC " + i); Put(Inside, "swarm_20261209_100000_0.png", "Tablet");
        var s = Settings.Load(Path.Combine(_dir, "daten")); s.ResultsFolder = Inside; s.CopyResults = true; s.CheckUpdates = false; s.Swarm = new SwarmSettings { Url = "http://localhost:1" }; var (win, view) = await ViewTests.Open(w, h, s); view.Hub.SharedForTest = () => Task.FromResult(Shared());
        view.GoTo(Area.Generate); await view.Hub.SyncAsync(); await ViewTests.Settle(win); Assert.Equal("", view.Hub.SyncError); Assert.Equal(5, view.Generate.Strip.Count); Assert.StartsWith("1 / 5   Tablet", view.Generate.CaptionText);
        view.Generate.Step(1); await Task.Delay(300); await ViewTests.Settle(win); Assert.Equal("2 / 5   Nachgebessert (PC)", view.Generate.CaptionText); Assert.NotNull(win.GetVisualDescendants().OfType<ImageViewer>().First(v => v.IsEffectivelyVisible).Image);
        view.GoTo(Area.Results); await Task.Delay(300); await ViewTests.Settle(win); Assert.Equal(5, view.Results.Tiles.Count); Assert.Contains("PC („SwarmUI“): 4 Bilder", view.Hub.Origin()); ViewTests.CheckFits(win); ViewTests.Shot(win, $"geteilt-{w}");
        File.Delete(Path.Combine(Pc, "swarm_20261204_100000_0.png")); await view.Hub.SyncAsync(); await ViewTests.Settle(win); Assert.Equal(4, view.Results.Tiles.Count); win.Close();
    });
}
