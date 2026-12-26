using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.VisualTree;
using PoseStudio.App;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using PoseStudio.Swarm;
using PoseStudio.Update;

namespace PoseStudio.Tests;

/// <summary>Umstieg: Daten der bisherigen Programme übernehmen, ohne sie zu verändern, und Updates einspielen.</summary>
public sealed class TakeoverTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pose-test-" + Guid.NewGuid().ToString("N"));
    public TakeoverTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
    private string Sub(string name) { string d = Path.Combine(_dir, name); Directory.CreateDirectory(d); return d; }
    private static string State(string folder) => string.Join("\n", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => !f.Contains(Takeover.BackupName) && !f.EndsWith("einstellungen.json") && !f.EndsWith("warteschlange.json")).Order().Select(f => Path.GetFileName(f) + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))));

    [Fact]
    public void Windows_Einstellungen_kommen_mit_und_bleiben_unverändert()
    {
        string data = Sub("PoseStudio"), target = Sub("Bilder"), poses = Path.Combine(data, "Vorlagen"); Directory.CreateDirectory(poses); File.WriteAllText(Path.Combine(poses, "Meine.pose.json"), Presets.All[3].ToPose().ToJson());
        var pose = Presets.All[5].ToPose(); pose.BodyColor = "#112233";
        File.WriteAllText(Path.Combine(data, "settings.json"), $$$"""
            { "Background":"#ABCDEF", "PreviewFormat":"3x4", "ExportFormats":["1x1","9x16"], "LongSide":2048, "CustomWidth":800, "CustomHeight":900, "JpegQuality":88, "OutputPng":true, "FilePrefix":"bild", "ControlNetOnly":true, "ControlNet3D":true,
              "OutputFolder":"X:\\weg", "OutputFolders":{ "ANDERER-PC":"D:\\Sync\\Pose", "{{{Environment.MachineName}}}":{{{System.Text.Json.JsonSerializer.Serialize(target)}}} }, "Guides":true, "BackgroundStretch":"Uniform", "UiTheme":"Hell", "ReferenceOpacity":62.4, "ClickSelectsFigure":false, "Collision":false, "DynamicsMode":2,
              "Light":{"Azimuth":77,"Elevation":12}, "Set":{"Type":"KAPUTT"}, "Figures":[{{{pose.ToJson()}}}], "ActiveFigure":0, "SkipUpdateVersion":"v0.23.1", "CheckUpdates":false,
              "Swarm":{"Url":"http://server:7801","Model":"Illustrious/wai","InitFile":"InitBild\\a.png","Loras":[{"Name":"x","Weight":0.7}],"Profiles":{"Mein":{"Prompt":"hallo"}},"AnimaDexUrl":"http://dex:5000","Video":{"Seconds":4}} }
            """);
        string before = State(data); var s = Settings.Load(data, new OldData(data, false, null, Path.Combine(_dir, "Programm")));
        Assert.Equal(before, State(data)); Assert.True(File.Exists(Path.Combine(data, Takeover.BackupName, "settings.json"))); Assert.True(File.Exists(Path.Combine(data, Takeover.BackupName, "Vorlagen", "Meine.pose.json")));
        Assert.True(s.TakenOver); Assert.Equal("#ABCDEF", s.Background); Assert.Equal("3x4", s.Format); Assert.Equal(["1x1", "9x16"], s.Export.Formats); Assert.Equal((2048, 800, 900, 88), (s.Export.LongSide, s.Export.Width, s.Export.Height, s.Export.Quality)); Assert.True(s.Export.Png && s.Export.Pose3D && !s.Export.Image); Assert.Equal("bild", s.Export.Name);
        Assert.False(s.Dark); Assert.Equal(62, s.PhotoOpacity); Assert.False(s.PickFigures || s.Collision || s.CheckUpdates); Assert.Equal(2, s.Dynamics); Assert.Equal(77, s.Light.Azimuth); Assert.Equal("v0.23.1", s.SkipUpdate); Assert.Equal(ImageStretch.Uniform, s.Stretch); Assert.NotNull(s.Set);   // unlesbare Kulisse: Standard, der Rest bleibt
        Assert.Equal("#112233", s.Figures!.Single().BodyColor); Assert.Equal(target, s.PcFolders![Environment.MachineName]); Assert.Equal(@"D:\Sync\Pose", s.PcFolders["ANDERER-PC"]);
        Assert.Equal("http://server:7801", s.Swarm!.Url); Assert.Equal("hallo", s.Swarm.Profiles["Mein"].Prompt); Assert.Equal(0.7, s.Swarm.Loras[0].Weight); Assert.Equal(4, s.Swarm.Video.Seconds); Assert.EndsWith(Path.Combine("Programm", "SwarmCache", "InitBild", "a.png"), s.Swarm.InitFile);
        s.TakenOver = false; s.Background = "#000000"; Assert.True(s.Save()); var again = Settings.Load(data, new OldData(data, false, null, null)); Assert.Equal("#000000", again.Background); Assert.False(again.TakenOver); Assert.Equal(before, State(data));
        Assert.False(Settings.Load(Sub("leer"), new OldData(Sub("nichts"), false, null, null)).TakenOver); File.WriteAllText(Path.Combine(Sub("defekt"), "settings.json"), "{ kaputt"); File.WriteAllText(Path.Combine(Sub("quer"), "settings.json"), """{ "Source":"x", "Format":[1], "Swarm":7, "OutputFolders":3 }"""); foreach (bool tablet in new[] { true, false }) Assert.NotNull(Settings.Load(Sub("quer" + tablet), new OldData(Sub("quer"), tablet, null, null)).Set); Assert.False(Settings.Load(Sub("neu"), new OldData(Sub("defekt"), false, null, null)).TakenOver);
    }

    [Fact]
    public Task Tablet_Daten_kommen_mit_samt_Ergebnissen_und_Warteschlange() => ViewTests.Run(async () =>
    {
        SwarmHub.OldSettings = null; string files = Sub("files"), results = Sub("SwarmUI"), data = Path.Combine(files, "daten"); File.WriteAllBytes(Path.Combine(files, "bild.png"), FakeSwarm.Png);
        foreach (var n in new[] { "swarm_20261201_100000_0.png", "swarm_20261202_100000_0.png" }) { File.WriteAllBytes(Path.Combine(results, n), FakeSwarm.Png); ResultStore.Save(Path.Combine(results, n), "Bild " + n, 42, new() { ["prompt"] = "x" }, "raw/" + n, n.Contains("1202")); } ResultStore.SaveIndex(results, Directory.GetFiles(results, "*.png").OrderDescending());
        File.WriteAllText(Path.Combine(files, "settings.json"), $$$"""{ "Source":2, "ImagePath":{{{System.Text.Json.JsonSerializer.Serialize(Path.Combine(files, "bild.png"))}}}, "Format":3, "Portrait":false, "TemplateFolder":"content://vorlagen", "TemplateName":"SwarmPose", "ResultFolder":"content://ergebnisse", "HistoryPromptsOnly":true, "Swarm":{"Url":"http://localhost:1","Prompt":"mein Prompt","Profiles":{"A":{ },"B":{ } } } }""");
        File.WriteAllText(Path.Combine(files, "queue.json"), """{ "waiting":[{"p":{"prompt":"offen"},"count":2,"what":"zwei","seed":5}], "lost":[] }"""); string before = State(files) + State(results);
        var s = Settings.Load(data, new OldData(files, true, results, null)); Assert.Equal(before, State(files) + State(results)); Assert.Equal((GenSource.Image, "3x2", "content://vorlagen", "SwarmPose"), (s.Source, s.GenFormat, s.Folder, s.FolderName)); Assert.True(s.CopyResults && s.Swarm!.HistoryPromptsOnly); Assert.Equal(("content://ergebnisse", "SwarmUI-Tablet", results), (s.CopyFolder, s.CopyName, s.ResultsFolder));
        Assert.Equal(1, GenQueue.CountOf(GenQueue.Pending(Path.Combine(data, "warteschlange.json"))!)); Assert.True(File.Exists(Path.Combine(data, Takeover.BackupName, "queue.json")));
        var (win, view) = await ViewTests.Open(800, 1280, s); Assert.Equal(2, view.Hub.Results.Done.Count()); Assert.True(view.Hub.Results.Done.First().Starred); Assert.Equal("mein Prompt", view.Hub.S.Prompt);
        T? Get<T>(string name) where T : Control => win.GetVisualDescendants().OfType<T>().LastOrDefault(c => c.IsEffectivelyVisible && (c as ContentControl)?.Content as string == name); async Task Press(string name) { for (int i = 0; i < 100 && Get<Button>(name) == null; i++) await Task.Delay(20); Get<Button>(name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); await ViewTests.Settle(win); }
        var start = view.StartAsync(); await ViewTests.Settle(win); ViewTests.Shot(win, "umstieg"); Assert.Contains(win.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.Text!.Contains("2 Profile, 2 Ergebnisse")); await Press("Schließen"); await Press("Abbrechen"); await start; Assert.False(Settings.Load(data).TakenOver);
        string extra = Path.Combine(results, "swarm_20261201_120000_0.png"); File.WriteAllBytes(extra, FakeSwarm.Png); view.Hub.Results.Merge(); Assert.Equal([false, true, false], view.Hub.Results.Done.Select(r => r.File == extra)); win.Close();
    });

    [Fact]
    public Task Update_fragt_nach_und_merkt_sich_übersprungene_Versionen() => ViewTests.Run(async () =>
    {
        var (win, view) = await ViewTests.Open(1280, 800, Settings.Load(Sub("upd"))); int asked = 0; view.LatestRelease = () => { asked++; return Task.FromResult(new UpdateInfo(new Version(99, 0, 0), "v99.0.0", "**Neu**\n- etwas", "https://example.com", [])); };
        T? Get<T>(string name) where T : Control => win.GetVisualDescendants().OfType<T>().LastOrDefault(c => c.IsEffectivelyVisible && (c as ContentControl)?.Content as string == name);
        var run = view.CheckUpdateAsync(false); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, "update"); Get<Button>("Überspringen")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); await run;
        await view.CheckUpdateAsync(false); Assert.Null(Get<Button>("Später")); run = view.CheckUpdateAsync(true); await ViewTests.Settle(win); Get<Button>("Später")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); await run; Assert.Equal(3, asked);
        view.LatestRelease = () => throw new HttpRequestException("weg"); await view.CheckUpdateAsync(false); run = view.CheckUpdateAsync(true); await ViewTests.Settle(win); Assert.Contains(win.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.Text!.Contains("nicht geklappt")); Get<Button>("Schließen")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); await run; win.Close();
    });

    [Fact]
    public void Paket_wird_eingespielt_und_bei_Fehlern_zurückgeholt()
    {
        if (!OperatingSystem.IsWindows()) return;
        string exe = Path.Combine(Environment.SystemDirectory, "where.exe"); var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe); var version = UpdateChecker.ParseVersion(v.ProductVersion) ?? UpdateChecker.ParseVersion(v.FileVersion)!;
        string app = Sub("app"), zip = Path.Combine(_dir, "p.zip"); File.WriteAllText(Path.Combine(app, "PoseStudio.exe"), "alt"); File.WriteAllText(Path.Combine(app, "README.md"), "alt"); Directory.CreateDirectory(Path.Combine(app, "Daten")); File.WriteAllText(Path.Combine(app, "Daten", "einstellungen.json"), "meins");
        void Pack(bool bad) { File.Delete(zip); using var z = ZipFile.Open(zip, ZipArchiveMode.Create); if (!bad) z.CreateEntryFromFile(exe, "PoseStudio.exe"); using (var w = new StreamWriter(z.CreateEntry("README.md").Open())) w.Write("neu"); using (var w = new StreamWriter(z.CreateEntry("Models/a.txt").Open())) w.Write("neu"); }
        Pack(true); Assert.Throws<InvalidDataException>(() => UpdateInstaller.Apply(zip, app, version)); Pack(false); Assert.Throws<InvalidDataException>(() => UpdateInstaller.Apply(zip, app, new Version(1, 2, 3))); Assert.Equal("alt", File.ReadAllText(Path.Combine(app, "README.md")));
        using (new FileStream(Path.Combine(app, "README.md"), FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.ThrowsAny<IOException>(() => UpdateInstaller.Apply(zip, app, version)); Assert.Equal("alt", File.ReadAllText(Path.Combine(app, "PoseStudio.exe"))); Assert.Equal("alt", File.ReadAllText(Path.Combine(app, "README.md")));
        Assert.Equal(3, UpdateInstaller.Apply(zip, app, version)); Assert.Equal("neu", File.ReadAllText(Path.Combine(app, "README.md"))); Assert.Equal("meins", File.ReadAllText(Path.Combine(app, "Daten", "einstellungen.json"))); Assert.True(File.Exists(Path.Combine(app, "PoseStudio.exe.old"))); UpdateInstaller.CleanupOld(app); Assert.Empty(Directory.GetFiles(app, "*.old")); Assert.Equal(0, UpdateInstaller.Apply(zip, app, version));
    }
}
