using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PoseStudio.Model;
using PoseStudio.Rendering;
using P3 = PoseStudio.Geometry.Point3D;
using V3 = PoseStudio.Geometry.Vector3D;

namespace PoseStudio;

/// <summary>Testmodus --figure-sheet: Bögen je Figurenstil (Ansichten, Nahaufnahmen, Posen, Kleidung, Körperform).
/// Die Kacheln werden als Pixel zusammengesetzt (ohne RenderTargetBitmap) – läuft daher auch in einer getrennten Sitzung.</summary>
internal static class FigureSheetTest
{
    private const int W = 360, H = 520;

    private sealed class Sheet
    {
        private readonly int _cols; private readonly byte[] _px; private readonly int _w, _h;
        public Sheet(int cols, int rows) { _cols = cols; _w = cols * W; _h = rows * H; _px = new byte[_w * _h * 4]; }
        public void Put(int col, int row, BitmapSource b)
        {
            var c = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
            c.CopyPixels(new System.Windows.Int32Rect(0, 0, W, H), _px, _w * 4, (row * H * _w + col * W) * 4);
        }
        public void Save(string path)
        {
            var enc = new JpegBitmapEncoder { QualityLevel = 90 };
            enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(_w, _h, 96, 96, PixelFormats.Bgra32, null, _px, _w * 4)));
            using var fs = File.Create(path);
            enc.Save(fs);
        }
        public int Cols => _cols;
    }

    public static void Run(string folder, string[] styles)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        var list = styles.Length > 0 ? styles.Select(Enum.Parse<FigureStyle>).ToArray()
            : new[] { FigureStyle.Male, FigureStyle.AnimeFemale, FigureStyle.AnimeMale };
        foreach (var st in list)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var m = Fig(st, "Neutral stehen (A-Pose)");
            log.AppendLine($"{st}: Aufbau {sw.ElapsedMilliseconds} ms, {m.Parts.Sum(p => p.Mesh.Positions.Count)} Punkte");
            var ms = new List<long>(); for (int i = 0; i < 8; i++) { sw.Restart(); m.SetFigure(st, false, new Proportions { HeightCm = 168, Hips = 102 + i }); ms.Add(sw.ElapsedMilliseconds); }
            log.AppendLine($"{st}: Regler {string.Join(" ", ms)} ms");
            sw.Restart(); m.SetClothing(new ClothingSettings { Top = "tshirt", Bottom = "hose" }); log.AppendLine($"{st}: Kleidung wechseln {sw.ElapsedMilliseconds} ms"); m = Fig(st, "Neutral stehen (A-Pose)");
            sw.Restart(); for (int i = 0; i < 20; i++) m.Update();
            log.AppendLine($"{st}: Update {sw.ElapsedMilliseconds / 20.0:F1} ms");

            // 1: Ansichten + Nahaufnahmen
            var s = new Sheet(6, 2);
            int c = 0;
            foreach (double yaw in new[] { 0.0, 35, 90, 145, 180, 270 }) s.Put(c++, 0, Full(m, yaw, 4));
            var chest = m["chest"].World.Transform(new P3(0, 0.12, 0));
            var pel = m["pelvis"].World.Transform(new P3(0, 0, 0));
            var knee = m["knee_l"].World.Transform(new P3(0, -0.1, 0));
            s.Put(0, 1, Shot(m, 0, 2, 0.85, Head(m))); s.Put(1, 1, Shot(m, 40, 2, 0.85, Head(m))); s.Put(2, 1, Shot(m, 90, 2, 0.85, Head(m)));
            s.Put(3, 1, Shot(m, 30, 5, 1.5, chest)); s.Put(4, 1, Shot(m, 30, 0, 1.6, pel)); s.Put(5, 1, Shot(m, 160, 5, 1.8, pel));
            s.Save(Path.Combine(folder, $"{st}-1-ansichten.jpg"));

            // 5: Gesicht groß, Mimik-Ansichten, mit Haaren, Cel-Shading, Strichzeichnung
            {
                var f = new Sheet(6, 2); var hd = Head(m) + new V3(0, 0.02, 0); int k = 0;
                foreach (double yaw in new[] { 0.0, 25, 50, 90 }) f.Put(k++, 0, Shot(m, yaw, 0, 0.62, hd));
                f.Put(4, 0, Shot(m, 20, 25, 0.62, hd)); f.Put(5, 0, Shot(m, 20, -20, 0.62, hd));
                var hm = Fig(st, "Neutral stehen (A-Pose)", null, null, true);
                f.Put(0, 1, Shot(hm, 0, 0, 0.75, hd)); f.Put(1, 1, Shot(hm, 35, 0, 0.75, hd));
                f.Put(2, 1, Shot(hm, 0, 0, 0.75, hd, new LightSettings { Toon = true })); f.Put(3, 1, Shot(hm, 35, 0, 0.75, hd, new LightSettings { Toon = true }));
                f.Put(4, 1, Shot(hm, 25, 0, 0.75, hd, new LightSettings { Toon = true, ToonStyle = 1 })); f.Put(5, 1, Shot(hm, 25, 0, 0.75, hd, new LightSettings { Toon = true, ToonStyle = 2 }));
                f.Save(Path.Combine(folder, $"{st}-5-gesicht.jpg"));
            }

            // 6: Oberkörper groß: Armhaltungen, Regler Brust, Kleidung, Augenfarben
            {
                var f = new Sheet(6, 3); Mannequin T(double side, Proportions? p = null, ClothingSettings? c = null)
                {
                    var x = Fig(st, "Neutral stehen (A-Pose)", p, y => { if (c != null) y.SetClothing(c); });
                    foreach (var id in new[] { "shoulder_l", "shoulder_r" }) x[id].SideValue = side; x.Update(); return x;
                }
                var ct = m["chest"].World.Transform(new P3(0, 0.12, 0)); double hCm = st.IsFemale() ? 168 : 180; var t12 = T(12);
                f.Put(0, 0, Shot(t12, 0, 3, 0.95, ct)); f.Put(1, 0, Shot(t12, 35, 3, 0.95, ct)); f.Put(2, 0, Shot(t12, 65, 3, 0.95, ct)); f.Put(3, 0, Shot(T(90), 90, 3, 0.95, ct)); f.Put(4, 0, Shot(T(90), 30, 3, 1.1, ct)); f.Put(5, 0, Shot(T(150), 20, 3, 1.1, ct));
                int k = 0; foreach (double bust in new[] { 40.0, 70, 130, 170, 220 }) f.Put(k++, 1, Shot(T(k == 5 ? 90 : 12, new Proportions { HeightCm = hCm, Bust = bust }), k == 5 ? 90 : 35, 3, 1.0, ct));
                f.Put(5, 1, Shot(T(12, null, new ClothingSettings { Top = "tanktop" }), 35, 3, 1.0, ct));
                k = 0; foreach (var hex in FaceKinds.EyePresets.Skip(1).Take(6)) { m.SetEyeColor(hex); f.Put(k++, 2, Shot(m, 15, 2, 0.6, Head(m))); }
                m.SetEyeColor(null);
                f.Save(Path.Combine(folder, $"{st}-6-oberkoerper.jpg"));
            }

            // 2: Posen
            var poses = new[] { "Gehen", "Sitzen (Stuhl)", "Hände hinter dem Kopf", "Hocken", "Laufen", "Knien" };
            s = new Sheet(6, 2);
            for (int i = 0; i < poses.Length; i++)
            {
                var name = (Presets.All.FirstOrDefault(p => p.Name == poses[i]) ?? Presets.All.FirstOrDefault(p => p.Name.Contains(poses[i].Split(' ')[0], StringComparison.OrdinalIgnoreCase)) ?? Presets.All[i]).Name;
                var q = Fig(st, name);
                s.Put(i, 0, Full(q, 25, 6)); s.Put(i, 1, Full(q, 205, 6));
            }
            s.Save(Path.Combine(folder, $"{st}-2-posen.jpg"));

            // 3: Kleidung, Haare, Körperform, Looks
            s = new Sheet(6, 2);
            Mannequin Cl(string top, string bottom, string shoes, string pose, Proportions? p = null) =>
                Fig(st, pose, p, x => x.SetClothing(new ClothingSettings { Top = top, Bottom = bottom, Shoes = shoes }), true);
            s.Put(0, 0, Full(Cl("tshirt", "hose", "none", "Gehen"), 25, 5));
            s.Put(1, 0, Full(Cl("tanktop", "none", "none", "Neutral stehen (A-Pose)"), 25, 5));
            s.Put(2, 0, Full(Cl("tshirt", "hose", "none", "Sitzen (Stuhl)"), 60, 5));
            s.Put(3, 0, Full(Cl("tshirt", "hose", "none", "Gehen"), 205, 5));
            s.Put(4, 0, Full(Fig(st, "Gehen"), 25, 5, new LightSettings { Toon = true }));
            s.Put(5, 0, Full(Fig(st, "Gehen"), 25, 5, new LightSettings { Toon = true, ToonStyle = 2 }));
            double cm = st.IsFemale() ? 168 : 180;
            s.Put(0, 1, Full(Fig(st, "Neutral stehen (A-Pose)", new Proportions { HeightCm = cm, Bust = 170, Hips = 125, Glutes = 140, Thighs = 130 }), 30, 5));
            s.Put(1, 1, Full(Fig(st, "Neutral stehen (A-Pose)", new Proportions { HeightCm = cm, Bust = 40, Waist = 85, Hips = 85, Thighs = 80, Calves = 80, UpperArms = 80 }), 30, 5));
            s.Put(2, 1, Full(Fig(st, "Neutral stehen (A-Pose)", new Proportions { HeightCm = cm, Belly = 170, Waist = 130, UpperArms = 150, Thighs = 140, Calves = 140 }), 30, 5));
            s.Put(3, 1, Full(Fig(st, "Neutral stehen (A-Pose)", new Proportions { HeightCm = cm, Build = 130, Shoulder = 120, Leg = 115, Neck = 130, Head = 115 }), 30, 5));
            s.Put(4, 1, Shot(Fig(st, "Neutral stehen (A-Pose)", null, null, true), 35, 5, 0.95, Head(m)));
            var hand = m["wrist_l"].World.Transform(new P3(0, -0.05, 0));
            s.Put(5, 1, Shot(m, 50, 5, 0.9, hand));
            s.Save(Path.Combine(folder, $"{st}-3-varianten.jpg"));
            // 4: Röcke, Schuhe, Arme, Objekt in der Hand
            s = new Sheet(6, 2);
            s.Put(0, 0, Full(Cl("tshirt", "rock", "schuhe", "Gehen"), 30, 5));
            s.Put(1, 0, Full(Cl("none", "kleid", "stiefel", "Neutral stehen (A-Pose)"), 30, 5));
            s.Put(2, 0, Full(Cl("langarm", "minirock", "schuhe", "Sitzen (Stuhl)"), 50, 5));
            s.Put(3, 0, Full(Cl("bandeau", "shorts", "socken", "Laufen"), 30, 5));
            s.Put(4, 0, Full(Cl("tanktop", "langkleid", "none", "Gehen"), 200, 5));
            s.Put(5, 0, Full(Fig(st, "Neutral stehen (A-Pose)", null, x => x.SetProp(new PropSettings { Type = PropType.Sword })), 30, 5));
            Mannequin Arms(double bend, double side) { var x = Fig(st, "Neutral stehen (A-Pose)"); foreach (var id in new[] { "shoulder_l", "shoulder_r" }) { x[id].BendValue = bend; x[id].SideValue = side; } x.Update(); return x; }
            s.Put(0, 1, Shot(Arms(0, 0), 20, 5, 1.7, chest)); s.Put(1, 1, Shot(Arms(0, 90), 20, 5, 1.9, chest)); s.Put(2, 1, Shot(Arms(0, 165), 20, 5, 2.1, chest));
            s.Put(3, 1, Shot(Arms(90, 0), 20, 5, 1.9, chest)); s.Put(4, 1, Shot(Arms(0, 90), 200, 5, 1.9, chest)); s.Put(5, 1, Shot(Arms(0, 165), 200, 5, 2.1, chest));
            s.Save(Path.Combine(folder, $"{st}-4-kleidung-arme.jpg"));
        }
        File.WriteAllText(Path.Combine(folder, $"{string.Join("-", list)}.txt"), log.ToString());
    }

    /// <summary>Testmodus --set-sheet: alle Kulissen (vier Blickrichtungen, Abend und Nacht) im Querformat.</summary>
    public static void Sets(string folder, string[] types)
    {
        Directory.CreateDirectory(folder); const int SW = 640, SH = 400;
        var m = Fig(FigureStyle.AnimeFemale, "Gehen", null, x => { x.SetHair(new HairSettings { Style = "schulter" }); x.SetClothing(new ClothingSettings { Top = "tshirt", Bottom = "rock", Shoes = "schuhe" }); }, true);
        foreach (var t in (types.Length > 0 ? types.Select(Enum.Parse<SetType>) : Enum.GetValues<SetType>().Where(t => t != SetType.None)))
        {
            var px = new byte[SW * 3 * SH * 2 * 4]; int k = 0; var sw = System.Diagnostics.Stopwatch.StartNew(); SetGeometry.Build(new SetSettings { Type = t }); long build = sw.ElapsedMilliseconds;
            foreach (var (yaw, pitch, dist, time, az) in new[] { (25.0, 6.0, 5.2, 45.0, 50.0), (-35, 14, 6.5, 45.0, -40), (160, 8, 5.2, 45.0, -60), (0, 2, 4.4, 45.0, 30), (20, 5, 5.2, 6, 155), (20, 5, 5.2, -28, -140) })
            {
                var cam = new OrbitCamera { Yaw = yaw, Pitch = pitch, Distance = dist, Target = new P3(0, 1.0, 0) };
                var b = new FormatConvertedBitmap(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = true, ShadowResolution = 1024, Set = new SetSettings { Type = t}, Light = new LightSettings { Azimuth = az, Elevation = time, Softness = 25 } }, SW, SH), PixelFormats.Bgra32, null, 0);
                b.CopyPixels(new System.Windows.Int32Rect(0, 0, SW, SH), px, SW * 3 * 4, (k / 3 * SH * SW * 3 + k % 3 * SW) * 4); k++;
            }
            var enc = new JpegBitmapEncoder { QualityLevel = 90 }; enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(SW * 3, SH * 2, 96, 96, PixelFormats.Bgra32, null, px, SW * 3 * 4)));
            using (var fs = File.Create(Path.Combine(folder, $"{t}.jpg"))) enc.Save(fs);
            File.WriteAllText(Path.Combine(folder, $"{t}.txt"), $"{t}: Aufbau {build} ms, {SetGeometry.Get(new SetSettings { Type = t }).Parts.Sum(p => p.Mesh.TriangleIndices.Count / 3)} Dreiecke, OpenGL {GlHost.Error}");
        }
    }

    /// <summary>Testmodus --cel-sheet: Cel-Shading bei Licht von vorne, seitlich und von hinten (bekleidete Figuren und Gliederpuppe).</summary>
    public static void Cel(string folder)
    {
        Directory.CreateDirectory(folder);
        var s = new Sheet(6, 3); int row = 0;
        LightSettings L(double az, double el) => new() { Toon = true, Azimuth = az, Elevation = el };
        foreach (var (st, top, bottom) in new[] { (FigureStyle.AnimeFemale, "tshirt", "shorts"), (FigureStyle.AnimeMale, "tanktop", "shorts"), (FigureStyle.Mannequin, "none", "none") })
        {
            var m = Fig(st, "Neutral stehen (A-Pose)", null, x => { if (st != FigureStyle.Mannequin) { x.SetHair(new HairSettings { Style = "schulter" }); x.SetClothing(new ClothingSettings { Top = top, Bottom = bottom, Shoes = "schuhe" }); } }, true);
            var c = new P3(0, 1.25, 0);
            s.Put(0, row, Full(m, 0, 3, L(0, 20))); s.Put(1, row, Shot(m, 0, 3, 1.7, c, L(0, 20))); s.Put(2, row, Shot(m, 35, 3, 1.7, c, L(35, 30)));
            s.Put(3, row, Shot(m, 90, 3, 1.7, c, L(90, 30))); s.Put(4, row, Shot(m, 20, 3, 1.7, c, L(-60, 40))); s.Put(5, row, Shot(m, 180, 3, 1.7, c, L(180, 30))); row++;
        }
        s.Save(Path.Combine(folder, "cel.jpg"));
    }

    /// <summary>Testmodus --hair-sheet: alle Frisuren aus der Nähe (vorne, schräg, hinten; normal und Cel-Shading).</summary>
    public static void Hair(string folder, string[] styles)
    {
        Directory.CreateDirectory(folder);
        foreach (var st in (styles.Length > 0 ? styles : new[] { "AnimeFemale" }).Select(Enum.Parse<FigureStyle>))
        {
            var all = HairStyleDef.All.Where(h => h.Id != "none").ToList();
            var time = System.Diagnostics.Stopwatch.StartNew(); var log = new System.Text.StringBuilder();
            for (int part = 0; part * 6 < all.Count; part++)
            {
            var s = new Sheet(6, 4);
            for (int i = 0; i < 6 && part * 6 + i < all.Count; i++)
            {
                var def = all[part * 6 + i];
                var m = Fig(st, "Neutral stehen (A-Pose)", null, x => x.SetHair(new HairSettings { Style = def.Id, MhHair = "none" }), true);
                var t = Head(m) + new V3(0, -0.07, 0);
                time.Restart(); for (int k = 0; k < 10; k++) m.Update(); log.AppendLine($"{st} {def.Id}: Update {time.ElapsedMilliseconds / 10.0:F1} ms");
                
                s.Put(i, 0, Shot(m, 20, 3, 1.15, t)); s.Put(i, 1, Shot(m, 90, 3, 1.15, t)); s.Put(i, 2, Shot(m, 200, 8, 1.15, t));
                s.Put(i, 3, Shot(m, 20, 3, 1.15, t, new LightSettings { Toon = true }));
            }
            s.Save(Path.Combine(folder, $"frisuren-{st}-{part + 1}.jpg"));
            }
            // Regler: Wellen, Pony, Fülle, Länge, Wind
            var v = new Sheet(6, 2); int n = 0;
            void Var(string style, Action<HairSettings> set, double yaw = 25)
            {
                var h = new HairSettings { Style = style, MhHair = "none", Wind = 0 }; set(h);
                var m = Fig(st, "Neutral stehen (A-Pose)", null, x => x.SetHair(h), true);
                v.Put(n % 6, n / 6, Shot(m, yaw, 3, 1.25, Head(m) + new V3(0, -0.08, 0))); n++;
            }
            Var("lang", h => h.Wave = 40); Var("lang", h => h.Wave = 100); Var("zopf", h => h.Wave = 80, 70); Var("bob", h => h.Wave = 60); Var("schulter", h => h.Volume = 200); Var("schulter", h => h.Volume = 50);
            Var("bob", h => h.Bangs = "seitlich"); Var("lang", h => h.Bangs = "scheitel"); Var("zopf", h => h.Bangs = "offen"); Var("kurz", h => h.Bangs = "offen"); Var("lang", h => h.Wind = 100); Var("zoepfegefl", h => h.Lift = 75);
            v.Save(Path.Combine(folder, $"varianten-{st}.jpg"));
            File.WriteAllText(Path.Combine(folder, $"{st}.txt"), log.ToString());
        }
    }

    private static P3 Head(Mannequin m) => m["head"].World.Transform(new P3(0, 0.05, 0));

    private static Mannequin Fig(FigureStyle st, string pose, Proportions? p = null, Action<Mannequin>? setup = null, bool hair = false)
    {
        var m = new Mannequin();
        m.SetFigure(st, hair, p ?? new Proportions { HeightCm = st.IsFemale() ? 168 : 180 });
        m.BodyColor = m.Face == FaceKinds.None ? PoseStudio.Geometry.Color.FromRgb(0xE4, 0xE3, 0xE9) : st.IsAnime() ? PoseStudio.Geometry.Color.FromRgb(0xF2, 0xD4, 0xC2) : PoseStudio.Geometry.Color.FromRgb(0xE3, 0xBE, 0xA2);
        m.HairColor = PoseStudio.Geometry.Color.FromRgb(0x5A, 0x3A, 0x2A);
        setup?.Invoke(m);
        m.SetPose(Presets.All.First(x => x.Name == pose).ToPose()); m.GroundToFloor();
        return m;
    }

    private static BitmapSource Full(Mannequin m, double yaw, double pitch, LightSettings? light = null)
    {
        double top = m.ComputeMaxY(), bottom = m.ComputeMinY();
        return Shot(m, yaw, pitch, 1.35 + 1.55 * Math.Max(1.0, top - bottom), new P3(m.PelvisWorld.X, (top + bottom) / 2, m.PelvisWorld.Z), light);
    }

    private static BitmapSource Shot(Mannequin m, double yaw, double pitch, double dist, P3 target, LightSettings? light = null) =>
        SceneFactory.Render(m, new OrbitCamera { Yaw = yaw, Pitch = pitch, Distance = dist, Target = target },
            new SceneOptions { Floor = false, Shadow = false, Light = light ?? new LightSettings(), Background = Color.FromRgb(0xF4, 0xF4, 0xF4) }, W, H);
}
