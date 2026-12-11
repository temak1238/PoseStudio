using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using P3 = PoseStudio.Geometry.Point3D;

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
                var wpf = SceneFactory.Render(m, cam, new SceneOptions { Floor = c.Floor, Shadow = true, Light = c.Light, Background = bg.ToWpf() }, W, H);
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
                var a = SceneFactory.Render(m, c.Cam, wo, W, H);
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
            dc.DrawImage(SceneFactory.RenderControl(figs, cam, SceneFactory.ControlMode.Pose3D, hw, H), new Rect(0, y0, hw, H));
            dc.DrawImage(ToBitmap(gl.RenderControl(figs, cam, false, hw, H), hw, H), new Rect(hw, y0, hw, H));
            dc.DrawImage(SceneFactory.RenderControl(figs, cam, SceneFactory.ControlMode.Regions, hw, H), new Rect(W, y0, hw, H));
            dc.DrawImage(ToBitmap(gl.RenderControl(figs, cam, true, hw, H), hw, H), new Rect(W + hw, y0, hw, H));
            Label(dc, "Pose3D: WPF | GL", 0, y0); Label(dc, "Regionen: WPF | GL", W, y0);
            var mask = gl.RenderMask(figs, cam, new LightSettings { Toon = true }, W, H);
            var wmask = SceneFactory.AlphaMask(SceneFactory.Render(figs, cam, new SceneOptions { Background = Colors.Transparent, Transparent = true, Floor = false, Shadow = false, Light = new LightSettings { Toon = true } }, W, H));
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
