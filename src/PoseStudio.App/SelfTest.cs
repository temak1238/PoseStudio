using System.Diagnostics;
using System.Text;
using PoseStudio.Model;
using PoseStudio.Rendering;

namespace PoseStudio.App;

/// <summary>Testmodus --pose-test am PC mit der echten 3D-Ansicht: Vorschaubilder, Pose aus Foto, Export und Swarm-Vorlage. Nutzt nur den übergebenen Ordner.</summary>
internal static class SelfTest
{
    public static async Task<string> RunAsync(PosePage page, string dir)
    {
        var log = new StringBuilder(); var sw = Stopwatch.StartNew(); var s = page.Scene;
        void Note(string t) { log.AppendLine($"{sw.ElapsedMilliseconds,6} ms  {t}"); sw.Restart(); }
        Directory.CreateDirectory(Path.Combine(dir, "Ablage"));
        await page.Ready; Note("Figur bereit");
        var thumbs = page.ThumbsForTest; var look = s.ToData(s.Active!);
        var list = Templates.BuiltIn().Take(10).ToList(); int n = 0;
        foreach (var t in list) { var jpg = await thumbs.PoseAsync(look, t.Pose, default); File.WriteAllBytes(Path.Combine(dir, $"vorlage-{n++}.jpg"), jpg!); }
        Note($"{n} Vorlagenbilder"); n = 0;
        foreach (var h in HairOption.For(s.Active!.Style).Take(6)) File.WriteAllBytes(Path.Combine(dir, $"frisur-{n++}.jpg"), (await thumbs.HairAsync(look, h, default))!);
        Note($"{n} Frisurenbilder");
        foreach (var t in list) await thumbs.PoseAsync(look, t.Pose, default); Note("Vorlagenbilder aus dem Zwischenspeicher");

        // Foto = eigenes Bild einer realistischen Figur; die Pose einer zweiten Figur soll danach ähnlich sein
        s.EditFigure(null, f => { f.Style = FigureStyle.RealMale; f.Face = FaceKinds.Real; string First(string slot) => MhCloth.All.Where(c => c.Slot == slot).OrderBy(c => c.Name).First().Id; f.Clothing = new ClothingSettings { RealTop = First("top"), RealBottom = First("bottom") }; f.HairStyle = new HairSettings(); });
        s.ApplyPose(Presets.All.First(p => p.Name == "Winken").ToPose()); s.Camera.Yaw = 10; s.Camera.Pitch = 4; s.FitAll(0.75); Note("Figur umgestellt");
        double wanted = s.Active!["elbow_l"].BendValue + s.Active["elbow_r"].BendValue;
        var o = s.Options(true); o.Set = new SetSettings();
        var photo = Images.Encode(await page.View.RenderAsync(r => r.RenderImage(s.Figures, s.Camera, o, 750, 1000)), 750, 1000, false); File.WriteAllBytes(Path.Combine(dir, "foto.jpg"), photo);
        string file = Images.Import(dir, photo); s.SetPhoto(s.Active, file); s.ResetPose();
        await page.PhotoForTestAsync(); Note("Pose aus Foto");
        log.AppendLine($"        Ellbogen Vorlage {wanted:0}°, erkannt {s.Active["elbow_l"].BendValue + s.Active["elbow_r"].BendValue:0}°; Skelett vorhanden: {s.DetectedOf(s.Active) != null}");
        File.WriteAllBytes(Path.Combine(dir, "nach-foto.jpg"), Images.Encode(await page.View.RenderAsync(r => r.RenderImage(s.Figures, s.Camera, o, 750, 1000)), 750, 1000, false));

        var e = new ExportSettings { LongSide = 1920, Pose3D = true, Regions = true };
        foreach (var raw in await page.View.RenderAsync(r => Exporter.Render(r, s, e, AspectFormat.All.First(f => f.Key == "3x4"), "test"))) File.WriteAllBytes(Path.Combine(dir, raw.Name), raw.Encode(90));
        Note("Export 1440 × 1920 mit ControlNet");
        var (images, info) = await page.View.RenderAsync(r => Exporter.RenderTemplate(r, s, 0.75)); foreach (var i in images) File.WriteAllBytes(Path.Combine(dir, i.Name), i.Encode(90)); File.WriteAllBytes(Path.Combine(dir, "vorlage.json"), info);
        Note($"Swarm-Vorlage mit {images.Count} Bildern");
        await page.UseFolderForTest(await page.StorageForTest!.TryGetFolderFromPathAsync(new Uri(Path.Combine(dir, "Ablage") + Path.DirectorySeparatorChar)) ?? throw new IOException("Ordner"));
        await page.SaveAsync(); s.EditFigure(null, f => f.Style = FigureStyle.Mannequin); await Task.Delay(1100); await page.SaveAsync(); Note("Zweimal gespeichert");
        var (saved, older) = await SavedScenes.ListAsync((await page.Folders.OpenAsync())!); foreach (var item in saved) log.AppendLine($"        {item.Folder}: {item.Name}, Vorschau {(await SavedScenes.PreviewAsync(item))?.Length} Byte");
        s.FromFile(PoseData.FromJson(System.Text.Encoding.UTF8.GetString(await Folders.ReadAsync(saved[^1].Scene)))); Note($"Erste wieder geöffnet: {s.Active!.Style}, ältere ohne Szene: {older}");
        sw.Restart(); s.Push(null); Note("Stand für Rückgängig merken"); s.Undo(); Note("Rückgängig");
        return log.ToString() + (page.View.Error is { } x ? "FEHLER " + x : "OK\n");
    }
}
