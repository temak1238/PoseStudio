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

/// <summary>Testmodus --swarm-test am PC gegen ein echtes SwarmUI: verbinden, Vorschaubilder laden, ein kleines Bild aus der Szene erzeugen. Eigener Prompt, keine Einstellungen des Benutzers außer Adresse und Modell.</summary>
internal static class SwarmSelfTest
{
    public static async Task<string> RunAsync(MainView view, string dir)
    {
        var log = new StringBuilder(); var sw = Stopwatch.StartNew(); void Note(string t) { log.AppendLine($"{sw.ElapsedMilliseconds,6} ms  {t}"); sw.Restart(); }
        var hub = view.Hub; var old = SwarmHub.FromOldProgram(SwarmHub.OldSettings) ?? new Swarm.SwarmSettings(); await view.Pose.Ready;
        hub.All.Swarm = new Swarm.SwarmSettings { Url = old.Url, Model = old.Model, Vae = old.Vae, SideLength = 640, Count = 1, Creativity = 0.6, Prompt = "1girl, solo, brown hair, white t-shirt, blue skirt, walking, forest, daylight", Negative = "nsfw, text, watermark" };
        view.GoTo(Area.Generate);
        if (!await hub.Link.ConnectAsync()) return log + "FEHLER " + hub.Link.Text;
        Note($"Verbunden: {hub.Link.Models.Count} Modelle, {hub.Link.Loras.Count} LoRAs, {hub.Link.ControlNets.Count} ControlNets, {hub.Link.Vaes.Count} VAEs, {hub.Link.Yolos.Count} YOLO-Modelle");
        if (hub.S.Model == "" && (hub.Link.Models.FirstOrDefault(m => m.Name.Contains("JANKU", StringComparison.OrdinalIgnoreCase)) ?? hub.Link.Models.FirstOrDefault()) is { } pick) { hub.Link.UseModel(pick); Note("Modell: " + pick.Name); }
        int got = 0; foreach (var m in hub.Link.Models.Take(12)) if (await hub.WebAsync(m.PreviewUrl) != null) got++; Note($"{got} von 12 Vorschaubildern geladen");
        hub.Scene.Camera.Yaw = 20; hub.Scene.FitAll(0.75); hub.All.Set = new SetSettings { Type = SetType.Forest }; hub.Scene.Raise();
        await hub.GenerateAsync(); Note("Auftrag eingereiht: " + hub.Results.Items[0].Caption);
        for (int i = 0; i < 450 && (hub.Queue.Running || hub.Queue.Waiting > 0) && !hub.Queue.Paused; i++) await Task.Delay(200);
        Note(hub.Queue.Status);
        if (hub.Results.Done.FirstOrDefault() is not { } r) return log + "FEHLER kein Bild";
        var data = await File.ReadAllBytesAsync(r.File!); var (w, h) = Images.SizeOf(data); var p = Images.Decode(data, 900, false); await File.WriteAllBytesAsync(Path.Combine(dir, "bild.jpg"), Images.Encode(p.Data, p.Width, p.Height, false, 90));
        var sent = r.Sent!; if (sent["initimage"]?.ToString() is { } init) await File.WriteAllBytesAsync(Path.Combine(dir, "init.jpg"), Convert.FromBase64String(init[(init.IndexOf(',') + 1)..]));
        Note($"Bild {w} × {h}, Seed {r.Seed}, Ort {r.ServerPath != null}");
        // Bearbeiter: das Hemd neu zeichnen und das Bild auf 16:9 erweitern
        async Task<bool> EditAsync(string name, Action<EditLayers> paint, Swarm.Inpaint.Options o)
        {
            using var l = new EditLayers(); l.Load(data); paint(l); var x = l.Export(); static string Url(string mime, byte[] d) => $"data:{mime};base64,{Convert.ToBase64String(d)}"; string? made = null;
            hub.Queue.Add(Swarm.Inpaint.Build(sent, Url(x.Mime, x.Image), Url("image/png", x.Mask), l.Width, l.Height, x.Box, o), 1, Swarm.Inpaint.Caption(o), g => made = g.FirstOrDefault()?.File);
            for (int i = 0; i < 300 && made == null && (hub.Queue.Running || hub.Queue.Waiting > 0); i++) await Task.Delay(200);
            Note($"{name}: {hub.Queue.Status}"); if (made == null) return false; var q = Images.Decode(await File.ReadAllBytesAsync(made), 1200, false); await File.WriteAllBytesAsync(Path.Combine(dir, name + ".jpg"), Images.Encode(q.Data, q.Width, q.Height, false, 90)); return true;
        }
        bool shirt = await EditAsync("hemd", l => { l.Begin(EditTool.Mask, 0, w / 9f, new(w * 0.5f, h * 0.36f)); l.Extend(new(w * 0.5f, h * 0.42f)); l.Commit(); }, new() { Prompt = "red t-shirt", Strength = 0.9, PrependImagePrompt = false });
        var plan = Swarm.Outpaint.ComputeAt(w, h, 16 / 9.0, 0.5, 0.5, 0); bool wide = await EditAsync("breit", l => { l.Load(EditLayers.Extended(data, plan)); l.SetSoft(Swarm.Outpaint.MaskGray(plan), false); }, new() { Strength = 1, Extend = "16:9" });
        await Task.Delay(600); return log + (shirt && wide ? "OK\n" : "FEHLER Bearbeiter\n");
    }
}
