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
        File.WriteAllText(Path.Combine(folder, "gl-vergleich.txt"), log.ToString());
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
