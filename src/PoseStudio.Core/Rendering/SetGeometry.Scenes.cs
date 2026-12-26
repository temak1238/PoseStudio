using PoseStudio.Geometry;

namespace PoseStudio.Rendering;

/// <summary>Die einzelnen Kulissen (Landschaften, Innenraum, Straße).</summary>
public static partial class SetGeometry
{
    // ================================================================= Landschaften

    private static void Meadow(SetScene3D s)
    {
        double H(double x, double z) => 3.2 * Noise3(x * 0.018 + 3, 0, z * 0.018) + 1.1 * Noise3(x * 0.05, 4, z * 0.05);
        var g1 = C("#5F9140"); var g2 = C("#86A84C");
        Add(s, Terrain(H), SetSurface.Grass, g1, g2);
        var r = new Random(11); var (bark, leaf, spot) = Plants();
        foreach (var (x, z) in Places(r, 26, 13, 70, 6)) Tree(bark, leaf, spot, r, x, Ground(H, x, z), z, 5 + r.NextDouble() * 4);
        foreach (var (x, z) in Places(r, 16, 9, 40, 3)) { double k = 0.4 + r.NextDouble() * 0.6; double y = Ground(H, x, z); for (int i = 0; i < 3; i++) leaf.Blob(new Point3D(x + (i - 1) * k * 0.8, y + k * 0.5, z + r.NextDouble() * k * 0.5), new Vector3D(k, k * 0.8, k), 0.25, r.Next(999), 0.9, r.NextDouble()); spot.Disc(x, z, k * 2, y + 0.012); }
        Add(s, spot, SetSurface.Grass, g1, g2, spot: true);
        Add(s, bark, SetSurface.Bark, C("#6A4F38"), prop: true); Add(s, leaf, SetSurface.Foliage, C("#4C7F33"), C("#8FAE45"), two: true, prop: true);
        var blade = new Mb(); Tufts(blade, r, 3200, 0.45, 14, 0.075); Add(s, blade, SetSurface.Blade, C("#5C9A3C"), C("#B4CE68"), two: true);
        Flowers(s, r, 420, 0.9, 11, "#F7F5EC", "#F2C93B", "#D9688E", "#8D7BD0");
        s.Sky = new SetSky { Top = C("#3F7CC4"), Horizon = C("#D3E5F2"), Clouds = 0.55, Ridge = 1, RidgeColor = C("#7E9C94"), FogDistance = 170 };
    }

    private static double Ground(Func<double, double, double> h, double x, double z) { double r = Math.Sqrt(x * x + z * z); return r < 14 ? 0 : h(x, z) * Step(14, 60, r); }

    private static void Beach(SetScene3D s)
    {
        // Strand, Ufer, Schaum und Meer liegen in einer Fläche; der Shader mischt nach dem Abstand zum Wasser (ab z ≈ −7)
        double H(double x, double z) => z > 0 ? 1.6 * Step(0, 60, z) * (0.6 + Noise3(x * 0.05, 1, z * 0.05)) + 0.5 * Step(0, 30, z) : 0;
        Add(s, Terrain(H), SetSurface.Beach, C("#E3CD9E"), C("#2F86A8"));
        var r = new Random(5); var (bark, leaf, spot) = Plants();
        foreach (var (x, z, h, l) in new[] { (-6.2, -3.6, 6.4, 1.6), (-8.4, -1.6, 5.2, -0.9), (8.8, -2.6, 6.9, -1.9), (12.5, 3.5, 5.8, -1.2), (-12.0, 5.5, 6.2, 1.2), (7.5, 11.5, 6.4, 1.0), (-6.5, 13.0, 5.6, -1.0) }) Palm(bark, leaf, spot, r, x, z, h, l);
        Add(s, spot, SetSurface.Beach, C("#E3CD9E"), C("#2F86A8"), spot: true);
        Add(s, bark, SetSurface.Bark, C("#8A6E50"), prop: true); Add(s, leaf, SetSurface.Foliage, C("#3F7E35"), C("#8DB04A"), two: true, prop: true);
        var rock = new Mb();
        foreach (var (x, z, k) in new[] { (5.2, -7.8, 0.7), (6.3, -8.3, 1.0), (4.6, -8.9, 0.5), (-10.5, -9.5, 1.3), (-9.2, -8.7, 0.6), (15.0, -14.0, 2.0) }) rock.Blob(new Point3D(x, k * 0.12, z), new Vector3D(k, k * 0.62, k * 0.8), 0.35, r.Next(999), 1, r.NextDouble());
        Add(s, rock, SetSurface.Rock, C("#7D766C"), prop: true);
        // Muscheln und Steinchen
        var shell = new Mb(); foreach (var (x, z) in Places(r, 60, 0.9, 7, 0.25, (_, z) => z > -5.5)) { double k = 0.012 + r.NextDouble() * 0.018; shell.Blob(new Point3D(x, k * 0.3, z), new Vector3D(k, k * 0.5, k * 0.8), 0.2, r.Next(99), 1, 0, 8, 5); }
        Add(s, shell, SetSurface.Plain, C("#EFE4D2"));
        var blade = new Mb(); for (int i = 0; i < 30; i++) { var one = new Mb(); Tufts(one, r, 6, 0, 0.35, 0.45, 0.6, 0.3); double x = (r.NextDouble() - 0.5) * 36, z = 6 + r.NextDouble() * 9; Shift(blade, one, x, H(x, z) * Step(14, 60, Math.Sqrt(x * x + z * z)), z); }
        Add(s, blade, SetSurface.Blade, C("#7E8F4E"), C("#C9C27E"), two: true, prop: true);
        s.Sky = new SetSky { Top = C("#2F7BC8"), Horizon = C("#D9ECF6"), Clouds = 0.45, Ridge = 5, RidgeColor = C("#86A5B4"), FogDistance = 260 };
    }

    private static void Shift(Mb into, Mb m, double x, double y, double z)
    {
        int o = into.M.Positions.Count;
        for (int i = 0; i < m.M.Positions.Count; i++) into.V(m.M.Positions[i] + new Vector3D(x, y, z), m.M.Normals[i], m.M.TextureCoordinates[i].X, m.M.TextureCoordinates[i].Y);
        foreach (int t in m.M.TriangleIndices) into.M.TriangleIndices.Add(t + o);
    }

    private static void Desert(SetScene3D s)
    {
        // Dünen: scharfer Kamm, eine Seite flach, eine steil
        double H(double x, double z)
        {
            double p = x * 0.35 + z + 9 * Noise3(x * 0.02, 0, z * 0.02), t = p / 34 - Math.Floor(p / 34);
            double ridge = t < 0.68 ? Math.Pow(t / 0.68, 1.6) : Math.Pow((1 - t) / 0.32, 1.2);
            return 5.2 * ridge * (0.65 + 0.5 * Noise3(x * 0.012, 5, z * 0.012));
        }
        Add(s, Terrain(H), SetSurface.Sand, C("#DDB273"), C("#C48F52"));
        var r = new Random(8); var rock = new Mb(); var spot = new Mb(); var cactus = new Mb();
        foreach (var (x, z) in Places(r, 26, 5, 42, 2.4)) { double k = 0.12 + Math.Pow(r.NextDouble(), 2) * 0.8, y = Ground(H, x, z); rock.Blob(new Point3D(x, y + k * 0.2, z), new Vector3D(k, k * 0.6, k * 0.85), 0.35, r.Next(999), 1, r.NextDouble()); spot.Disc(x, z, k * 1.8, y + 0.012); }
        foreach (var (x, z) in Places(r, 11, 8, 38, 6))
        {
            double h = 1.6 + r.NextDouble() * 1.9, w = 0.13 + h * 0.03, y = Ground(H, x, z);
            void Arm(params (Point3D, double)[] p) { cactus.Tube(p, 14); var e = p[^1]; cactus.Blob(e.Item1, new Vector3D(e.Item2, e.Item2, e.Item2), 0, 1, 1, 0, 14, 8); }
            Arm((new Point3D(x, y - 0.1, z), w * 0.9), (new Point3D(x, y + h * 0.5, z), w), (new Point3D(x, y + h, z), w * 0.85));
            foreach (int q in new[] { 1, -1 }) if (r.NextDouble() < 0.8) { double a = h * (0.35 + r.NextDouble() * 0.2), o = w + 0.28; Arm((new Point3D(x, y + a, z), w * 0.6), (new Point3D(x + q * o * 0.8, y + a + 0.03, z), w * 0.6), (new Point3D(x + q * o, y + a + 0.2, z), w * 0.62), (new Point3D(x + q * o, y + a + h * 0.3, z), w * 0.55)); }
            spot.Disc(x, z, h * 0.35, y + 0.012);
        }
        Add(s, spot, SetSurface.Sand, C("#DDB273"), C("#C48F52"), spot: true); Add(s, rock, SetSurface.Rock, C("#A67A54"), prop: true); Add(s, cactus, SetSurface.Fabric, C("#5E8450"), prop: true);
        var blade = new Mb(); foreach (var (x, z) in Places(r, 40, 3, 22, 1.2)) { var one = new Mb(); Tufts(one, r, 5, 0, 0.12, 0.22, 0.5, 0.4); Shift(blade, one, x, Ground(H, x, z), z); }
        Add(s, blade, SetSurface.Blade, C("#8F7B45"), C("#CDB777"), two: true);
        s.Sky = new SetSky { Top = C("#4B8FCF"), Horizon = C("#F2DDB8"), Clouds = 0.12, Ridge = 3, RidgeColor = C("#C08D67"), FogDistance = 190 };
    }

    private static void Snow(SetScene3D s)
    {
        double H(double x, double z) => 3.6 * Noise3(x * 0.02 + 9, 0, z * 0.02) + 0.8 * Noise3(x * 0.07, 2, z * 0.07);
        Add(s, Terrain(H), SetSurface.Snow, C("#EDF2F8"), C("#B4C8E2"));
        var r = new Random(21); var (bark, leaf, spot) = Plants();
        foreach (var (x, z) in Places(r, 46, 10, 75, 3.6)) Conifer(bark, leaf, spot, r, x, Ground(H, x, z), z, 4 + r.NextDouble() * 6);
        Add(s, spot, SetSurface.Snow, C("#EDF2F8"), C("#B4C8E2"), spot: true);
        Add(s, bark, SetSurface.Bark, C("#54443A"), prop: true); Add(s, leaf, SetSurface.SnowFoliage, C("#2F5145"), C("#4A6B58"), two: true, prop: true);
        var rock = new Mb(); foreach (var (x, z) in Places(r, 9, 7, 30, 4)) { double k = 0.3 + r.NextDouble() * 0.6; rock.Blob(new Point3D(x, Ground(H, x, z) + k * 0.1, z), new Vector3D(k, k * 0.6, k * 0.8), 0.3, r.Next(999), 1, 0); }
        Add(s, rock, SetSurface.SnowFoliage, C("#767B82"), C("#8A8F96"), prop: true);
        s.Sky = new SetSky { Top = C("#6E9CCB"), Horizon = C("#E6EEF6"), Clouds = 0.35, Ridge = 2, RidgeColor = C("#6F84A2"), FogDistance = 150 };
    }

    private static void Forest(SetScene3D s)
    {
        double H(double x, double z) => 1.6 * Noise3(x * 0.03 + 1, 0, z * 0.03);
        var a = C("#5C6A34"); var b = C("#7A5D3A");
        Add(s, Terrain(H), SetSurface.ForestFloor, a, b);
        var r = new Random(33); var (bark, leaf, spot) = Plants();
        // Lichtung um die Figur; vorne (Kamera) werden Bäume ohnehin ausgeblendet
        foreach (var (x, z) in Places(r, 70, 5.5, 34, 2.5)) { double y = Ground(H, x, z), h = 9 + r.NextDouble() * 5; if (r.NextDouble() < 0.3) Conifer(bark, leaf, spot, r, x, y, z, h); else Tree(bark, leaf, spot, r, x, y, z, h); }
        foreach (var (x, z) in Places(r, 40, 3.6, 26, 1.6)) { double k = 0.25 + r.NextDouble() * 0.5, y = Ground(H, x, z); for (int i = 0; i < 2; i++) leaf.Blob(new Point3D(x + i * k * 0.7, y + k * 0.45, z), new Vector3D(k, k * 0.75, k), 0.3, r.Next(999), 0.8, r.NextDouble(), 12, 8); }
        Add(s, spot, SetSurface.ForestFloor, a, b, spot: true); Add(s, bark, SetSurface.Bark, C("#5B4633"), prop: true); Add(s, leaf, SetSurface.Foliage, C("#3B6A2C"), C("#7E9C3C"), two: true, prop: true);
        var rock = new Mb(); foreach (var (x, z) in Places(r, 12, 2.6, 16, 1.6)) { double k = 0.15 + r.NextDouble() * 0.4; rock.Blob(new Point3D(x, Ground(H, x, z) + k * 0.15, z), new Vector3D(k, k * 0.6, k * 0.85), 0.32, r.Next(999), 1, 0.5); }
        Add(s, rock, SetSurface.Rock, C("#6F7065"), prop: true);
        var fern = new Mb(); Tufts(fern, r, 700, 0.8, 12, 0.17, 0, 0.6); Add(s, fern, SetSurface.Blade, C("#4F8236"), C("#9CB858"), two: true);
        s.Sky = new SetSky { Top = C("#8DB7CE"), Horizon = C("#DDE8C8"), Clouds = 0.3, Ridge = 4, RidgeColor = C("#6F8C5C"), FogDistance = 58 };
    }

    // ================================================================= Innenraum

    private static void Room(SetScene3D s, Color wall, string floorType, double width, double dist, bool furnished)
    {
        double W = width / 2, D = dist, H = 2.8, F = 4;
        Vector3D X = new(1, 0, 0), Y = new(0, 1, 0), Z = new(0, 0, 1);
        var (surf, fc, fc2) = floorType switch
        {
            "Tiles" => (SetSurface.Tiles, C("#D6D2CB"), C("#9F9A92")), "Concrete" => (SetSurface.Concrete, C("#A4A19C"), C("#8E8B86")),
            "Carpet" => (SetSurface.Carpet, C("#7D7168"), C("#6B6058")), _ => (SetSurface.Wood, C("#AD7E52"), C("#8A5F3A")),
        };
        Add(s, new Mb().Quad(new(-W, 0, F), new(W, 0, F), new(W, 0, -D), new(-W, 0, -D), Y), surf, fc, fc2);
        // Rückwand mit echter Fensteröffnung
        double ww = Math.Min(1.5, W - 0.4), wx = Math.Clamp(W * 0.48, 0.55 + ww / 2, W - 0.25 - ww / 2), x0 = wx - ww / 2, x1 = wx + ww / 2, y0 = 0.85, y1 = 2.3, dep = 0.16;
        Point3D P(double x, double y, double z) => new(x, y, z);
        var walls = new Mb();
        walls.Quad(P(-W, 0, -D), P(x0, 0, -D), P(x0, H, -D), P(-W, H, -D), Z).Quad(P(x1, 0, -D), P(W, 0, -D), P(W, H, -D), P(x1, H, -D), Z)
             .Quad(P(x0, 0, -D), P(x1, 0, -D), P(x1, y0, -D), P(x0, y0, -D), Z).Quad(P(x0, y1, -D), P(x1, y1, -D), P(x1, H, -D), P(x0, H, -D), Z);
        walls.Quad(P(-W, 0, F), P(-W, 0, -D), P(-W, H, -D), P(-W, H, F), X).Quad(P(W, 0, -D), P(W, 0, F), P(W, H, F), P(W, H, -D), -X).Quad(P(W, 0, F), P(-W, 0, F), P(-W, H, F), P(W, H, F), -Z);
        Add(s, walls, SetSurface.Plaster, wall);
        Add(s, new Mb().Quad(P(-W, H, -D), P(W, H, -D), P(W, H, F), P(-W, H, F), -Y), SetSurface.Plaster, C("#F1EFEA"));
        (Vector3D, double) backWall = (Z, -D), leftWall = (X, -W);
        var white = new Mb(); // Laibung, Rahmen, Fensterbank, Fuß- und Deckenleisten
        white.Quad(P(x0, y0, -D - dep), P(x0, y0, -D), P(x0, y1, -D), P(x0, y1, -D - dep), X).Quad(P(x1, y0, -D), P(x1, y0, -D - dep), P(x1, y1, -D - dep), P(x1, y1, -D), -X)
             .Quad(P(x0, y1, -D - dep), P(x0, y1, -D), P(x1, y1, -D), P(x1, y1, -D - dep), -Y);
        double fz = -D - dep + 0.03, t = 0.055;
        white.Box(P(wx, y0, fz), ww, t, 0.05).Box(P(wx, y1 - t, fz), ww, t, 0.05).Box(P(x0 + t / 2, y0, fz), t, y1 - y0, 0.05).Box(P(x1 - t / 2, y0, fz), t, y1 - y0, 0.05).Box(P(wx, y0, fz), t, y1 - y0, 0.05)
             .Box(P(wx, y0 + (y1 - y0) * 0.68, fz), ww, t * 0.7, 0.04).Box(P(wx, y0 - 0.04, -D - dep / 2 + 0.05), ww + 0.16, 0.04, dep + 0.14);
        foreach (var (h, y, d) in new[] { (0.09, 0.0, 0.016), (0.07, H - 0.07, 0.03) })
        {
            white.Box(P(0, y, -D + d / 2), 2 * W, h, d);
            white.Quad(P(-W + d, y, F), P(-W + d, y, -D), P(-W + d, y + h, -D), P(-W + d, y + h, F), X).Quad(P(W - d, y, -D), P(W - d, y, F), P(W - d, y + h, F), P(W - d, y + h, -D), -X);
        }
        Add(s, white, SetSurface.Plain, C("#F4F2EC"), wall: backWall);
        Add(s, new Mb().Quad(P(x0 - 1.5, y0 - 1, -D - 1.4), P(x1 + 1.5, y0 - 1, -D - 1.4), P(x1 + 1.5, y1 + 0.8, -D - 1.4), P(x0 - 1.5, y1 + 0.8, -D - 1.4), Z), SetSurface.WindowView, C("#9CC4E6"));
        if (s.Time == 0) s.Window = (x0, x1, y0, y1, -D);
        // Tür mit Füllungen, Rahmen und Klinke
        double dz = Math.Clamp(-D / 2, -D + 0.75, 1), dw = 0.88, dh = 2.03; var door = new Mb(); var trim = new Mb(); var metal = new Mb();
        trim.Box(P(-W + 0.02, 0, dz - dw / 2 - 0.05), 0.045, dh + 0.09, 0.1).Box(P(-W + 0.02, 0, dz + dw / 2 + 0.05), 0.045, dh + 0.09, 0.1).Box(P(-W + 0.02, dh, dz), 0.045, 0.09, dw);
        door.Box(P(-W + 0.008, 0, dz), 0.03, dh, dw);
        foreach (var (py, ph) in new[] { (0.22, 0.66), (1.05, 0.80) }) foreach (int q in new[] { -1, 1 }) door.Box(P(-W + 0.022, py, dz + q * 0.205), 0.018, ph, 0.29);
        metal.Tube(new[] { (P(-W + 0.03, 1.03, dz + 0.36), 0.011), (P(-W + 0.085, 1.03, dz + 0.36), 0.011), (P(-W + 0.09, 1.03, dz + 0.24), 0.010) }, 8, cap: true);
        if (furnished)
        {
            var wood = new Mb(); var dark = new Mb(); var cloth = new Mb(); var pot = new Mb(); var leaf = new Mb(); var shade = new Mb();
            // Vorhänge
            foreach (int q in new[] { -1, 1 })
            {
                double cx = q < 0 ? x0 - 0.02 : x1 + 0.02, cw = 0.42; int st = cloth.M.Positions.Count, n = 40;
                for (int i = 0; i <= n; i++) { double u = (double)i / n, f = Math.Sin(u * 8 * 2 * Math.PI) * 0.032, xx = cx + (u - 0.5) * cw; var nn = new Vector3D(-Math.Cos(u * 16 * Math.PI) * 1.4, 0, 1); nn.Normalize(); cloth.V(P(xx, 0.04, -D + 0.09 + f), nn, u, 0); cloth.V(P(xx, 2.46, -D + 0.09 + f * 0.7), nn, u, 1); }
                for (int i = 0; i < n; i++) { int a = st + 2 * i; cloth.T(a, a + 2, a + 1); cloth.T(a + 1, a + 2, a + 3); }
            }
            metal.Tube(new[] { (P(x0 - 0.35, 2.48, -D + 0.09), 0.012), (P(x1 + 0.35, 2.48, -D + 0.09), 0.012) }, 8);
            // Sideboard, Lampe, Bücher, Bild (nur wenn links genug Platz ist)
            double free = x0 - 0.35 - (-W + 0.15), bw = Math.Min(1.7, free - 0.2);
            if (bw > 0.8 && D > 1.3)
            {
                double bx = -W + 0.25 + bw / 2 + Math.Max(0, (free - bw) * 0.35), bz = -D + 0.24;
                wood.Box(P(bx, 0.14, bz), bw, 0.58, 0.42); foreach (int q in new[] { -1, 1 }) foreach (int k in new[] { -1, 1 }) dark.Box(P(bx + q * (bw / 2 - 0.08), 0, bz + k * 0.15), 0.04, 0.14, 0.04);
                for (int i = 0; i < 3; i++) { double px = bx + (i - 1) * bw / 3; wood.Box(P(px, 0.17, bz + 0.212), bw / 3 - 0.025, 0.52, 0.014); metal.Box(P(px, 0.60, bz + 0.225), 0.10, 0.012, 0.016); }
                pot.Tube(new[] { (P(bx - bw * 0.32, 0.72, bz), 0.075), (P(bx - bw * 0.32, 0.80, bz), 0.085), (P(bx - bw * 0.32, 0.90, bz), 0.035), (P(bx - bw * 0.32, 1.02, bz), 0.016) }, 16);
                shade.Tube(new[] { (P(bx - bw * 0.32, 1.00, bz), 0.15), (P(bx - bw * 0.32, 1.22, bz), 0.10) }, 24);
                double sx = bx + bw * 0.12; var cols = new[] { "#7A2E2A", "#2F4A66", "#C9A34A", "#4E6B4A", "#8A7866", "#30343C" };
                for (int i = 0; i < 6; i++) { double bwk = 0.028 + 0.012 * Hash(i, 3, 1), bh = 0.19 + 0.06 * Hash(i, 7, 2); Add(s, new Mb().Box(P(sx, 0.72, bz), bwk, bh, 0.15), SetSurface.Plain, C(cols[i]), prop: true); sx += bwk + 0.002; }
                double ph = 1.42, pw = Math.Min(0.95, bw * 0.62); dark.Box(P(bx, ph, -D + 0.015), pw + 0.06, 0.68, 0.03);
                Add(s, new Mb().Quad(P(bx - pw / 2, ph + 0.03, -D + 0.032), P(bx + pw / 2, ph + 0.03, -D + 0.032), P(bx + pw / 2, ph + 0.65, -D + 0.032), P(bx - pw / 2, ph + 0.65, -D + 0.032), Z), SetSurface.WindowView, C("#E9C9A0"), seed: 1);
            }
            // Zimmerpflanze in der rechten Ecke
            if (W > 1.9 && D > 1.5)
            {
                double px = W - 0.34, pz = -D + 0.42; pot.Tube(new[] { (P(px, 0, pz), 0.13), (P(px, 0.30, pz), 0.18), (P(px, 0.32, pz), 0.19), (P(px, 0.29, pz), 0.16) }, 20, cap: true);
                var r = new Random(4);
                for (int i = 0; i < 17; i++)
                {
                    double a = i * 2.4, l = 0.55 + r.NextDouble() * 0.45, tilt = 0.18 + 0.5 * r.NextDouble(); var o = P(px, 0.30, pz); var dir = new Vector3D(Math.Sin(a) * tilt, 1, Math.Cos(a) * tilt); var side = new Vector3D(Math.Cos(a), 0, -Math.Sin(a));
                    int st = leaf.M.Positions.Count;
                    for (int k = 0; k <= 8; k++) { double u = k / 8.0, w = 0.055 * Math.Sin(Math.PI * Math.Pow(u, 0.8)) + 0.004; var c = o + dir * (l * u) + new Vector3D(Math.Sin(a), 0, Math.Cos(a)) * (l * 0.35 * u * u) - new Vector3D(0, l * 0.28 * u * u, 0); c.X = Math.Min(c.X, W - 0.04); c.Z = Math.Max(c.Z, -D + 0.04); var nn = new Vector3D(Math.Sin(a), 0.8, Math.Cos(a)); nn.Normalize(); leaf.V(c - side * w, nn, 0.7 + 0.4 * u, 0.2); leaf.V(c + side * w, nn, 0.9 + 0.3 * u, 0.2); }
                    for (int k = 0; k < 8; k++) { int q = st + 2 * k; leaf.T(q, q + 1, q + 2); leaf.T(q + 1, q + 3, q + 2); }
                }
            }
            // Teppich unter der Figur
            double rw = Math.Min(2.6, 2 * W - 0.8), rd = Math.Min(1.9, D * 1.1);
            Add(s, new Mb().Quad(P(-rw / 2, 0.004, rd / 2), P(rw / 2, 0.004, rd / 2), P(rw / 2, 0.004, -rd / 2), P(-rw / 2, 0.004, -rd / 2), Y), SetSurface.Carpet, C("#8C4A44"), C("#D8C3A0"), seed: 1);
            Add(s, wood, SetSurface.Bark, C("#A77B52"), prop: true, seed: 1, wall: backWall); Add(s, dark, SetSurface.Plain, C("#3B3029"), prop: true); Add(s, cloth, SetSurface.Fabric, C("#D9CDB8"), two: true, prop: true, wall: backWall); Add(s, pot, SetSurface.Plain, C("#B9A48C"), prop: true);
            Add(s, leaf, SetSurface.Plain, C("#4E7F45"), two: true, prop: true); Add(s, shade, s.Time == 0 ? SetSurface.Plain : SetSurface.Glow, C("#F3E3BE"), two: true, prop: true);
        }
        Add(s, trim, SetSurface.Plain, C("#EDEAE3"), wall: leftWall); Add(s, door, SetSurface.Bark, C("#9A7450"), seed: 1, wall: leftWall); Add(s, metal, SetSurface.Plain, C("#A9A6A0"));
    }

    // ================================================================= Straße

    private static void Street(SetScene3D s)
    {
        const double X = 60, near = 8, curb1 = -1.6, curb2 = -8.6, back = -11.6, road = -0.13, front = 13;
        Vector3D Y = new(0, 1, 0), Z = new(0, 0, 1); Point3D P(double x, double y, double z) => new(x, y, z);
        var pave = new Mb().Quad(P(-X, 0, front), P(X, 0, front), P(X, 0, curb1 - 0.0 + 0.16), P(-X, 0, curb1 + 0.16), Y).Quad(P(-X, 0, curb2 - 0.16), P(X, 0, curb2 - 0.16), P(X, 0, back), P(-X, 0, back), Y);
        Add(s, pave, SetSurface.Paving, C("#B9B5AC"), C("#8F8B82"));
        var curb = new Mb().Quad(P(-X, 0.001, curb1 + 0.16), P(X, 0.001, curb1 + 0.16), P(X, 0.001, curb1), P(-X, 0.001, curb1), Y).Quad(P(-X, road, curb1), P(X, road, curb1), P(X, 0.001, curb1), P(-X, 0.001, curb1), -Z)
            .Quad(P(-X, 0.001, curb2), P(X, 0.001, curb2), P(X, 0.001, curb2 - 0.16), P(-X, 0.001, curb2 - 0.16), Y).Quad(P(-X, road, curb2), P(X, road, curb2), P(X, 0.001, curb2), P(-X, 0.001, curb2), Z);
        Add(s, curb, SetSurface.Concrete, C("#B3AFA6"), C("#97938A"));
        Add(s, new Mb().Quad(P(-X, road, curb1), P(X, road, curb1), P(X, road, curb2), P(-X, road, curb2), Y), SetSurface.Asphalt, C("#56585C"), C("#6A6C70"));
        var line = new Mb(); double zc = (curb1 + curb2) / 2;
        for (double x = -X; x < X; x += 6) if (x + 3 < 3.2 || x > 7.4) line.Quad(P(x, road + 0.004, zc + 0.06), P(x + 3, road + 0.004, zc + 0.06), P(x + 3, road + 0.004, zc - 0.06), P(x, road + 0.004, zc - 0.06), Y);
        for (double z = curb1 - 0.45; z > curb2 + 0.5; z -= 0.95) line.Quad(P(3.6, road + 0.004, z), P(6.8, road + 0.004, z), P(6.8, road + 0.004, z - 0.5), P(3.6, road + 0.004, z - 0.5), Y);
        Add(s, line, SetSurface.Concrete, C("#E4E3DC"), C("#C9C8C0"));

        double[] widths = { 8, 7, 9, 6, 8, 10, 7, 9, 8, 7, 9 }, heights = { 12.6, 16, 9.8, 16, 12.6, 9.8, 16, 12.6, 16, 12.6, 16 };
        string[] colors = { "#C9B79C", "#B8C2C8", "#D8BFA0", "#B2624A", "#CBA88E", "#BFC8B8", "#D9CDB8", "#9C5A48", "#C4B9A6" };
        string[] awn = { "#A8433B", "#2F5D7C", "#3E6B4B", "#C08A3A" };
        var trim = new Mb(); var awnings = awn.Select(_ => new Mb()).ToArray(); double xs = -X;
        for (int i = 0; xs < X; i++)
        {
            double w = widths[i % widths.Length];
            for (int side = 0; side < 2; side++)
            {
                int k = side == 0 ? i : i + 4; double h = heights[k % heights.Length], z = side == 0 ? back : front, q = side == 0 ? 1 : -1; var c = C(colors[(side == 0 ? i : i + 3) % colors.Length]);
                Add(s, new Mb().Quad(P(xs, 0, z), P(xs + w, 0, z), P(xs + w, h, z), P(xs, h, z), Z * q, new Point(0, 0), new Point(w, h)), SetSurface.Facade, c, Shade(c, 0.72), seed: k * 7 + side * 3 + 1);
                trim.Box(P(xs + w / 2, h - 0.12, z + q * 0.14), w - 0.02, 0.34, 0.3); trim.Box(P(xs + w / 2, 3.32, z + q * 0.06), w - 0.02, 0.18, 0.14);
                // Markise über jedem zweiten Laden
                if (k % 2 == 0)
                {
                    double a = xs + 0.5, b = xs + w - 0.5; var m = awnings[k / 2 % awn.Length]; var n = new Vector3D(0, 0.8, q * 0.6);
                    m.Quad(P(a, 3.05, z + q * 0.05), P(b, 3.05, z + q * 0.05), P(b, 2.5, z + q * 1.1), P(a, 2.5, z + q * 1.1), n, new Point(0, 0), new Point((b - a) / 0.6, 1));
                    m.Quad(P(a, 2.5, z + q * 1.1), P(b, 2.5, z + q * 1.1), P(b, 2.3, z + q * 1.1), P(a, 2.3, z + q * 1.1), Z * q, new Point(0, 0), new Point((b - a) / 0.6, 1));
                }
            }
            xs += w;
        }
        Add(s, trim, SetSurface.Concrete, C("#D5CFC3"), C("#BDB7AB"));
        for (int i = 0; i < awn.Length; i++) Add(s, awnings[i], SetSurface.Fabric, C(awn[i]), C("#F0EBDF"), two: true, prop: true, seed: 1);

        // Straßenbäume, Laternen, Bank, Papierkorb
        var r = new Random(3); var (bark, leaf, spot) = Plants(); var metal = new Mb(); var glow = new Mb(); var wood = new Mb();
        for (double x = -44; x <= 44; x += 11) { Tree(bark, leaf, spot, r, x + 2.5, 0, curb2 - 0.95, 5.2 + r.NextDouble()); if (Math.Abs(x) > 5) Tree(bark, leaf, spot, r, x - 2, 0, 9.6, 5.4 + r.NextDouble()); }
        for (double x = -40; x <= 40; x += 16)
            foreach (var (lx, lz, d) in new[] { (x - 3, curb2 - 0.55, 1.0), (x + 4.5, curb1 + 0.55, -1.0) })
            {
                metal.Tube(new[] { (P(lx, 0, lz), 0.09), (P(lx, 0.5, lz), 0.07), (P(lx, 0.55, lz), 0.045), (P(lx, 4.3, lz), 0.035), (P(lx, 4.7, lz + d * 0.25), 0.03), (P(lx, 4.8, lz + d * 0.8), 0.03) }, 10);
                metal.Box(P(lx, 4.74, lz + d * 1.0), 0.2, 0.09, 0.5); glow.Box(P(lx, 4.70, lz + d * 1.0), 0.15, 0.04, 0.42);
            }
        for (int i = 0; i < 4; i++) wood.Box(P(-6.2, 0.43, back + 0.75 + i * 0.12), 1.6, 0.035, 0.09); for (int i = 0; i < 3; i++) wood.Box(P(-6.2, 0.58 + i * 0.12, back + 0.62), 1.6, 0.09, 0.03);
        foreach (int q in new[] { -1, 1 }) { metal.Box(P(-6.2 + q * 0.65, 0, back + 0.9), 0.05, 0.43, 0.42); metal.Box(P(-6.2 + q * 0.65, 0.43, back + 0.6), 0.05, 0.5, 0.03); }
        Add(s, spot, SetSurface.Paving, C("#B9B5AC"), C("#8F8B82"), spot: true); Add(s, bark, SetSurface.Bark, C("#66503C"), prop: true); Add(s, leaf, SetSurface.Foliage, C("#4F7F3A"), C("#8DAA4C"), two: true, prop: true);
        Add(s, metal, SetSurface.Plain, C("#3A4046"), prop: true); Add(s, glow, s.Time == 0 ? SetSurface.Plain : SetSurface.Glow, C("#FFE9BC"), prop: true); Add(s, wood, SetSurface.Bark, C("#8A6240"), prop: true, seed: 1);
        s.Sky = new SetSky { Top = C("#4F8ACA"), Horizon = C("#DCE7F0"), Clouds = 0.5, Ridge = 0, RidgeColor = C("#9AA8B4"), FogDistance = 150 };
    }
}
