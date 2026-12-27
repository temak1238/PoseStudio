using PoseStudio.App;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using SkiaSharp;

namespace PoseStudio.Tests;

/// <summary>Szenen-Zustand, Export, Bilder und Vorlagen ohne Oberfläche.</summary>
[Collection("Grafik")]
public sealed class SceneTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pose-test-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static Scene Make(FigureStyle style = FigureStyle.AnimeFemale)
    {
        var s = new Scene(new Settings()); var p = Presets.All.First(x => x.Name == "Gehen").ToPose();
        p.Figure = new FigureData { Style = style, Face = FaceKinds.For(style)[0].Id, Clothing = new ClothingSettings { Top = "tshirt", Bottom = "rock" }, HairStyle = new HairSettings { Style = "schulter" } };
        p.BodyColor = Scene.Hex(Scene.StandardColor(style, p.Figure.Face)); p.HairColor = "#5A3A2A";
        s.Start([(Scene.Build(p), null)], 0); return s;
    }

    [Fact]
    public void Rückgängig_gilt_für_Pose_Kleidung_Haare_und_Figuren()
    {
        var s = Make(); var id = "elbow_l"; double bend = s.Active![id].BendValue;
        s.SetAxis(id, 0, 70); s.SetAxis(id, 0, 75);                         // ein Zug am Regler = ein Schritt
        s.EditFigure(null, f => f.Clothing!.Top = "langarm");
        s.EditFigure(null, f => f.HairStyle!.Style = "kurz");
        s.EditFigure(null, f => f.Proportions.HeightCm = 150);
        s.AddFigure(); Assert.Equal(2, s.Figures.Count); Assert.Equal(1, s.ActiveIndex);
        s.Undo(); Assert.Single(s.Figures); Assert.Equal(150, s.Active!.Proportions.HeightCm);
        s.Undo(); Assert.NotEqual(150, s.Active.Proportions.HeightCm); Assert.Equal("kurz", s.Active.HairStyle.Style);
        s.Undo(); Assert.Equal("schulter", s.Active.HairStyle.Style); Assert.Equal("langarm", s.Active.Clothing.Top);
        s.Undo(); Assert.Equal("tshirt", s.Active.Clothing.Top); Assert.Equal(75, s.Active[id].BendValue, 1);
        s.Undo(); Assert.Equal(bend, s.Active[id].BendValue, 1); Assert.False(s.History.CanUndo);
        for (int i = 0; i < 5; i++) s.Redo();
        Assert.Equal(2, s.Figures.Count); Assert.Equal("kurz", s.Figures[0].HairStyle.Style); Assert.Equal(75, s.Figures[0][id].BendValue, 1);
    }

    /// <summary>Realistisch mit Anime-Gesicht trägt dasselbe Gesicht wie die Anime-Figur, nicht das frühere mit den Punktaugen; Frisur und Hut ändern daran nichts.</summary>
    [Theory]
    [InlineData(FigureStyle.RealFemale, FigureStyle.AnimeFemale)]
    [InlineData(FigureStyle.RealMale, FigureStyle.AnimeMale)]
    public void Anime_Gesicht_ist_bei_Realistisch_dasselbe_wie_bei_Anime(FigureStyle real, FigureStyle anime)
    {
        static Mannequin Make(FigureStyle style, string face, string? hat = null)
        {
            var m = new Mannequin(); m.SetFace(face); m.SetFigure(style, true, new Proportions()); m.SetClothing(new ClothingSettings { RealHat = hat ?? "none" }); m.SetEyeColor("#3F8A4A"); return m;
        }
        // Teile des Gesichts mit Lage zur Nase, auf die Kopfgröße bezogen
        static List<(MaterialKind Kind, int Points, double X, double Y)> Face(Mannequin m)
        {
            var parts = m["head"].Parts.Where(p => p.Kind is MaterialKind.EyeWhite or MaterialKind.Iris or MaterialKind.EyeColor or MaterialKind.EyeLight or MaterialKind.Line or MaterialKind.Mouth or MaterialKind.LipsSoft).ToList();
            var mid = parts.Select(p => (p.Kind, p.LocalPos.Length, X: p.LocalPos.Average(q => q.X), Y: p.LocalPos.Average(q => q.Y))).ToList();
            double size = mid.Max(p => p.Y) - mid.Min(p => p.Y), low = mid.Min(p => p.Y);
            return mid.Select(p => (p.Kind, p.Length, p.X / size, (p.Y - low) / size)).OrderBy(p => p.Kind).ThenBy(p => p.Length).ThenBy(p => p.Item3).ToList();
        }
        var want = Face(Make(anime, FaceKinds.Anime)); Assert.Contains(want, p => p.Kind == MaterialKind.EyeLight);
        foreach (var hat in new[] { null, MhCloth.All.First(c => c.Slot == "hat" && c.Delete.Length > 0).Id })
        {
            var m = Make(real, FaceKinds.Anime, hat); var got = Face(m); Assert.Equal(want.Count, got.Count);
            foreach (var (a, b) in want.Zip(got)) { Assert.Equal(a.Kind, b.Kind); Assert.Equal(a.Points, b.Points); Assert.InRange(b.X - a.X, -0.03, 0.03); Assert.InRange(b.Y - a.Y, -0.03, 0.03); }
            Assert.Equal(Make(anime, FaceKinds.Anime).ColorOf(MaterialKind.Iris), m.ColorOf(MaterialKind.Iris));
        }
        Assert.DoesNotContain(Face(Make(real, FaceKinds.Real)), p => p.Kind == MaterialKind.EyeLight);
    }

    /// <summary>Haut sticht nicht durch die Kleidung der realistischen Figuren und wird dafür nirgends weit weggeschoben (Zehen!).</summary>
    [Theory]
    [InlineData(FigureStyle.RealFemale, 100)]
    [InlineData(FigureStyle.RealFemale, 170)]
    [InlineData(FigureStyle.RealMale, 100)]
    public void Haut_sticht_nicht_durch_die_Kleidung(FigureStyle style, double shape)
    {
        static (List<Geometry.Point3D> P, List<Geometry.Vector3D> N, List<int> T) Net(Mannequin m, Func<MaterialKind, bool> take)
        {
            var r = (P: new List<Geometry.Point3D>(), N: new List<Geometry.Vector3D>(), T: new List<int>());
            foreach (var p in m.Joints.SelectMany(j => j.Parts).Where(p => take(p.Kind))) { int o = r.P.Count; r.P.AddRange(p.LocalPos); r.N.AddRange(p.LocalNrm); r.T.AddRange(p.Mesh.TriangleIndices.Select(i => i + o)); }
            return r;
        }
        Mannequin Make(ClothingSettings c) { var m = new Mannequin(); m.SetFigure(style, false, new Proportions { Bust = shape, Hips = Math.Min(shape, 140) }); m.SetClothing(c); return m; }
        static ClothingSettings None() => new() { RealTop = "none", RealBottom = "none", RealLegs = "none", RealShoes = "none", RealHat = "none" };
        var bare = Net(Make(None()), k => k == MaterialKind.Body);
        foreach (var (slot, id) in new[] { ("top", "toigo_basic_tucked_t-shirt"), ("top", "toigo_fisherman_sweater"), ("bottom", "toigo_halter_dress_midi"), ("legs", "toigo_lace_frill_socks"), ("legs", "kwnet_at_pantyhose01"), ("shoes", "toigo_mj_cloth_shoes") })
        {
            var c = None(); if (slot == "top") c.RealTop = id; else if (slot == "bottom") c.RealBottom = id; else if (slot == "legs") c.RealLegs = id; else c.RealShoes = id;
            var m = Make(c); var skin = Net(m, k => k == MaterialKind.Body); var cloth = Net(m, k => k is MaterialKind.ClothTop or MaterialKind.ClothBottom or MaterialKind.ClothLegs or MaterialKind.Shoes);
            Assert.InRange(new ClothFit(cloth.P, cloth.T).Poking(skin.P, skin.N, skin.T), 0, 6); Assert.True(skin.T.Count > bare.T.Count * 0.6, id);
            Assert.True(skin.P.Max(p => Math.Abs(p.X)) <= bare.P.Max(p => Math.Abs(p.X)) + 0.001 && skin.P.Min(p => p.Y) >= bare.P.Min(p => p.Y) - 0.001, id);
            // kein Dreieck wird auseinandergezogen
            double Longest((List<Geometry.Point3D> P, List<Geometry.Vector3D> N, List<int> T) n) => Enumerable.Range(0, n.T.Count / 3).Max(k => Math.Max((n.P[n.T[k * 3]] - n.P[n.T[k * 3 + 1]]).Length, (n.P[n.T[k * 3 + 1]] - n.P[n.T[k * 3 + 2]]).Length));
            Assert.True(Longest(skin) < Longest(bare) + 0.015, $"{id}: {Longest(skin)} statt {Longest(bare)}");
        }
    }

    [Fact]
    public void Stilwechsel_behält_Pose_Auswahl_und_eigene_Farbe()
    {
        var s = Make(); s.Select(s.Active!["knee_r"]); double knee = s.Active["knee_r"].BendValue;
        foreach (var style in new[] { FigureStyle.RealMale, FigureStyle.Mannequin, FigureStyle.Female, FigureStyle.AnimeMale })
        {
            s.EditFigure(null, f => { f.Style = style; f.Face = FaceKinds.For(style)[0].Id; });
            Assert.Equal(style, s.Active!.Style); Assert.Equal(knee, s.Active["knee_r"].BendValue, 1); Assert.Equal("knee_r", s.Active.Selected?.Id); Assert.Contains(s.Active.Selected, s.Active.Joints);
            Assert.Equal(Scene.Hex(Scene.StandardColor(style, s.Active.Face)), Scene.Hex(s.Active.BodyColor));
        }
        s.Edit(null, m => m.BodyColor = Geometry.Color.FromRgb(1, 2, 3)); s.EditFigure(null, f => f.Style = FigureStyle.Mannequin);
        Assert.Equal("#010203", Scene.Hex(s.Active!.BodyColor));
    }

    [Fact]
    public void Szene_überlebt_Datei_und_Neustart()
    {
        var s = Make(); s.AddFigure(); s.EditFigure(null, f => { f.Style = FigureStyle.RealFemale; f.Face = FaceKinds.Real; f.EyeColor = "#336699"; });
        s.Edit(null, m => { var p = m.Prop; p.Type = PropType.Sword; p.ApplyDefaultPlacement(); m.SetProp(p); });
        s.Light.Elevation = -20; s.Set.Type = SetType.Beach; s.Camera.Yaw = 77;
        var file = PoseData.FromJson(s.ToFile().ToJson());
        var t = Make(FigureStyle.Mannequin); t.FromFile(file);
        Assert.Equal(2, t.Figures.Count); Assert.Equal(1, t.ActiveIndex); Assert.Equal(SetType.Beach, t.Set.Type); Assert.Equal(-20, t.Light.Elevation); Assert.Equal(77, t.Camera.Yaw);
        Assert.Equal(FigureStyle.RealFemale, t.Active!.Style); Assert.Equal(PropType.Sword, t.Active.Prop.Type); Assert.Equal("#336699", t.Active.GetFigure().EyeColor);
        for (int i = 0; i < 2; i++) foreach (var j in s.Figures[i].Joints) Assert.Equal(j.BendValue, t.Figures[i][j.Id].BendValue, 3);
        t.Undo(); Assert.Single(t.Figures); Assert.Equal(FigureStyle.Mannequin, t.Active!.Style);
        // über die Einstellungen
        var set = Settings.Load(_dir); set.Figures = s.Figures.Select(s.ToData).ToList(); Assert.True(set.Save());
        Assert.Equal(PropType.Sword, Settings.Load(_dir).Figures![1].Prop!.Type);
    }

    [Fact]
    public void Kaputter_Schritt_ändert_nichts()
    {
        var s = Make(); string? told = null; s.Failed += t => told = t; double y = s.Active!["elbow_l"].BendValue;
        s.Edit(null, m => { m["elbow_l"].BendValue = double.NaN; });
        Assert.Equal(y, s.Active["elbow_l"].BendValue, 3);
        s.Edit(null, _ => throw new InvalidOperationException("Test")); Assert.Contains("Test", told);
        Assert.False(new Scene(new Settings()).RemoveFigure());
    }

    [Fact]
    public void Export_liefert_alle_Bilder_ohne_Hervorhebung()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var egl = EglOffscreen.Create(); using var r = new SceneRenderer(egl.Gl);
        var s = Make(); s.Select(s.Active!["chest"]);
        var e = new ExportSettings { LongSide = 400, Pose3D = true, Regions = true, Png = true, Transparent = true };
        var list = Exporter.Render(r, s, e, AspectFormat.All.First(f => f.Key == "3x4"), "X");
        Assert.Equal(["pose_X_3x4.png", "pose_X_3x4_cn3dpose.png", "pose_X_3x4_cnregions.png"], list.Select(x => x.Name));
        Assert.Equal((300, 400), (list[0].Width, list[0].Height)); Assert.Equal("chest", s.Active.Selected?.Id);
        Assert.Equal(0, list[0].Data[3]);                                                        // Ecke durchsichtig
        Assert.Contains(Enumerable.Range(0, 300 * 400), i => list[0].Data[i * 4 + 3] == 255);    // Figur deckend
        Assert.DoesNotContain(Enumerable.Range(0, 300 * 400), i => list[0].Data[i * 4] > 230 && list[0].Data[i * 4 + 1] is > 100 and < 160 && list[0].Data[i * 4 + 2] < 60);   // kein Orange
        using var back = SKBitmap.Decode(list[0].Encode(95)); Assert.Equal(300, back.Width);
        var (images, info) = Exporter.RenderTemplate(r, s, 0.75);
        Assert.Equal(7, images.Count); Assert.All(images, i => Assert.NotEmpty(i.Encode(80))); Assert.Contains("Horizon", System.Text.Encoding.UTF8.GetString(info));
    }

    [Fact]
    public void Fotos_werden_aufgerichtet_und_verkleinert()
    {
        // oben links rot, sonst blau; EXIF 6 = im Uhrzeigersinn drehen → Rot landet oben rechts
        using var b = new SKBitmap(80, 40); b.Erase(SKColors.Blue); using (var c = new SKCanvas(b)) using (var red = new SKPaint { Color = SKColors.Red }) c.DrawRect(0, 0, 20, 20, red);
        byte[] jpg; using (var d = b.Encode(SKEncodedImageFormat.Jpeg, 95)) jpg = d.ToArray();
        byte[] exif = [0xFF, 0xE1, 0x00, 0x22, .. "Exif\0\0"u8, .. "II"u8, 0x2A, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
        var p = Images.Decode([.. jpg[..2], .. exif, .. jpg[2..]], 1000, false);
        Assert.Equal((40, 80), (p.Width, p.Height));
        int At(int x, int y) => (y * 40 + x) * 4;
        Assert.True(p.Data[At(35, 5)] > 200 && p.Data[At(35, 5) + 2] < 60, "Rot fehlt oben rechts"); Assert.True(p.Data[At(5, 5) + 2] > 200);
        Assert.Equal(20, Images.Decode(jpg, 20, true).Width); Assert.ThrowsAny<InvalidDataException>(() => Images.Decode([1, 2, 3], 10, true));
        string file = Images.Import(_dir, jpg); Assert.Equal(file, Images.Import(_dir, jpg)); Images.Prune(_dir, [file]); Assert.True(File.Exists(file)); Images.Prune(_dir, []); Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Eigene_Vorlagen_speichern_ersetzen_löschen_und_alte_mitlesen()
    {
        var set = Settings.Load(_dir); string old = Path.Combine(_dir, "alt"); Directory.CreateDirectory(old);
        new PoseData { Joints = { ["elbow_l"] = [40, 0, 0] } }.Save(Path.Combine(old, "Von früher.pose.json")); File.WriteAllText(Path.Combine(old, "kaputt.pose.json"), "{");
        var t = new Templates(set, new Folders(set, () => null)) { OldFolder = old };
        await t.SaveAsync("Meine: Pose", new PoseData { Joints = { ["elbow_l"] = [10, 0, 0] } }, [1]); await t.SaveAsync("Meine: Pose", new PoseData { Joints = { ["elbow_l"] = [20, 0, 0] } }, [2]);
        var list = await t.LoadAsync(); Assert.Equal(["Meine_ Pose", "Von früher"], list.Select(x => x.Name));
        Assert.Equal(20, list[0].Pose.Joints["elbow_l"][0]); Assert.Equal([2], await list[0].Image!()); Assert.Null(list[1].Delete);
        await list[0].Delete!(); Assert.Single(await t.LoadAsync()); Assert.True(File.Exists(Path.Combine(old, "Von früher.pose.json")));
    }

    [Fact]
    public void Farbumrechnung_ist_umkehrbar()
    {
        foreach (var hex in new[] { "#000000", "#FFFFFF", "#5A3A2A", "#3D6FF2", "#00B140", "#D98BB0" })
        {
            var (h, s, v) = ColorPanel.ToHsv(Geometry.Color.Parse(hex, default)); Assert.Equal(hex, Scene.Hex(ColorPanel.FromHsv(h, s, v)));
        }
    }
}

public class SavedSceneTests
{
    [Fact]
    public void Ordnername_wie_bisher_und_wieder_lesbar()
    {
        string dir = SavedScenes.FolderFor("Knien (ein Knie)", "20261226_181500");
        Assert.Equal("Knien_ein_Knie_20261226_181500", dir);
        Assert.Equal("Knien ein Knie", SavedScenes.NameOf(dir)); Assert.Equal(new DateTime(2026, 12, 26, 18, 15, 0), SavedScenes.Time(dir));
        Assert.Equal("Urlaub_2026", SavedScenes.NameOf("Urlaub_2026")); Assert.Null(SavedScenes.Time("Urlaub_2026"));
    }
}
