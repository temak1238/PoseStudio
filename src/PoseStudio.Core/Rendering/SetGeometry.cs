using PoseStudio.Geometry;

namespace PoseStudio.Rendering;

/// <summary>Oberflächenart einer Kulisse; das Muster rechnet der Shader (SetFs, gleiche Nummern).</summary>
public enum SetSurface
{
    Plain = 0, Grass = 1, Sand = 2, Beach = 3, Snow = 4, Wood = 5, Tiles = 6, Concrete = 7, Carpet = 8, Plaster = 9, Studio = 10,
    Foliage = 11, Bark = 12, Rock = 13, Facade = 14, Asphalt = 15, Paving = 16, WindowView = 17, Glow = 18, Fabric = 19,
    ForestFloor = 20, SnowFoliage = 21, Blade = 22
}

/// <summary>Material einer Kulissen-Oberfläche.</summary>
public sealed class SetMaterial
{
    public SetSurface Surface { get; init; }
    public Color Color { get; init; } = Colors.White;
    public Color Color2 { get; init; } = Colors.White;
    /// <summary>Beidseitig zeichnen (Blätter, Halme, Stoff).</summary>
    public bool TwoSided { get; init; }
    /// <summary>Gegenstand: wird ausgeblendet, wenn er zwischen Kamera und Figur steht.</summary>
    public bool Prop { get; init; }
    /// <summary>Wand, an der das Teil hängt (Normale zum Raum, Abstand): unsichtbar, wenn die Kamera dahinter steht.</summary>
    public (Vector3D N, double D)? Wall { get; init; }
    /// <summary>Dunkler Fleck unter Bäumen und Gegenständen (Texturkoordinate = Abstand von der Mitte).</summary>
    public bool Spot { get; init; }
    /// <summary>Zufallswert für Varianten (Fassaden).</summary>
    public double Seed { get; init; }
}

public sealed record SetPart(MeshGeometry3D Mesh, SetMaterial Material);

/// <summary>Himmel, Ferne und Lichtstimmung.</summary>
public sealed class SetSky
{
    public Color Top { get; init; }
    public Color Horizon { get; init; }
    /// <summary>Bewölkung 0..1.</summary>
    public double Clouds { get; init; }
    /// <summary>Silhouette am Horizont: 0 keine, 1 Hügel, 2 Berge mit Schnee, 3 Tafelberge, 4 Baumreihe, 5 Inseln.</summary>
    public int Ridge { get; init; }
    public Color RidgeColor { get; init; }
    /// <summary>Entfernung, ab der der Dunst überwiegt (Meter).</summary>
    public double FogDistance { get; init; } = 90;
}

/// <summary>Fertige Kulisse für einen Renderer.</summary>
public sealed class SetScene3D
{
    public List<SetPart> Parts { get; } = new();
    public SetSky? Sky { get; set; }
    /// <summary>Einfarbiger Hintergrund hinter der Kulisse (z. B. Studio).</summary>
    public Color? Backdrop { get; set; }
    /// <summary>Färbung der ganzen Kulisse je Tageszeit (Faktor je Kanal).</summary>
    public Vector3D Tint { get; set; } = new(1, 1, 1);
    /// <summary>0 Tag, 1 Abend, 2 Nacht.</summary>
    public int Time { get; set; }
    /// <summary>Fenster (x0, x1, y0, y1) und Rückwand z für den Lichtfleck auf dem Boden.</summary>
    public (double X0, double X1, double Y0, double Y1, double Z)? Window { get; set; }
}

/// <summary>Baut die 3D-Kulissen plattformunabhängig (Windows-Programm und Tablet).
/// Die Figur steht im Ursprung und schaut nach +Z. Wände sind einseitig (Puppenhaus-Prinzip). Um die Figur bleibt der Boden eben.</summary>
public static partial class SetGeometry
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
        var scene = new SetScene3D { Time = s.Time == "Evening" ? 1 : s.Time == "Night" ? 2 : 0 };
        var main = C(s.Color);
        switch (s.Type)
        {
            case SetType.Studio: Studio(scene, main, s.WallDistance); scene.Time = 0; return scene;
            case SetType.Meadow: Meadow(scene); break;
            case SetType.Beach: Beach(scene); break;
            case SetType.Desert: Desert(scene); break;
            case SetType.Snow: Snow(scene); break;
            case SetType.Forest: Forest(scene); break;
            case SetType.Room: Room(scene, main, s.Floor, s.RoomWidth, s.WallDistance, s.Furnished); break;
            case SetType.Street: Street(scene); break;
        }
        // Tageszeit: Himmel und Färbung (innen nur schwächer – dort brennt Licht)
        bool inside = s.Type == SetType.Room;
        if (scene.Time == 1)
        {
            scene.Tint = inside ? new Vector3D(1.02, 0.92, 0.82) : new Vector3D(1.04, 0.84, 0.72);
            if (scene.Sky is { } k) scene.Sky = Sky(C("#4A5C93"), C("#F6B27A"), k, C("#7A5E78"));
        }
        else if (scene.Time == 2)
        {
            scene.Tint = inside ? new Vector3D(0.92, 0.82, 0.70) : s.Type == SetType.Snow ? new Vector3D(0.30, 0.36, 0.50) : new Vector3D(0.29, 0.37, 0.62);
            if (scene.Sky is { } k) scene.Sky = Sky(C("#070B1E"), C("#26345A"), k, C("#121A33"));
        }
        return scene;

        static SetSky Sky(Color top, Color hor, SetSky k, Color ridge) =>
            new() { Top = top, Horizon = hor, Clouds = k.Clouds, Ridge = k.Ridge, RidgeColor = ridge, FogDistance = k.FogDistance };
    }

    // ================================================================= Netze

    /// <summary>Sammelt Dreiecke eines Materials.</summary>
    private sealed class Mb
    {
        public readonly MeshGeometry3D M = new();
        public int V(Point3D p, Vector3D n, double u = 0, double v = 0)
        {
            M.Positions.Add(p); M.Normals.Add(n); M.TextureCoordinates.Add(new Point(u, v));
            return M.Positions.Count - 1;
        }
        public void T(int a, int b, int c) { M.TriangleIndices.Add(a); M.TriangleIndices.Add(b); M.TriangleIndices.Add(c); }

        /// <summary>Viereck a-b-c-d, Vorderseite in Richtung n; uv frei wählbar (sonst 0..1).</summary>
        public Mb Quad(Point3D a, Point3D b, Point3D c, Point3D d, Vector3D n, Point? ua = null, Point? uc = null)
        {
            var p0 = ua ?? new Point(0, 0); var p1 = uc ?? new Point(1, 1);
            int i = V(a, n, p0.X, p0.Y); V(b, n, p1.X, p0.Y); V(c, n, p1.X, p1.Y); V(d, n, p0.X, p1.Y);
            if (Vector3D.DotProduct(Vector3D.CrossProduct(b - a, c - a), n) < 0) { T(i, i + 2, i + 1); T(i, i + 3, i + 2); }
            else { T(i, i + 1, i + 2); T(i, i + 2, i + 3); }
            return this;
        }

        /// <summary>Quader (Mitte unten c, Maße, Drehung um Y in Grad).</summary>
        public Mb Box(Point3D c, double w, double h, double d, double rot = 0)
        {
            double r = rot * Math.PI / 180, cs = Math.Cos(r), sn = Math.Sin(r);
            Vector3D X = new(cs, 0, -sn), Z = new(sn, 0, cs), Y = new(0, 1, 0);
            Point3D P(double x, double y, double z) => c + X * (x * w / 2) + Y * (y * h) + Z * (z * d / 2);
            Quad(P(-1, 0, 1), P(1, 0, 1), P(1, 1, 1), P(-1, 1, 1), Z); Quad(P(1, 0, -1), P(-1, 0, -1), P(-1, 1, -1), P(1, 1, -1), -Z);
            Quad(P(1, 0, 1), P(1, 0, -1), P(1, 1, -1), P(1, 1, 1), X); Quad(P(-1, 0, -1), P(-1, 0, 1), P(-1, 1, 1), P(-1, 1, -1), -X);
            Quad(P(-1, 1, 1), P(1, 1, 1), P(1, 1, -1), P(-1, 1, -1), Y); Quad(P(-1, 0, -1), P(1, 0, -1), P(1, 0, 1), P(-1, 0, 1), -Y);
            return this;
        }

        /// <summary>Rohr entlang einer Punktfolge mit Radien.</summary>
        public Mb Tube(IReadOnlyList<(Point3D P, double R)> pts, int seg = 10, double shade = 1, bool cap = false)
        {
            int start = M.Positions.Count; double along = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                var dir = pts[Math.Min(i + 1, pts.Count - 1)].P - pts[Math.Max(i - 1, 0)].P; dir.Normalize();
                var u = Vector3D.CrossProduct(dir, Math.Abs(dir.Z) < 0.9 ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0)); u.Normalize();
                var v = Vector3D.CrossProduct(dir, u);
                if (i > 0) along += (pts[i].P - pts[i - 1].P).Length;
                for (int j = 0; j <= seg; j++)
                {
                    double a = 2 * Math.PI * j / seg; var n = u * Math.Cos(a) + v * Math.Sin(a);
                    V(pts[i].P + n * pts[i].R, n, shade, along);
                }
            }
            for (int i = 0; i + 1 < pts.Count; i++)
                for (int j = 0; j < seg; j++)
                {
                    int a = start + i * (seg + 1) + j, b = a + 1, c = a + seg + 1, d = c + 1;
                    var fn = Vector3D.CrossProduct(M.Positions[b] - M.Positions[a], M.Positions[c] - M.Positions[a]);
                    if (Vector3D.DotProduct(fn, M.Normals[a]) >= 0) { T(a, b, c); T(b, d, c); } else { T(a, c, b); T(b, c, d); }
                }
            if (cap)
            {
                var top = pts[^1]; var up = top.P - pts[^2].P; up.Normalize(); int c0 = V(top.P, up, shade, along), r0 = start + (pts.Count - 1) * (seg + 1);
                for (int j = 0; j < seg; j++)
                {
                    int a = V(M.Positions[r0 + j], up, shade, along), b = V(M.Positions[r0 + j + 1], up, shade, along);
                    var fn = Vector3D.CrossProduct(M.Positions[a] - M.Positions[c0], M.Positions[b] - M.Positions[c0]);
                    if (Vector3D.DotProduct(fn, up) >= 0) T(c0, a, b); else T(c0, b, a);
                }
            }
            return this;
        }

        /// <summary>Unregelmäßiger Klumpen (Laub, Fels): verbeulte Kugel; uv = (Helligkeit, Farbvariante).</summary>
        public Mb Blob(Point3D c, Vector3D r, double rough, int seed, double shade, double hue, int slices = 16, int stacks = 10)
        {
            int start = M.Positions.Count;
            var p = new Point3D[(stacks + 1) * (slices + 1)];
            for (int i = 0; i <= stacks; i++)
                for (int j = 0; j <= slices; j++)
                {
                    double ph = Math.PI * i / stacks, th = 2 * Math.PI * (j % slices) / slices;
                    var d = new Vector3D(Math.Sin(ph) * Math.Sin(th), Math.Cos(ph), Math.Sin(ph) * Math.Cos(th));
                    double k = 1 + rough * (Noise3(d.X * 2.1 + seed, d.Y * 2.1, d.Z * 2.1) * 1.2 + Noise3(d.X * 5 + seed, d.Y * 5 + 7, d.Z * 5) * 0.6);
                    p[i * (slices + 1) + j] = new Point3D(c.X + d.X * r.X * k, c.Y + d.Y * r.Y * k, c.Z + d.Z * r.Z * k);
                }
            var n = new Vector3D[p.Length];
            void Acc(int a, int b, int d) { var f = Vector3D.CrossProduct(p[b] - p[a], p[d] - p[a]); n[a] += f; n[b] += f; n[d] += f; T(start + a, start + b, start + d); }
            for (int i = 0; i < stacks; i++)
                for (int j = 0; j < slices; j++) { int a = i * (slices + 1) + j, b = a + slices + 1; if (i > 0) Acc(a, b, a + 1); if (i < stacks - 1) Acc(a + 1, b, b + 1); }
            for (int i = 0; i <= stacks; i++) { int a = i * (slices + 1), b = a + slices; var s = n[a] + n[b]; n[a] = n[b] = s; }
            for (int i = 0; i < p.Length; i++)
            {
                var m = n[i]; if (m.LengthSquared < 1e-14) m = p[i] - c; m.Normalize();
                // unten dunkler: dort kommt weniger Licht an
                V(p[i], m, shade * (0.62 + 0.38 * Math.Clamp((p[i].Y - c.Y) / r.Y * 0.5 + 0.5, 0, 1)), hue);
            }
            return this;
        }

        public Mb Disc(double x, double z, double r, double y)
        {
            var up = new Vector3D(0, 1, 0); int c = V(new Point3D(x, y, z), up, 0, 0); const int seg = 24;
            for (int j = 0; j <= seg; j++) { double a = 2 * Math.PI * j / seg; V(new Point3D(x + Math.Sin(a) * r, y, z + Math.Cos(a) * r), up, 1, 0); }
            for (int j = 0; j < seg; j++) T(c, c + 1 + j, c + 2 + j);
            return this;
        }
    }

    private static void Add(SetScene3D s, Mb m, SetSurface surf, Color c, Color? c2 = null, bool two = false, bool prop = false, bool spot = false, double seed = 0, (Vector3D, double)? wall = null)
    {
        if (m.M.TriangleIndices.Count > 0)
            s.Parts.Add(new SetPart(m.M, new SetMaterial { Surface = surf, Color = c, Color2 = c2 ?? c, TwoSided = two, Prop = prop, Spot = spot, Seed = seed, Wall = wall }));
    }

    private static double Hash(int x, int y, int z)
    {
        unchecked { uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)z * 2147483647u; h = (h ^ h >> 13) * 1274126177u; return (h ^ h >> 16) / 4294967295.0; }
    }
    /// <summary>Weiches Rauschen -1..1.</summary>
    private static double Noise3(double x, double y, double z)
    {
        int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y), zi = (int)Math.Floor(z);
        double fx = x - xi, fy = y - yi, fz = z - zi; fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); fz = fz * fz * (3 - 2 * fz);
        double L(double a, double b, double t) => a + (b - a) * t;
        double P(int dz) => L(L(Hash(xi, yi, zi + dz), Hash(xi + 1, yi, zi + dz), fx), L(Hash(xi, yi + 1, zi + dz), Hash(xi + 1, yi + 1, zi + dz), fx), fy);
        return L(P(0), P(1), fz) * 2 - 1;
    }
    private static double Step(double a, double b, double x) { double t = Math.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }

    /// <summary>Gelände aus Ringen um die Figur; height(x, z) wird bis 14 m ausgeblendet (ebener Stand, freie Kamera).</summary>
    private static Mb Terrain(Func<double, double, double> height)
    {
        const int sectors = 120, rings = 64; const double far = 320;
        double H(double x, double z) { double r = Math.Sqrt(x * x + z * z); return r < 14 ? 0 : height(x, z) * Step(14, 60, r); }
        var m = new Mb(); m.V(new Point3D(0, 0, 0), new Vector3D(0, 1, 0));
        for (int i = 1; i <= rings; i++)
        {
            double t = (double)i / rings, r = 1.2 * i * (1 - t) + far * Math.Pow(t, 3.2) + 0.5;
            for (int j = 0; j < sectors; j++)
            {
                double a = 2 * Math.PI * j / sectors, x = Math.Sin(a) * r, z = Math.Cos(a) * r, e = Math.Max(0.2, r * 0.02);
                var n = new Vector3D(H(x - e, z) - H(x + e, z), 2 * e, H(x, z - e) - H(x, z + e)); n.Normalize();
                m.V(new Point3D(x, H(x, z), z), n);
            }
        }
        for (int j = 0; j < sectors; j++) m.T(0, 1 + j, 1 + (j + 1) % sectors);
        for (int i = 1; i < rings; i++)
            for (int j = 0; j < sectors; j++)
            {
                int a = 1 + (i - 1) * sectors + j, b = 1 + (i - 1) * sectors + (j + 1) % sectors, c = a + sectors, d = b + sectors;
                m.T(a, c, b); m.T(b, c, d);
            }
        return m;
    }

    // ================================================================= Pflanzen und Steine

    private static (Mb Bark, Mb Leaf, Mb Spot) Plants() => (new Mb(), new Mb(), new Mb());

    private static void Tree(Mb bark, Mb leaf, Mb spot, Random r, double x, double y, double z, double h)
    {
        double lean = (r.NextDouble() - 0.5) * 0.12 * h, tr = 0.028 * h, th = h * (0.38 + r.NextDouble() * 0.1);
        var top = new Point3D(x + lean, y + th, z + lean * 0.4);
        bark.Tube(new[] { (new Point3D(x, y - 0.2, z), tr * 1.7), (new Point3D(x, y + 0.25, z), tr * 1.15), (new Point3D(x + lean * 0.5, y + th * 0.55, z), tr * 0.95), (top, tr * 0.7), (top + new Vector3D(lean, h * 0.25, 0), tr * 0.3) });
        bool far = x * x + z * z > 22 * 22; // weit weg reicht weniger
        double cr = h * 0.27; var c = new Point3D(top.X, y + h * 0.66, top.Z); double hue = r.NextDouble();
        leaf.Blob(c, new Vector3D(cr, cr * 0.9, cr), 0.22, r.Next(1000), 0.92, hue, far ? 14 : 20, far ? 9 : 13);
        for (int i = 0; i < 9; i++)
        {
            double a = i * 2.4 + r.NextDouble(), ry = r.NextDouble() * 1.1 - 0.45, k = 0.45 + r.NextDouble() * 0.25, d = cr * (0.85 - Math.Abs(ry) * 0.35);
            var p = new Point3D(c.X + Math.Sin(a) * d, c.Y + ry * cr, c.Z + Math.Cos(a) * d);
            if (i % 3 == 0) bark.Tube(new[] { (top - new Vector3D(0, th * 0.12, 0), tr * 0.45), (p, tr * 0.12) }, 6);
            leaf.Blob(p, new Vector3D(cr * k, cr * k * 0.85, cr * k), 0.26, r.Next(1000), 0.86 + r.NextDouble() * 0.2, hue + r.NextDouble() * 0.25, far ? 10 : 16, far ? 7 : 10);
        }
        spot.Disc(x, z, h * 0.42, y + 0.012);
    }

    private static void Conifer(Mb bark, Mb leaf, Mb spot, Random r, double x, double y, double z, double h)
    {
        bark.Tube(new[] { (new Point3D(x, y - 0.2, z), h * 0.022), (new Point3D(x, y + h * 0.9, z), h * 0.006) }, 8);
        int layers = 9; double hue = r.NextDouble();
        for (int i = 0; i < layers; i++)
        {
            double t = (double)i / layers, y0 = y + h * (0.10 + 0.80 * t), rad = h * 0.21 * (1 - t * 0.88), hh = h * 0.19 * (1 - t * 0.35); const int seg = 22;
            int s = leaf.M.Positions.Count; double off = r.NextDouble() * 6;
            leaf.V(new Point3D(x, y0 + hh, z), new Vector3D(0, 1, 0), 0.75, hue);
            for (int j = 0; j <= seg; j++)
            {
                double a = 2 * Math.PI * j / seg + off, q = rad * (j % 2 == 0 ? 1 : 0.70) * (0.86 + 0.28 * Hash(j % seg, i, (int)(x * 7)));
                var n = new Vector3D(Math.Sin(a), 0.75, Math.Cos(a)); n.Normalize();
                leaf.V(new Point3D(x + Math.Sin(a) * q, y0 - hh * 0.12 * (j % 2 == 0 ? 1.4 : 0), z + Math.Cos(a) * q), n, j % 2 == 0 ? 1.08 : 0.62, hue);
            }
            for (int j = 0; j < seg; j++) leaf.T(s, s + 1 + j, s + 2 + j);
        }
        spot.Disc(x, z, h * 0.28, y + 0.012);
    }

    private static void Palm(Mb bark, Mb leaf, Mb spot, Random r, double x, double z, double h, double leanX)
    {
        var pts = new List<(Point3D, double)>();
        for (int i = 0; i <= 10; i++) { double t = i / 10.0; pts.Add((new Point3D(x + leanX * t * t, h * t - 0.1, z + 0.3 * t * t), 0.15 - 0.06 * t + (i % 2) * 0.008)); }
        bark.Tube(pts, 10); var top = pts[^1].Item1;
        for (int f = 0; f < 13; f++)
        {
            double a = f * 2.399 + r.NextDouble() * 0.3, len = h * (0.36 + r.NextDouble() * 0.08), rise = 0.55 - (f % 3) * 0.32;
            var dir = new Vector3D(Math.Sin(a), 0, Math.Cos(a)); var side = new Vector3D(dir.Z, 0, -dir.X); Point3D? last = null;
            for (int i = 0; i <= 16; i++)
            {
                double t = i / 16.0; var p = top + dir * (len * t) + new Vector3D(0, len * (rise * t - 1.05 * t * t), 0);
                if (last is { } l)
                {
                    double w = len * 0.30 * Math.Sin(Math.PI * Math.Min(1, t * 0.92 + 0.08)); double sh = 0.75 + 0.35 * t;
                    foreach (int s in new[] { 1, -1 })
                    {
                        // Fiederblatt: schmales Dreieck, nach außen hängend
                        var tip = p + side * (s * w) + dir * (w * 0.45) - new Vector3D(0, w * 0.55, 0); var n = Vector3D.CrossProduct(tip - l, dir) * s; if (n.Y < 0) n = -n; n.Normalize();
                        int k = leaf.V(l, n, sh * 0.8, 0.3); leaf.V(p, n, sh, 0.3); leaf.V(tip, n, sh * 1.1, 0.5); leaf.T(k, k + 1, k + 2);
                    }
                }
                last = p;
            }
        }
        spot.Disc(top.X * 0.4 + x * 0.6, z, h * 0.3, 0.012);
    }

    /// <summary>Halme und Blumen rund um die Figur (nicht direkt unter ihr).</summary>
    private static void Tufts(Mb blade, Random r, int count, double r0, double r1, double h, double hue0 = 0, double spread = 0.35)
    {
        for (int i = 0; i < count; i++)
        {
            double a = r.NextDouble() * 2 * Math.PI, d = r0 + (r1 - r0) * Math.Pow(r.NextDouble(), 0.75), x = Math.Sin(a) * d, z = Math.Cos(a) * d, hue = hue0 + r.NextDouble() * spread;
            int n = 4 + r.Next(4); double s = h * (0.6 + r.NextDouble() * 0.8);
            for (int k = 0; k < n; k++)
            {
                double b = r.NextDouble() * 2 * Math.PI, l = s * (0.7 + r.NextDouble() * 0.6), w = 0.004 + l * 0.035; var o = new Point3D(x + Math.Sin(b) * 0.03, 0, z + Math.Cos(b) * 0.03);
                var sd = new Vector3D(Math.Cos(b) * w, 0, -Math.Sin(b) * w); var mid = o + new Vector3D(Math.Sin(b) * l * 0.22, l * 0.6, Math.Cos(b) * l * 0.22); var tip = o + new Vector3D(Math.Sin(b) * l * 0.6, l, Math.Cos(b) * l * 0.6);
                var nn = new Vector3D(Math.Sin(b) * 0.3, 1, Math.Cos(b) * 0.3); nn.Normalize();
                int q = blade.V(o - sd, nn, 0, hue); blade.V(o + sd, nn, 0, hue); blade.V(mid - sd * 0.7, nn, 0.6, hue); blade.V(mid + sd * 0.7, nn, 0.6, hue); blade.V(tip, nn, 1, hue);
                blade.T(q, q + 1, q + 2); blade.T(q + 1, q + 3, q + 2); blade.T(q + 2, q + 3, q + 4);
            }
        }
    }

    private static void Flowers(SetScene3D s, Random r, int count, double r0, double r1, params string[] colors)
    {
        foreach (var hex in colors)
        {
            var m = new Mb();
            for (int i = 0; i < count / colors.Length; i++)
            {
                double a = r.NextDouble() * 2 * Math.PI, d = r0 + (r1 - r0) * Math.Sqrt(r.NextDouble()), x = Math.Sin(a) * d, z = Math.Cos(a) * d, y = 0.06 + r.NextDouble() * 0.10, q = 0.012 + r.NextDouble() * 0.010;
                var n = new Vector3D(r.NextDouble() - 0.5, 1.4, r.NextDouble() - 0.5); n.Normalize(); var u = Vector3D.CrossProduct(n, new Vector3D(0, 0, 1)); u.Normalize(); var v = Vector3D.CrossProduct(n, u);
                int c = m.V(new Point3D(x, y, z), n);
                for (int j = 0; j <= 10; j++) { double b = 2 * Math.PI * j / 10, k = q * (j % 2 == 0 ? 1.25 : 0.7); m.V(new Point3D(x, y, z) + u * (Math.Cos(b) * k) + v * (Math.Sin(b) * k) + n * 0.003, n); }
                for (int j = 0; j < 10; j++) m.T(c, c + 1 + j, c + 2 + j);
            }
            Add(s, m, SetSurface.Plain, C(hex), two: true);
        }
    }

    /// <summary>Zufällige Plätze in einem Ring mit Mindestabstand.</summary>
    private static List<(double X, double Z)> Places(Random r, int count, double r0, double r1, double gap, Func<double, double, bool>? ok = null)
    {
        var l = new List<(double X, double Z)>();
        for (int t = 0; t < count * 30 && l.Count < count; t++)
        {
            double a = r.NextDouble() * 2 * Math.PI, d = r0 + (r1 - r0) * Math.Pow(r.NextDouble(), 0.8), x = Math.Sin(a) * d, z = Math.Cos(a) * d;
            if (l.All(p => (p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z) > gap * gap) && ok?.Invoke(x, z) != false) l.Add((x, z));
        }
        return l;
    }

    // ================================================================= Studio (Hohlkehle rundum)

    private static void Studio(SetScene3D scene, Color color, double dist)
    {
        // Rechteckiger Raum mit runden Ecken; Boden geht rundum weich in die Wand über. Einseitig: von außen unsichtbar.
        double D = dist, W = Math.Max(7, D + 2), F = 9, H = 7, R = Math.Min(1.3, D * 0.6), corner = Math.Min(2.6, D + R * 0.2);
        var path = new List<(double X, double Z, Vector3D N)>(); // Bodenkante der Wand, N zeigt nach innen
        void Corner(double cx, double cz, double a0)
        {
            for (int i = 0; i <= 12; i++) { double a = (a0 + 90.0 * i / 12) * Math.PI / 180; var d = new Vector3D(Math.Sin(a), 0, Math.Cos(a)); path.Add((cx + d.X * corner, cz + d.Z * corner, -d)); }
        }
        Corner(W - corner, F - corner, 0); Corner(W - corner, -D + corner, 90); Corner(-W + corner, -D + corner, 180); Corner(-W + corner, F - corner, 270);
        path.Add(path[0]);
        var m = new Mb(); int c = m.V(new Point3D(0, 0, 0), new Vector3D(0, 1, 0));
        const int steps = 14; int cols = path.Count, first = m.M.Positions.Count;
        for (int j = 0; j < cols; j++)
        {
            var (x, z, n) = path[j];
            for (int i = 0; i <= steps + 1; i++)
            {
                double th = Math.PI / 2 * Math.Min(i, steps) / steps, inn = R - Math.Sin(th) * R, y = i > steps ? H : R - Math.Cos(th) * R;
                var nn = new Vector3D(n.X * Math.Sin(th), Math.Cos(th), n.Z * Math.Sin(th));
                m.V(new Point3D(x + n.X * inn, y, z + n.Z * inn), nn);
            }
        }
        int row = steps + 2;
        for (int j = 0; j + 1 < cols; j++)
        {
            void Tri(int a, int b, int d) { var fn = Vector3D.CrossProduct(m.M.Positions[b] - m.M.Positions[a], m.M.Positions[d] - m.M.Positions[a]); if (Vector3D.DotProduct(fn, m.M.Normals[a] + m.M.Normals[b] + m.M.Normals[d]) >= 0) m.T(a, b, d); else m.T(a, d, b); }
            Tri(c, first + j * row, first + (j + 1) * row);
            for (int i = 0; i + 1 < row; i++) { int a = first + j * row + i, b = a + row; Tri(a, b, a + 1); Tri(a + 1, b, b + 1); }
        }
        Add(scene, m, SetSurface.Studio, color);
        scene.Backdrop = color;
    }
}
