using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using P3 = PoseStudio.Geometry.Point3D;
using G = PoseStudio.Geometry;

namespace PoseStudio;

/// <summary>Testmodus --gl-compare: dieselben Szenen links mit dem WPF-Renderer, rechts mit dem OpenGL-ES-Renderer
/// (ANGLE), dazu Zeiten. Grundlage für die Tablet-App und die Entscheidung, ob Windows den GL-Renderer übernimmt.</summary>
internal static class GlCompareTest
{
    public static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        using var egl = EglOffscreen.Create();
        log.AppendLine($"OpenGL: {egl.Renderer}");
        using var gl = new SceneRenderer(egl.Gl);

        var skin = PoseStudio.Geometry.Color.FromRgb(0xE3, 0xBE, 0xA2);
        var suit = PoseStudio.Geometry.Color.FromRgb(0xE4, 0xE3, 0xE9);
        Mannequin Fig(FigureStyle st, string pose, Action<Mannequin>? setup = null)
        {
            var m = new Mannequin(); m.SetFigure(st, st != FigureStyle.Mannequin, new Proportions { HeightCm = st.IsFemale() ? 168 : 180 });
            m.BodyColor = st == FigureStyle.Mannequin ? PoseStudio.Geometry.Color.FromRgb(0xD9, 0xB8, 0x8F) : st.IsSmooth() ? suit : skin;
            m.HairColor = PoseStudio.Geometry.Color.FromRgb(0x5A, 0x3A, 0x2A);
            setup?.Invoke(m);
            m.SetPose(Presets.All.First(p => p.Name == pose).ToPose()); m.GroundToFloor();
            return m;
        }
        void Clothes(Mannequin m) => m.SetClothing(new ClothingSettings { RealTop = "toigo_basic_tucked_t-shirt", RealBottom = "toigo_wool_pants", RealShoes = "toigo_ankle_boots_female", TopColor = "#C8D4E8", BottomColor = "#3E4C6E" });

        var cases = new (string Name, Mannequin Fig, LightSettings Light, bool Floor)[]
        {
            ("Realistisch w, Kleidung", Fig(FigureStyle.RealFemale, "Gehen", Clothes), new LightSettings(), true),
            ("Realistisch m", Fig(FigureStyle.RealMale, "Hände hinter dem Kopf"), new LightSettings { Azimuth = -40 }, true),
            ("Gliederpuppe", Fig(FigureStyle.Mannequin, "Sitzen (Stuhl)"), new LightSettings(), true),
            ("Glatt w", Fig(FigureStyle.SmoothFemale, "Neutral stehen (A-Pose)"), new LightSettings(), false),
            ("Cel-Shading", Fig(FigureStyle.RealFemale, "Gehen", Clothes), new LightSettings { Toon = true }, true),
            ("2D flach", Fig(FigureStyle.AnimeFemale, "Gehen"), new LightSettings { Toon = true, ToonStyle = 1 }, false),
            ("Strichzeichnung", Fig(FigureStyle.RealFemale, "Hände hinter dem Kopf", Clothes), new LightSettings { Toon = true, ToonStyle = 2 }, false),
        };
        cases[1].Fig.Select(cases[1].Fig["knee_l"]);   // Hervorhebung prüfen

        const int W = 420, H = 560;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int i = 0; i < cases.Length; i++)
            {
                var c = cases[i];
                var m = c.Fig;
                double top = m.ComputeMaxY(), bottom = m.ComputeMinY();
                var cam = new OrbitCamera { Yaw = 25, Pitch = 8, Distance = 4.2, Target = new P3(m.PelvisWorld.X, (top + bottom) / 2, m.PelvisWorld.Z) };
                var bg = PoseStudio.Geometry.Color.FromRgb(0xEE, 0xEE, 0xEE);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var wpf = SceneFactory.RenderWpf(new[] { m }, cam, new SceneOptions { Floor = c.Floor, Shadow = true, Light = c.Light, Background = bg.ToWpf() }, W, H);
                long tWpf = sw.ElapsedMilliseconds;

                var opts = new GlSceneOptions { Floor = c.Floor, Shadow = true, Light = c.Light, Background = bg };
                gl.RenderImage(new[] { m }, cam, opts, W, H);          // erster Lauf: Netze hochladen
                sw.Restart();
                byte[] rgba = Array.Empty<byte>();
                for (int r = 0; r < 5; r++) rgba = gl.RenderImage(new[] { m }, cam, opts, W, H);
                long tGl = sw.ElapsedMilliseconds / 5;
                // Posenänderung: Figur neu berechnen und hochladen
                sw.Restart();
                m.Update();
                gl.RenderImage(new[] { m }, cam, opts, W, H);
                long tUpd = sw.ElapsedMilliseconds;

                dc.DrawImage(wpf, new Rect(0, i * H, W, H));
                dc.DrawImage(ToBitmap(rgba, W, H), new Rect(W, i * H, W, H));
                var tf = new Typeface("Segoe UI");
                dc.DrawText(new FormattedText($"WPF – {c.Name}", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 14, Brushes.Black, 1), new Point(6, i * H + 4));
                dc.DrawText(new FormattedText("OpenGL ES", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 14, Brushes.Black, 1), new Point(W + 6, i * H + 4));
                log.AppendLine($"{c.Name}: WPF {tWpf} ms, OpenGL {tGl} ms (mit Update + Hochladen {tUpd} ms)");
            }
        var rtb = new RenderTargetBitmap(2 * W, cases.Length * H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "gl-vergleich.jpg"), 90);
        Extras(folder, gl, Fig, Clothes, log);
        File.WriteAllText(Path.Combine(folder, "gl-vergleich.txt"), log.ToString());
    }

    /// <summary>Zweiter Bogen: Kulissen, Hintergrundbild, transparenter Hintergrund, ControlNet-Bilder und Maske.</summary>
    private static void Extras(string folder, SceneRenderer gl, Func<FigureStyle, string, Action<Mannequin>?, Mannequin> fig, Action<Mannequin> clothes, System.Text.StringBuilder log)
    {
        const int W = 420, H = 560;
        var m = fig(FigureStyle.RealFemale, "Gehen", clothes);
        double top = m.ComputeMaxY(), bottom = m.ComputeMinY();
        var cam = new OrbitCamera { Yaw = 25, Pitch = 8, Distance = 4.2, Target = new P3(m.PelvisWorld.X, (top + bottom) / 2, m.PelvisWorld.Z) };
        var camBack = new OrbitCamera { Yaw = 160, Pitch = 12, Distance = 4.6, Target = cam.Target };

        // Testbild für den Hintergrund: Verlauf mit Raster (gleiche Bytes für beide Renderer)
        int iw = 640, ih = 360;
        var rgba = new byte[iw * ih * 4];
        for (int y = 0; y < ih; y++)
            for (int x = 0; x < iw; x++)
            {
                int i = (y * iw + x) * 4;
                bool line = x % 80 < 3 || y % 80 < 3;
                rgba[i] = (byte)(line ? 40 : 90 + x * 120 / iw); rgba[i + 1] = (byte)(line ? 40 : 140 + y * 80 / ih); rgba[i + 2] = (byte)(line ? 40 : 200); rgba[i + 3] = 255;
            }
        var glImg = new GlImage { Width = iw, Height = ih, Rgba = rgba };
        var wpfImg = ToBitmap(rgba, iw, ih);

        var cases = new (string Name, OrbitCamera Cam, SetSettings Set, bool Transparent, bool Image)[]
        {
            ("Studio", cam, new SetSettings { Type = SetType.Studio }, false, false),
            ("Raum Holz", cam, new SetSettings { Type = SetType.Room }, false, false),
            ("Raum Fliesen, von hinten", camBack, new SetSettings { Type = SetType.Room, Floor = "Tiles" }, false, false),
            ("Straße", cam, new SetSettings { Type = SetType.Street }, false, false),
            ("Strand", cam, new SetSettings { Type = SetType.Beach }, false, false),
            ("Wiese", camBack, new SetSettings { Type = SetType.Meadow }, false, false),
            ("Hintergrundbild", cam, new SetSettings(), false, true),
            ("Transparent ohne Boden", cam, new SetSettings(), true, false),
        };
        int rows = cases.Length + 1;
        var dv = new DrawingVisual();
        var tf = new Typeface("Segoe UI");
        void Label(DrawingContext dc, string t, double x, double y) =>
            dc.DrawText(new FormattedText(t, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 14, Brushes.Black, 1), new Point(x + 6, y + 4));
        var checker = new DrawingBrush(new GeometryDrawing(Brushes.Plum, null, new GeometryGroup { Children = { new RectangleGeometry(new Rect(0, 0, 10, 10)), new RectangleGeometry(new Rect(10, 10, 10, 10)) } }))
        { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 20, 20), ViewportUnits = BrushMappingMode.Absolute };
        using (var dc = dv.RenderOpen())
        {
            for (int i = 0; i < cases.Length; i++)
            {
                var c = cases[i];
                var wo = new SceneOptions { Floor = !c.Transparent, Shadow = true, Light = new LightSettings(), Set = c.Set, Transparent = c.Transparent,
                    Background = c.Transparent ? Colors.Transparent : Color.FromRgb(0xEE, 0xEE, 0xEE), ShadowResolution = 2048 };
                if (c.Image) { wo.BackgroundImage = wpfImg; wo.BackgroundStretch = Stretch.UniformToFill; }
                var go = new GlSceneOptions { Floor = !c.Transparent, Shadow = true, Light = new LightSettings(), Set = c.Set, Transparent = c.Transparent,
                    BackgroundImage = c.Image ? glImg : null, BackgroundStretch = ImageStretch.UniformToFill };
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var a = SceneFactory.RenderWpf(new[] { m }, c.Cam, wo, W, H);
                long tw = sw.ElapsedMilliseconds; sw.Restart();
                var b = ToBitmap(gl.RenderImage(new[] { m }, c.Cam, go, W, H), W, H);
                long tg = sw.ElapsedMilliseconds;
                if (c.Transparent) { dc.DrawRectangle(checker, null, new Rect(0, i * H, W, H)); dc.DrawRectangle(checker, null, new Rect(W, i * H, W, H)); }
                dc.DrawImage(a, new Rect(0, i * H, W, H));
                dc.DrawImage(b, new Rect(W, i * H, W, H));
                Label(dc, $"WPF – {c.Name}", 0, i * H); Label(dc, "OpenGL ES", W, i * H);
                log.AppendLine($"{c.Name}: WPF {tw} ms, OpenGL {tg} ms (inkl. Kulisse aufbauen beim ersten Mal)");
            }
            // ControlNet und Maske: WPF und GL je halb breit
            int y0 = cases.Length * H, hw = W / 2;
            var figs = new[] { m };
            dc.DrawImage(SceneFactory.RenderControlWpf(figs, cam, SceneFactory.ControlMode.Pose3D, hw, H), new Rect(0, y0, hw, H));
            dc.DrawImage(ToBitmap(gl.RenderControl(figs, cam, false, hw, H), hw, H), new Rect(hw, y0, hw, H));
            dc.DrawImage(SceneFactory.RenderControlWpf(figs, cam, SceneFactory.ControlMode.Regions, hw, H), new Rect(W, y0, hw, H));
            dc.DrawImage(ToBitmap(gl.RenderControl(figs, cam, true, hw, H), hw, H), new Rect(W + hw, y0, hw, H));
            Label(dc, "Pose3D: WPF | GL", 0, y0); Label(dc, "Regionen: WPF | GL", W, y0);
            var mask = gl.RenderMask(figs, cam, new LightSettings { Toon = true }, W, H);
            var wmask = SceneFactory.AlphaMask(SceneFactory.RenderWpf(figs, cam, new SceneOptions { Background = Colors.Transparent, Transparent = true, Floor = false, Shadow = false, Light = new LightSettings { Toon = true } }, W, H));
            int diff = 0;
            for (int i = 0; i < mask.Length; i++) if (Math.Abs(mask[i] - wmask[i]) > 128) diff++;
            log.AppendLine($"Maske: {diff * 100.0 / mask.Length:F2} % der Pixel weichen ab (Figur {mask.Count(v => v > 128) * 100.0 / mask.Length:F1} % des Bildes)");

            // Treffer: Mitte zwischen zwei Gelenken antippen → erwartetes Gelenk (Kleidung trifft das Gelenk darunter)
            var drag = new PoseDragger { Camera = cam, Width = W, Height = H };
            var sb = new System.Text.StringBuilder("Treffer:");
            int bad = 0;
            foreach (var (a, bj, want) in new[] { ("knee_l", "ankle_l", "knee_l"), ("hip_r", "knee_r", "hip_r"), ("elbow_l", "wrist_l", "elbow_l"), ("neck", "head", "neck|head"), ("spine", "chest", "spine") })
            {
                if (!m.Joints.Any(j => j.Id == a) || !m.Joints.Any(j => j.Id == bj)) continue;
                var pa = m[a].World.Transform(new PoseStudio.Geometry.Point3D(0, 0, 0));
                var pb = m[bj].World.Transform(new PoseStudio.Geometry.Point3D(0, 0, 0));
                var sp = drag.ToScreen(new PoseStudio.Geometry.Point3D((pa.X + pb.X) / 2, (pa.Y + pb.Y) / 2, (pa.Z + pb.Z) / 2));
                var sw2 = System.Diagnostics.Stopwatch.StartNew();
                var hit = drag.Pick(figs, sp.X, sp.Y);
                string got = hit?.Joint?.Id ?? "nichts";
                if (!want.Split('|').Contains(got)) bad++;
                sb.Append($" {want}→{got} ({sw2.ElapsedMilliseconds} ms)");
            }
            log.AppendLine(sb + (bad > 0 ? " FEHLER" : " OK"));
        }
        var rtb = new RenderTargetBitmap(2 * W, rows * H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "gl-vergleich-2.jpg"), 90);
    }

    /// <summary>RGBA (OpenGL) → WPF-Bild (BGRA).</summary>
    internal static BitmapSource ToBitmap(byte[] rgba, int w, int h)
    {
        var bgra = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            bgra[i] = rgba[i + 2]; bgra[i + 1] = rgba[i + 1]; bgra[i + 2] = rgba[i]; bgra[i + 3] = rgba[i + 3];
        }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
        bmp.Freeze();
        return bmp;
    }
}

/// <summary>Testmodus --drag-fuzz: zufälliges Ziehen wie auf dem Tablet (PoseDragger) – sucht Ausnahmen, ungültige Werte
/// (NaN) und prüft, ob „Grundstellung“ wieder genau die frisch aufgebaute Figur ergibt.</summary>
internal static class DragFuzzTest
{
    public static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        var rnd = new Random(7);
        foreach (var style in new[] { FigureStyle.RealFemale, FigureStyle.Mannequin, FigureStyle.AnimeFemale, FigureStyle.Female, FigureStyle.SmoothMale })
        {
            Mannequin Make()
            {
                var m = new Mannequin(); m.SetFigure(style, style != FigureStyle.Mannequin, new Proportions { HeightCm = 168 });
                if (style.IsReal()) m.SetClothing(new ClothingSettings { RealTop = "toigo_basic_tucked_t-shirt", RealBottom = "toigo_wool_pants" });
                m.ResetAll(); m.GroundToFloor();
                return m;
            }
            var fig = Make();
            var cam = new OrbitCamera { Yaw = 20, Pitch = 8, Distance = 3.6, Target = new P3(0, 0.9, 0) };
            var drag = new PoseDragger { Camera = cam, Width = 800, Height = 1000 };
            int steps = 0, errors = 0, nan = 0, deeper = 0;
            double maxDeeper = 0;
            var col = BodyCollider.For(fig);
            log.AppendLine($"{style}: Hülle " + string.Join(", ", col.Capsules.Select(c => $"{c.Name} {c.Radius * 100:F1}")) + $" cm, {col.PairCount} Paare");
            string? firstError = null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int g = 0; g < 120; g++)
            {
                cam.Yaw = rnd.Next(0, 360); cam.Pitch = rnd.Next(-30, 60);
                double x = rnd.NextDouble() * 800, y = rnd.NextDouble() * 1000;
                var hit = drag.Pick(new[] { fig }, x, y);
                if (hit?.Joint is not { } j || hit.IsProp) continue;
                G.Vector3D? ik = null; G.Point3D? ground = drag.GroundHit(x, y);
                for (int s = 0; s < 25; s++)
                {
                    double dx = (rnd.NextDouble() - 0.5) * 80, dy = (rnd.NextDouble() - 0.5) * 80;
                    try
                    {
                        fig.UpdateJoints();
                        var pBefore = BodyCollider.For(fig).Penetrations();
                        if (j.Id == "pelvis") drag.DragFigure(fig, x += dx, y += dy, ref ground);
                        else if (PoseDragger.IsLimbEnd(j) && !fig.HandHoldsProp(j)) drag.DragLimbEnd(fig, j, dx, dy, ref ik);
                        else if (rnd.Next(6) == 0 && fig.IsLimbJoint(j)) drag.Swivel(fig, j, dx);
                        else if (rnd.Next(5) == 0 && (j.Bend ?? j.Side ?? j.Twist) is { } ax)
                        {
                            int axis = j.Bend != null ? rnd.Next(3) : j.Side != null ? 1 : 2;
                            var def = axis == 0 ? j.Bend : axis == 1 ? j.Side : j.Twist;
                            if (def != null) drag.SetAxis(fig, j, axis, def.Min + rnd.NextDouble() * (def.Max - def.Min));
                        }
                        else drag.FollowPointer(fig, j, dx, dy);
                        fig.Update(); fig.GroundToFloor();
                        fig.UpdateJoints();
                        if (j.Id != "pelvis" && !BodyCollider.For(fig).NoDeeper(pBefore, 0.002))
                        { deeper++; maxDeeper = Math.Max(maxDeeper, BodyCollider.For(fig).Penetrations().Zip(pBefore).Max(z => z.First - z.Second)); }
                        steps++;
                        if (Bad(fig, out var what)) { nan++; firstError ??= $"NaN nach {j.Id}: {what}"; fig.ResetAll(); }
                    }
                    catch (Exception ex) { errors++; firstError ??= $"{j.Id}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}"; }
                }
            }
            long ms = sw.ElapsedMilliseconds;
            // Grundstellung muss die frische Figur ergeben
            fig.ResetAll(); fig.GroundToFloor();
            var fresh = Make();
            double maxDiff = 0; int partsDiff = 0;
            var a = fig.WorldMeshes().ToList(); var b = fresh.WorldMeshes().ToList();
            if (a.Count != b.Count) partsDiff = Math.Abs(a.Count - b.Count);
            for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                var pa = a[i].Mesh.Positions; var pb = b[i].Mesh.Positions;
                if (pa.Count != pb.Count) { partsDiff++; continue; }
                for (int k = 0; k < pa.Count; k++)
                {
                    var qa = a[i].Transform.Transform(pa[k]); var qb = b[i].Transform.Transform(pb[k]);
                    maxDiff = Math.Max(maxDiff, (qa - qb).Length);
                }
            }
            var jd = fig.Joints.Zip(fresh.Joints).Where(p => Math.Abs(p.First.BendValue - p.Second.BendValue) + Math.Abs(p.First.SideValue - p.Second.SideValue) + Math.Abs(p.First.TwistValue - p.Second.TwistValue) > 1e-9).Select(p => p.First.Id).ToList();
            // Hand zum Bauch ziehen: mit Kollision bleibt sie an der Rumpfhülle, ohne steckt sie darin
            {
                (double clear, double pen0, double pen1) Run(bool collision)
                {
                    var hf = Make();
                    var hd = new PoseDragger { Camera = new OrbitCamera { Yaw = 0, Pitch = 5, Distance = 3, Target = new P3(0, 1.0, 0) }, Width = 800, Height = 1000, Collision = collision };
                    var wr = hf["wrist_r"];
                    var belly = hf["spine"].World.Transform(new G.Point3D(0, 0.05, 0));
                    G.Vector3D? ik2 = null;
                    var c0 = BodyCollider.For(hf); hf.UpdateJoints(); double pa = c0.Penetration();
                    for (int s2 = 0; s2 < 80; s2++)
                    {
                        var hand = wr.World.Transform(new G.Point3D(0, 0, 0));
                        var a2 = hd.ToScreen(hand); var b2 = hd.ToScreen(belly);
                        double len = Math.Max(1, Math.Sqrt((b2.X - a2.X) * (b2.X - a2.X) + (b2.Y - a2.Y) * (b2.Y - a2.Y)));
                        if (len < 2) break;
                        hd.DragLimbEnd(hf, wr, (b2.X - a2.X) / Math.Max(len, 12) * 12, (b2.Y - a2.Y) / Math.Max(len, 12) * 12, ref ik2);
                        hf.Update();
                    }
                    var c1 = BodyCollider.For(hf); hf.UpdateJoints();
                    return (Math.Min(c1.Clearance("Hand_r", "Bauch"), c1.Clearance("Hand_r", "Becken")), pa, c1.Penetration());
                }
                var with = Run(true); var without = Run(false);
                log.AppendLine($"  Hand zum Bauch: Abstand zur Rumpfhülle mit Kollision {with.clear * 100:F1} cm (Eindringen gesamt {with.pen0 * 100:F1} → {with.pen1 * 100:F1} cm), ohne {without.clear * 100:F1} cm" +
                               (without.clear >= -0.02 ? " (ohne Kollision nicht erreichbar)" : with.clear > -0.3 * 0.12 && with.clear < 0.04 ? " OK" : " FEHLER"));
            }
            // Bein über das andere drehen (wie mit den Reglern): Knie beugen, Oberschenkel nach innen drehen und heben
            if (style != FigureStyle.Mannequin)
            {
                (string Name, double Start, double End)[] Legs(bool collision)
                {
                    var lf = Make();
                    var ld = new PoseDragger { Camera = cam, Width = 800, Height = 1000, Collision = collision };
                    var hip = lf["hip_l"]; var knee = lf["knee_l"];
                    var pairs = new[] { ("Unterschenkel_l", "Unterschenkel_r"), ("Unterschenkel_l", "Oberschenkel_r"), ("Fuß_l", "Unterschenkel_r"), ("Oberschenkel_l", "Oberschenkel_r") };
                    var c0 = BodyCollider.For(lf); lf.UpdateJoints();
                    var start = pairs.Select(pp => c0.Clearance(pp.Item1, pp.Item2)).ToArray();
                    for (double v = 0; v <= 90; v += 3) { ld.SetAxis(lf, knee, 0, v); }
                    for (double v = 0; v <= 22; v += 2) { ld.SetAxis(lf, hip, 0, v); }
                    for (double v = 0; v >= -15; v -= 1.5) { ld.SetAxis(lf, hip, 1, v); }
                    for (double v = 0; v <= 45; v += 1.5) { ld.SetAxis(lf, hip, 2, v); }
                    lf.Update();
                    var c = BodyCollider.For(lf); lf.UpdateJoints();
                    return pairs.Select((pp, i) => ($"{pp.Item1}/{pp.Item2}", start[i], c.Clearance(pp.Item1, pp.Item2))).ToArray();
                }
                var lw = Legs(true); var lo = Legs(false);
                bool okLegs = lw.All(x => x.End > Math.Min(x.Start, 0) - 0.03);   // erlaubte Berührung: 15 % der beiden Radien
                log.AppendLine("  Bein über Bein (Regler), Abstand Start → mit/ohne Kollision: " +
                    string.Join("; ", lw.Zip(lo).Select(z => $"{z.First.Name} {z.First.Start * 100:F1} → {z.First.End * 100:F1}/{z.Second.End * 100:F1} cm")) + (okLegs ? " OK" : " FEHLER"));
            }
            // Objekt ziehen (Schwert rechts): bewegt sich in der Bildebene, die Hand greift weiter
            if (style.IsReal())
            {
                var pf = Make();
                var pp = new PropSettings { Type = PropType.Sword, Hold = HoldMode.Right }; pp.ApplyDefaultPlacement(); pf.SetProp(pp);
                var pd = new PoseDragger { Camera = new OrbitCamera { Yaw = 0, Pitch = 5, Distance = 3, Target = new P3(0, 1.0, 0) }, Width = 800, Height = 1000 };
                // Antippen: Mitte der Objekt-Teile (Klinge) muss das Objekt treffen
                var propParts = pf.Parts.Where(pt => pf.IsPropPart(pt)).ToList();
                var pts = propParts.SelectMany(pt => pt.Mesh.Positions.Select(q => pt.Transform.Transform(q))).ToList();
                string pick = "keine Objekt-Teile";
                if (pts.Count > 0)
                {
                    var c = new G.Point3D(pts.Average(q => q.X), pts.Average(q => q.Y), pts.Average(q => q.Z));
                    var sp = pd.ToScreen(c);
                    var hit = pd.Pick(new[] { pf }, sp.X, sp.Y);
                    pick = hit == null ? "nichts getroffen" : hit.IsProp ? "Objekt" : $"Gelenk {hit.Joint?.Id}";
                    var tr = propParts[0].Transform;
                    pick += $" (Teile {propParts.Count}, Punkte {pts.Count}, Det {tr.Determinant:F3}, Hülle {propParts[0].Mesh.Bounds.SizeX:F2}/{propParts[0].Mesh.Bounds.SizeY:F2})";
                }
                log.AppendLine($"  Objekt antippen: {pick}" + (pick.StartsWith("Objekt") ? " OK" : " FEHLER"));
                if (pts.Count > 0)
                {
                    var c = new G.Point3D(pts.Average(q => q.X), pts.Average(q => q.Y), pts.Average(q => q.Z));
                    var sp = pd.ToScreen(c);
                    bool near = pd.NearProp(pf, sp.X + 15, sp.Y, 24), far = pd.NearProp(pf, sp.X + 200, sp.Y, 24);
                    log.AppendLine($"  Objekt mit Fangbereich: 15 px daneben {near}, 200 px daneben {far}" + (near && !far ? " OK" : " FEHLER"));
                }
                var before = pf.PropWorld.Transform(new G.Point3D(0, 0, 0));
                for (int k = 0; k < 20; k++) { pd.DragProp(pf, 4, 0); pf.Update(); }
                var after = pf.PropWorld.Transform(new G.Point3D(0, 0, 0));
                double moved = (after - before).Length;
                log.AppendLine($"  Objekt ziehen: {moved * 100:F1} cm bewegt, Griff-Abweichung {pf.LastGripError * 100:F1} cm" + (moved > 0.05 && pf.LastGripError < 0.05 ? " OK" : " FEHLER"));
            }
            log.AppendLine($"  {steps} Schritte in {ms} ms ({(steps > 0 ? ms / (double)steps : 0):F1} ms/Schritt), zu tief eingedrungen {deeper} (max {maxDeeper * 100:F2} cm), Ausnahmen {errors}, NaN {nan}; " +
                           $"nach Grundstellung: max. Abweichung {maxDiff * 1000:F2} mm, Teile verschieden {partsDiff}, Gelenke verschieden {jd.Count} {string.Join(",", jd.Take(8))}");
            if (firstError != null) log.AppendLine("  erster Fehler: " + firstError);
        }
        File.WriteAllText(Path.Combine(folder, "drag-fuzz.txt"), log.ToString());
    }

    private static bool Bad(Mannequin m, out string what)
    {
        foreach (var j in m.Joints)
        {
            if (double.IsNaN(j.BendValue + j.SideValue + j.TwistValue)) { what = "Wert " + j.Id; return true; }
            var w = j.World;
            if (double.IsNaN(w.M11 + w.M22 + w.M33 + w.OffsetX + w.OffsetY + w.OffsetZ)) { what = "Matrix " + j.Id; return true; }
        }
        foreach (var p in m.Parts)
            foreach (var q in p.Mesh.Positions)
                if (double.IsNaN(q.X + q.Y + q.Z)) { what = "Netz " + p.Kind + "/" + p.Joint.Id; return true; }
        what = "";
        return false;
    }
}

/// <summary>Testmodus --update-profile: Zeit und Speicher je Teilschritt einer Posenänderung (Grundlage für Tablet-Tempo).</summary>
internal static class UpdateProfile
{
    public static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        foreach (var (name, setup) in new (string, Action<Mannequin>)[]
        {
            ("Realistisch w nackt", m => { }),
            ("Realistisch w + Kleidung", m => m.SetClothing(new ClothingSettings { RealTop = "toigo_basic_tucked_t-shirt", RealBottom = "toigo_wool_pants", RealShoes = "toigo_ankle_boots_female" })),
            ("Realistisch w + Kleidung + Haare", m => { m.SetClothing(new ClothingSettings { RealTop = "toigo_basic_tucked_t-shirt", RealBottom = "toigo_wool_pants" }); m.SetHair(new HairSettings { MhHair = "auto" }); }),
        })
        {
            var m = new Mannequin(); m.SetFigure(FigureStyle.RealFemale, true, new Proportions { HeightCm = 168 });
            setup(m);
            m.SetPose(Presets.All.First(p => p.Name == "Gehen").ToPose()); m.GroundToFloor();
            var j = m["elbow_l"];
            (double ms, long kb) Measure(Action a, int n = 20)
            {
                a(); GC.Collect();
                long b0 = GC.GetAllocatedBytesForCurrentThread();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < n; i++) { j.BendValue = 10 + i % 7; a(); }
                return (sw.Elapsed.TotalMilliseconds / n, (GC.GetAllocatedBytesForCurrentThread() - b0) / n / 1024);
            }
            var full = Measure(m.Update);
            var joints = Measure(m.UpdateJoints);
            var ground = Measure(() => m.GroundToFloor());
            var verts = m.Parts.Sum(p => p.Mesh.Positions.Count);
            log.AppendLine($"{name}: Teile {m.Parts.Count}, Punkte {verts}; Update {full.ms:F1} ms / {full.kb} KB, nur Gelenke {joints.ms:F2} ms, GroundToFloor {ground.ms:F1} ms / {ground.kb} KB");
            log.AppendLine("  Teile: " + string.Join(", ", m.Parts.GroupBy(p => p.Kind).Select(g => $"{g.Key}×{g.Count()} ({g.Sum(p => p.Mesh.Positions.Count)} P., {(g.Any(p => p.Dynamic) ? "dyn" : g.Any(p => p.Gen != null) ? "gen" : g.Any(p => p.Skin != null) ? "skin" : "starr")})")));
        }
        File.WriteAllText(Path.Combine(folder, "update-profile.txt"), log.ToString());
    }
}
