using PoseStudio.Geometry;

namespace PoseStudio.Rendering;

/// <summary>Bild für Kulissen-Oberflächen (RGBA, Zeile 0 = oben bzw. Texturkoordinate v = 0).</summary>
public sealed class SetTexture
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required byte[] Rgba { get; init; }
    /// <summary>Kachelmuster (wiederholen) statt Verlauf (Rand festhalten).</summary>
    public bool Repeat { get; init; }
}

/// <summary>Oberfläche einer Kulisse: Farbe oder Bild (Muster/Verlauf); wird wie im Windows-Programm diffus beleuchtet
/// und leuchtet mit 22 % ihrer Farbe selbst (ersetzt fehlendes Streulicht).</summary>
public sealed class SetMaterial
{
    public Color Color { get; init; } = Colors.White;
    public SetTexture? Texture { get; init; }
    /// <summary>Wiederholungen des Musters über die Fläche (u, v).</summary>
    public double RepeatU { get; init; } = 1;
    public double RepeatV { get; init; } = 1;
}

public sealed record SetPart(MeshGeometry3D Mesh, SetMaterial Material);

/// <summary>Fertige Kulisse für einen Renderer.</summary>
public sealed class SetScene3D
{
    public List<SetPart> Parts { get; } = new();
    /// <summary>Himmel als Verlauf hinter der Szene (oben → Horizont).</summary>
    public (Color Top, Color Horizon)? Sky { get; set; }
    /// <summary>Einfarbiger Hintergrund hinter der Kulisse (z. B. Studio).</summary>
    public Color? Backdrop { get; set; }
}

/// <summary>Baut die 3D-Kulissen plattformunabhängig (gleiche Maße und Farben wie der WPF-SetBuilder).
/// Die Figur steht im Ursprung und schaut nach +Z. Wände sind einseitig (Puppenhaus-Prinzip).</summary>
public static class SetGeometry
{
    private static string? _cacheKey;
    private static SetScene3D? _cache;
    private static readonly object Lock = new();

    public static SetScene3D Get(SetSettings s)
    {
        lock (Lock)
        {
            if (_cache != null && _cacheKey == s.CacheKey) return _cache;
            _cache = Build(s);
            _cacheKey = s.CacheKey;
            return _cache;
        }
    }

    /// <summary>Höhe des Horizonts als Anteil der Bildhöhe von oben (0 = oben, 1 = unten).</summary>
    public static double HorizonFraction(OrbitCamera cam)
    {
        double vf = cam.VerticalFov * Math.PI / 180;
        return 0.5 - Math.Tan(cam.Pitch * Math.PI / 180) / (2 * Math.Tan(vf / 2));
    }

    private static Color C(string hex) => Color.Parse(hex, Color.FromRgb(0xD9, 0xD5, 0xCE));
    private static Color Shade(Color c, double f) =>
        Color.FromRgb((byte)Math.Clamp(c.R * f, 0, 255), (byte)Math.Clamp(c.G * f, 0, 255), (byte)Math.Clamp(c.B * f, 0, 255));

    public static SetScene3D Build(SetSettings s)
    {
        var scene = new SetScene3D();

        var main = C(s.Color);
        switch (s.Type)
        {
            case SetType.Studio: Studio(scene, main, s.WallDistance); break;
            case SetType.Meadow: Landscape(scene, C("#5E8C3E"), C("#7FA25A"), C("#B9CDB0"), C("#3F7CC4"), C("#CFE2F2"), null); break;
            case SetType.Beach: Landscape(scene, C("#E2CFA4"), C("#D8C59A"), C("#CFE0E8"), C("#3A84CC"), C("#D6EAF5"), C("#3C82A6")); break;
            case SetType.Desert: Landscape(scene, C("#D8B276"), C("#E0BE88"), C("#EBD9B8"), C("#5D97CF"), C("#F0E2C6"), null); break;
            case SetType.Snow: Landscape(scene, C("#F2F5F8"), C("#E6ECF2"), C("#DDE5EE"), C("#8AA6C2"), C("#E9EEF4"), null); break;
            case SetType.Room: Room(scene, main, s.Floor, s.RoomWidth, s.WallDistance); break;
            case SetType.Street: Street(scene); break;
        }
        return scene;
    }

    // ================================================================= Grundbausteine

    /// <summary>Viereck a-b-c-d, Vorderseite zeigt in Richtung n. Textur: (0,0) bei a, (1,0) bei b, (1,1) bei c.</summary>
    private static void Quad(SetScene3D s, Point3D a, Point3D b, Point3D c, Point3D d, Vector3D n, SetMaterial m)
    {
        var mesh = new MeshGeometry3D();
        foreach (var p in new[] { a, b, c, d }) { mesh.Positions.Add(p); mesh.Normals.Add(n); }
        mesh.TextureCoordinates.Add(new Point(0, 0));
        mesh.TextureCoordinates.Add(new Point(1, 0));
        mesh.TextureCoordinates.Add(new Point(1, 1));
        mesh.TextureCoordinates.Add(new Point(0, 1));
        bool flip = Vector3D.DotProduct(Vector3D.CrossProduct(b - a, c - a), n) < 0;
        foreach (var i in flip ? new[] { 0, 2, 1, 0, 3, 2 } : new[] { 0, 1, 2, 0, 2, 3 }) mesh.TriangleIndices.Add(i);
        s.Parts.Add(new SetPart(mesh, m));
    }

    private static SetMaterial Solid(Color c) => new() { Color = c };

    // ---- Bilder erzeugen

    /// <summary>Zeichenfläche für Kachelmuster: Rechtecke in Metern.</summary>
    private sealed class Canvas
    {
        public readonly int W, H; public readonly double Ppm; public readonly byte[] Px;
        public Canvas(double wm, double hm, int maxPx = 512)
        {
            Ppm = maxPx / Math.Max(wm, hm);
            W = Math.Max(1, (int)Math.Round(wm * Ppm)); H = Math.Max(1, (int)Math.Round(hm * Ppm));
            Px = new byte[W * H * 4];
        }
        /// <summary>Rechteck mit Kantenglättung (Deckung je Pixel aus der Überlappung).</summary>
        public Canvas Rect(Color c, double x, double y, double w, double h)
        {
            double x0 = x * Ppm, y0 = y * Ppm, x1 = (x + w) * Ppm, y1 = (y + h) * Ppm;
            for (int py = Math.Max(0, (int)y0); py < Math.Min(H, (int)Math.Ceiling(y1)); py++)
            {
                double cy = Math.Min(py + 1, y1) - Math.Max(py, y0);
                for (int px = Math.Max(0, (int)x0); px < Math.Min(W, (int)Math.Ceiling(x1)); px++)
                {
                    double a = Math.Clamp(cy * (Math.Min(px + 1, x1) - Math.Max(px, x0)), 0, 1);
                    int i = (py * W + px) * 4;
                    Px[i] = (byte)(Px[i] * (1 - a) + c.R * a); Px[i + 1] = (byte)(Px[i + 1] * (1 - a) + c.G * a);
                    Px[i + 2] = (byte)(Px[i + 2] * (1 - a) + c.B * a); Px[i + 3] = 255;
                }
            }
            return this;
        }
        public SetTexture Texture() => new() { Width = W, Height = H, Rgba = Px, Repeat = true };
    }

    /// <summary>Kachelmuster über eine Fläche von w × h Metern.</summary>
    private static SetMaterial Tiled(Canvas tile, double tileW, double tileH, double w, double h) =>
        new() { Texture = tile.Texture(), RepeatU = w / tileW, RepeatV = h / tileH };

    private static Canvas Grid(Color fill, Color line, double size, double lineW) =>
        new Canvas(size, size).Rect(line, 0, 0, size, size).Rect(fill, lineW / 2, lineW / 2, size - lineW, size - lineW);

    private static Canvas Planks()
    {
        var g = new Canvas(1.2, 0.8);
        var colors = new[] { C("#A87A4F"), C("#9C6F46"), C("#B08356"), C("#A27449") };
        var seam = C("#6E4C2E");
        double[] offsets = { 0.0, 0.45, 0.85, 0.25 };
        for (int r = 0; r < 4; r++)
        {
            g.Rect(colors[r], 0, r * 0.2, 1.2, 0.2);
            g.Rect(seam, 0, r * 0.2 + 0.196, 1.2, 0.004);
            g.Rect(seam, offsets[r], r * 0.2, 0.006, 0.2);
        }
        return g;
    }

    private static Color Lerp((double Pos, Color C)[] stops, double t)
    {
        if (t <= stops[0].Pos) return stops[0].C;
        for (int i = 1; i < stops.Length; i++)
            if (t <= stops[i].Pos)
            {
                var (p0, c0) = stops[i - 1]; var (p1, c1) = stops[i];
                double f = p1 > p0 ? (t - p0) / (p1 - p0) : 1;
                return Color.FromRgb((byte)(c0.R + (c1.R - c0.R) * f), (byte)(c0.G + (c1.G - c0.G) * f), (byte)(c0.B + (c1.B - c0.B) * f));
            }
        return stops[^1].C;
    }

    /// <summary>Verlauf entlang v (oben → unten), wie ein senkrechter linearer Verlauf.</summary>
    private static SetMaterial LinearV(params (double, Color)[] stops)
    {
        const int n = 256;
        var px = new byte[n * 4];
        for (int y = 0; y < n; y++)
        {
            var c = Lerp(stops, (y + 0.5) / n);
            px[y * 4] = c.R; px[y * 4 + 1] = c.G; px[y * 4 + 2] = c.B; px[y * 4 + 3] = 255;
        }
        return new SetMaterial { Texture = new SetTexture { Width = 1, Height = n, Rgba = px } };
    }

    /// <summary>Kreisverlauf um die Flächenmitte (Radius = halbe Fläche).</summary>
    private static SetMaterial Radial(params (double, Color)[] stops)
    {
        const int n = 512;
        var px = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                double dx = (x + 0.5) / n - 0.5, dy = (y + 0.5) / n - 0.5;
                var c = Lerp(stops, Math.Sqrt(dx * dx + dy * dy) / 0.5);
                int i = (y * n + x) * 4;
                px[i] = c.R; px[i + 1] = c.G; px[i + 2] = c.B; px[i + 3] = 255;
            }
        return new SetMaterial { Texture = new SetTexture { Width = n, Height = n, Rgba = px } };
    }

    // ================================================================= Studio (Hohlkehle)

    private static void Studio(SetScene3D scene, Color color, double dist)
    {
        double D = dist, R = Math.Min(1.2, D * 0.6), W = 12, H = 8, front = 15;
        var prof = new List<(double z, double y, double nz, double ny)> { (front, 0, 0, 1), (-D + R, 0, 0, 1) };
        for (int i = 1; i <= 14; i++)
        {
            double th = Math.PI / 2 * i / 14;
            prof.Add((-D + R - Math.Sin(th) * R, R - Math.Cos(th) * R, Math.Sin(th), Math.Cos(th)));
        }
        prof.Add((-D, H, 1, 0));

        var mesh = new MeshGeometry3D();
        foreach (var (z, y, nz, ny) in prof)
        {
            mesh.Positions.Add(new Point3D(-W, y, z)); mesh.Normals.Add(new Vector3D(0, ny, nz));
            mesh.Positions.Add(new Point3D(W, y, z)); mesh.Normals.Add(new Vector3D(0, ny, nz));
        }
        for (int i = 0; i < prof.Count - 1; i++)
        {
            int a = i * 2, b = a + 1, c = a + 3, d = a + 2;
            var n = new Vector3D(0, prof[i].ny, prof[i].nz);
            var pa = mesh.Positions[a]; var pb = mesh.Positions[b]; var pc = mesh.Positions[c];
            bool flip = Vector3D.DotProduct(Vector3D.CrossProduct(pb - pa, pc - pa), n) < 0;
            foreach (var k in flip ? new[] { a, c, b, a, d, c } : new[] { a, b, c, a, c, d }) mesh.TriangleIndices.Add(k);
        }
        scene.Parts.Add(new SetPart(mesh, Solid(color)));
        scene.Backdrop = color;
    }

    // ================================================================= Landschaft mit Horizont

    private static void Landscape(SetScene3D scene, Color near, Color far, Color haze, Color skyTop, Color skyHorizon, Color? water)
    {
        const double S = 300;
        Quad(scene, new Point3D(-S, 0, S), new Point3D(S, 0, S), new Point3D(S, 0, -S), new Point3D(-S, 0, -S), new Vector3D(0, 1, 0),
            Radial((0, near), (0.12, far), (0.55, haze), (1, haze)));
        if (water is { } wc)
        {
            Quad(scene, new Point3D(-S, 0.002, -7), new Point3D(S, 0.002, -7), new Point3D(S, 0.002, -S), new Point3D(-S, 0.002, -7 - (S - 7)), new Vector3D(0, 1, 0),
                LinearV((0, Shade(wc, 1.1)), (0.15, wc), (0.8, Shade(haze, 0.95))));
            Quad(scene, new Point3D(-S, 0.001, -5.5), new Point3D(S, 0.001, -5.5), new Point3D(S, 0.001, -7), new Point3D(-S, 0.001, -7), new Vector3D(0, 1, 0),
                Solid(Shade(near, 0.82)));
        }
        scene.Sky = (skyTop, skyHorizon);
    }

    // ================================================================= Innenraum

    private static void Room(SetScene3D scene, Color wall, string floorType, double width, double dist)
    {
        double W = width / 2, D = dist, H = 2.8, front = 4;
        double fw = 2 * W, fd = front + D;

        var floor = floorType switch
        {
            "Tiles" => Tiled(Grid(C("#D9D6D0"), C("#A9A59E"), 0.6, 0.012), 0.6, 0.6, fw, fd),
            "Concrete" => Solid(C("#A4A19C")),
            "Carpet" => Solid(C("#7D7168")),
            _ => Tiled(Planks(), 1.2, 0.8, fw, fd),
        };
        Quad(scene, new Point3D(-W, 0, front), new Point3D(W, 0, front), new Point3D(W, 0, -D), new Point3D(-W, 0, -D), new Vector3D(0, 1, 0), floor);

        var wallM = Solid(wall);
        var sideM = Solid(Shade(wall, 0.96));
        Quad(scene, new Point3D(-W, 0, -D), new Point3D(W, 0, -D), new Point3D(W, H, -D), new Point3D(-W, H, -D), new Vector3D(0, 0, 1), wallM);
        Quad(scene, new Point3D(-W, 0, front), new Point3D(-W, 0, -D), new Point3D(-W, H, -D), new Point3D(-W, H, front), new Vector3D(1, 0, 0), sideM);
        Quad(scene, new Point3D(W, 0, -D), new Point3D(W, 0, front), new Point3D(W, H, front), new Point3D(W, H, -D), new Vector3D(-1, 0, 0), sideM);

        var board = Solid(Shade(wall, 0.78));
        const double bh = 0.08, e = 0.006;
        Quad(scene, new Point3D(-W, 0, -D + e), new Point3D(W, 0, -D + e), new Point3D(W, bh, -D + e), new Point3D(-W, bh, -D + e), new Vector3D(0, 0, 1), board);
        Quad(scene, new Point3D(-W + e, 0, front), new Point3D(-W + e, 0, -D), new Point3D(-W + e, bh, -D), new Point3D(-W + e, bh, front), new Vector3D(1, 0, 0), board);
        Quad(scene, new Point3D(W - e, 0, -D), new Point3D(W - e, 0, front), new Point3D(W - e, bh, front), new Point3D(W - e, bh, -D), new Vector3D(-1, 0, 0), board);

        double wx = Math.Min(W - 1.0, Math.Max(0.8, W * 0.45)), ww = Math.Min(1.4, W - 0.3), y0 = 0.9, y1 = 2.3, z = -D + 0.008;
        // Glas wie im WPF-Verlauf: am unteren Rand (v = 0, Kante a-b) hell, oben blau
        Quad(scene, new Point3D(wx - ww / 2, y0, z), new Point3D(wx + ww / 2, y0, z), new Point3D(wx + ww / 2, y1, z), new Point3D(wx - ww / 2, y1, z), new Vector3D(0, 0, 1),
            LinearV((0, C("#E8F2FA")), (1, C("#9CC4E6"))));
        var frame = Solid(C("#F5F4F0"));
        double f = 0.06, z2 = z + 0.004;
        void Bar(double x0, double yb0, double x1, double yb1) =>
            Quad(scene, new Point3D(x0, yb0, z2), new Point3D(x1, yb0, z2), new Point3D(x1, yb1, z2), new Point3D(x0, yb1, z2), new Vector3D(0, 0, 1), frame);
        Bar(wx - ww / 2 - f, y0 - f, wx + ww / 2 + f, y0);
        Bar(wx - ww / 2 - f, y1, wx + ww / 2 + f, y1 + f);
        Bar(wx - ww / 2 - f, y0, wx - ww / 2, y1);
        Bar(wx + ww / 2, y0, wx + ww / 2 + f, y1);
        Bar(wx - f / 2, y0, wx + f / 2, y1);
        Bar(wx - ww / 2, (y0 + y1) / 2 - f / 2, wx + ww / 2, (y0 + y1) / 2 + f / 2);

        if (D + front > 2)
        {
            double dz = -D / 2, dw = 0.9, dh = 2.05, x = -W + 0.008;
            Quad(scene, new Point3D(x, 0, dz + dw / 2 + 0.07), new Point3D(x, 0, dz - dw / 2 - 0.07), new Point3D(x, dh + 0.07, dz - dw / 2 - 0.07), new Point3D(x, dh + 0.07, dz + dw / 2 + 0.07), new Vector3D(1, 0, 0), Solid(Shade(wall, 0.85)));
            Quad(scene, new Point3D(x + 0.004, 0, dz + dw / 2), new Point3D(x + 0.004, 0, dz - dw / 2), new Point3D(x + 0.004, dh, dz - dw / 2), new Point3D(x + 0.004, dh, dz + dw / 2), new Vector3D(1, 0, 0), Solid(C("#8A6A4A")));
        }
    }

    // ================================================================= Straße

    private static void Street(SetScene3D scene)
    {
        const double X = 45, near = 8, curb1 = -1.6, curb2 = -8.6, back = -11.6, road = -0.13, front = 13;
        SetMaterial Paving(double depth) => Tiled(Grid(C("#BDBAB3"), C("#9C998F"), 0.5, 0.012), 0.5, 0.5, 2 * X, depth);

        Quad(scene, new Point3D(-X, 0, near), new Point3D(X, 0, near), new Point3D(X, 0, curb1), new Point3D(-X, 0, curb1), new Vector3D(0, 1, 0), Paving(near - curb1));
        var curb = Solid(C("#A6A39C"));
        Quad(scene, new Point3D(-X, road, curb1), new Point3D(X, road, curb1), new Point3D(X, 0, curb1), new Point3D(-X, 0, curb1), new Vector3D(0, 0, -1), curb);
        Quad(scene, new Point3D(-X, road, curb1), new Point3D(X, road, curb1), new Point3D(X, road, curb2), new Point3D(-X, road, curb2), new Vector3D(0, 1, 0), Solid(C("#4C4E52")));
        var white = Solid(C("#E8E8E2"));
        double zc = (curb1 + curb2) / 2;
        for (double x = -X; x < X; x += 6)
            Quad(scene, new Point3D(x, road + 0.004, zc + 0.06), new Point3D(x + 3, road + 0.004, zc + 0.06), new Point3D(x + 3, road + 0.004, zc - 0.06), new Point3D(x, road + 0.004, zc - 0.06), new Vector3D(0, 1, 0), white);
        Quad(scene, new Point3D(-X, 0, curb2), new Point3D(X, 0, curb2), new Point3D(X, 0, back), new Point3D(-X, 0, back), new Vector3D(0, 1, 0), Paving(curb2 - back));
        Quad(scene, new Point3D(-X, road, curb2), new Point3D(X, road, curb2), new Point3D(X, 0, curb2), new Point3D(-X, 0, curb2), new Vector3D(0, 0, 1), curb);
        Quad(scene, new Point3D(-X, 0, front), new Point3D(X, 0, front), new Point3D(X, 0, near), new Point3D(-X, 0, near), new Vector3D(0, 1, 0), Paving(front - near));

        double[] widths = { 8, 7, 9, 6, 8, 10, 7, 9, 8, 7, 9 };
        double[] heights = { 12, 16, 10, 18, 13, 9.5, 15, 11, 14, 12, 16 };
        string[] colors = { "#C9B79C", "#B8C2C8", "#D6C2A8", "#A8A39A", "#C8A890", "#BFC8B8", "#D2C7B6", "#B3A99B" };
        var textures = new Dictionary<(string, bool), Canvas>();
        Canvas Facade(Color wallC, bool sill)
        {
            var key = (wallC.ToString(), sill);
            if (textures.TryGetValue(key, out var t)) return t;
            var c = new Canvas(3, 3.2, 256).Rect(wallC, 0, 0, 3, 3.2).Rect(Shade(wallC, 1.12), 0.75, 0.8, 1.5, 1.8).Rect(C("#5E7487"), 0.85, 0.9, 1.3, 1.6);
            if (sill) c.Rect(Shade(wallC, 0.85), 0.7, 2.6, 1.6, 0.12);
            return textures[key] = c;
        }
        double xs = -X;
        for (int i = 0; xs < X; i++)
        {
            double w = widths[i % widths.Length], h = heights[i % heights.Length];
            var wallC = C(colors[i % colors.Length]);
            Quad(scene, new Point3D(xs, h, back), new Point3D(xs + w, h, back), new Point3D(xs + w, 0, back), new Point3D(xs, 0, back), new Vector3D(0, 0, 1), Tiled(Facade(wallC, true), 3, 3.2, w, h));
            Quad(scene, new Point3D(xs, 0, back + 0.01), new Point3D(xs + w, 0, back + 0.01), new Point3D(xs + w, 0.6, back + 0.01), new Point3D(xs, 0.6, back + 0.01), new Vector3D(0, 0, 1), Solid(Shade(wallC, 0.7)));
            var wallC2 = C(colors[(i + 3) % colors.Length]);
            double h2 = heights[(i + 4) % heights.Length];
            Quad(scene, new Point3D(xs + w, h2, front), new Point3D(xs, h2, front), new Point3D(xs, 0, front), new Point3D(xs + w, 0, front), new Vector3D(0, 0, -1), Tiled(Facade(wallC2, false), 3, 3.2, w, h2));
            xs += w;
        }
        scene.Sky = (C("#5B8FCB"), C("#DCE7F0"));
    }
}
