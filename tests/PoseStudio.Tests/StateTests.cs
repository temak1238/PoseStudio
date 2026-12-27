using PoseStudio.App;
using PoseStudio.Rendering;

namespace PoseStudio.Tests;

public sealed class StateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pose-test-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    [Fact]
    public void Ergebnisse_behalten_beim_Laden_ihre_Reihenfolge()
    {
        Directory.CreateDirectory(_dir); var names = Enumerable.Range(0, 60).Select(i => $"bild-{i * 37 % 60:00}.png").ToList();
        foreach (var n in names.Skip(1)) { File.WriteAllText(Path.Combine(_dir, n), ""); if (n != names[2]) File.WriteAllText(Path.Combine(_dir, n + ".json"), n == names[3] ? "{ kaputt" : $"{{\"caption\":\"Text {n}\",\"seed\":7}}"); }
        File.WriteAllText(Path.Combine(_dir, "results.json"), System.Text.Json.JsonSerializer.Serialize(names));
        var list = PoseStudio.Swarm.ResultStore.LoadLight(_dir);
        Assert.Equal(names.Skip(1), list.Select(r => Path.GetFileName(r.Path)));   // ohne die fehlende Datei, sonst wie gespeichert
        Assert.Equal(names[2], list[1].Caption); Assert.Equal(names[3], list[2].Caption); Assert.Equal("Text " + names[4], list[3].Caption); Assert.Equal(7, list[3].Seed);
    }

    [Fact]
    public void Einstellungen_überstehen_einen_Neustart()
    {
        var a = Settings.Load(_dir);
        a.Dark = null; a.Scale = 85; a.Area = Area.Results; a.PoseTab = "Kamera"; a.Set.Type = SetType.Forest; a.Light.Elevation = -20; a.Folded.Add("Szene/Licht");
        a.Camera = new OrbitCamera { Yaw = 42, FocalLength = 85 }.ToData();
        Assert.True(a.Save());
        var b = Settings.Load(_dir);
        Assert.Null(b.Dark); Assert.Equal(85, b.Scale); Assert.Equal(Area.Results, b.Area); Assert.Equal("Kamera", b.PoseTab);
        Assert.Equal(SetType.Forest, b.Set.Type); Assert.Equal(-20, b.Light.Elevation); Assert.Contains("Szene/Licht", b.Folded);
        Assert.Equal(42, b.Camera!.Yaw); Assert.Equal(85, b.Camera.FocalLength);
    }

    [Fact]
    public void Defekte_Datei_wird_beiseitegelegt_und_Werte_begrenzt()
    {
        Directory.CreateDirectory(_dir); string file = Path.Combine(_dir, "einstellungen.json");
        File.WriteAllText(file, "{ kaputt");
        Assert.Equal(100, Settings.Load(_dir).Scale);
        Assert.Equal("{ kaputt", File.ReadAllText(file + ".defekt"));
        File.WriteAllText(file, """{ "Scale": 900, "Set": null, "PoseTab": null }""");
        var s = Settings.Load(_dir);
        Assert.Equal(Settings.MaxScale, s.Scale); Assert.NotNull(s.Set); Assert.Equal("Szene", s.PoseTab);
    }

    [Fact]
    public void Verlauf_geht_zurück_und_vor()
    {
        var h = new History<string>(2);
        h.Push("a"); h.Push("b"); h.Push("c");
        Assert.Equal("c", h.Undo("d")); Assert.Equal("b", h.Undo("c")); Assert.Null(h.Undo("b"));   // „a“ ist über der Grenze
        Assert.Equal("c", h.Redo("b"));
        h.Push("neu"); Assert.False(h.CanRedo);
    }

    [Fact]
    public void Schärfe_sinkt_nur_wenn_weniger_Bildpunkte_helfen()
    {
        FrameGovernor Run(double gap, double cpu) { var g = new FrameGovernor(); for (int i = 0; i < 40; i++) g.Frame(gap, cpu); return g; }
        Assert.Equal(1, Run(16, 5).Quality);        // schnell genug
        Assert.Equal(0.5, Run(70, 5).Quality);      // Grafik zu langsam
        Assert.Equal(1, Run(60, 58).Quality);       // Prozessor bremst: gröber zeichnen brächte nichts
        Assert.Equal(1, Run(1000, 1).Quality);      // Pausen zählen nicht
        var once = new FrameGovernor(); for (int i = 0; i < 60; i++) once.Frame(i < 5 ? 60 : 11, 3); Assert.Equal(1, once.Quality);   // kurzer Ruckler am Anfang
    }
}
