using PoseStudio.Geometry;

namespace PoseStudio.Model;

/// <summary>Erzeugt die Körperteile je Figurenstil. Alle Teile liegen im Koordinatensystem ihres Gelenks.
/// Skelett (Gelenk-Abstände) ist für alle Stile gleich, damit Posen beim Wechsel erhalten bleiben.</summary>
internal sealed class BodyBuilder
{
    /// <summary>Gelenk-Id, Mesh, Material, uniform skalieren (Kugeln/Kopf statt Strecken entlang Knochen).</summary>
    public delegate void AddPartFn(string jointId, MeshGeometry3D mesh, MaterialKind mat, bool uniform = false);

    private readonly AddPartFn _add;
    public BodyBuilder(AddPartFn add) => _add = add;

    private static Point3D P(double x, double y, double z) => new(x, y, z);

    // ================================================================= Gliederpuppe

    public void BuildMannequin()
    {
        _add("pelvis", MeshFactory.Ellipsoid(P(0, -0.02, 0), 0.16, 0.11, 0.10), MaterialKind.Body);
        _add("spine", MeshFactory.Ellipsoid(P(0, 0.08, 0), 0.13, 0.11, 0.09), MaterialKind.Body);
        _add("chest", MeshFactory.Ellipsoid(P(0, 0.14, 0), 0.17, 0.16, 0.10), MaterialKind.Body);
        _add("neck", MeshFactory.Ellipsoid(P(0, 0.04, 0), 0.05, 0.07, 0.05), MaterialKind.Body);
        _add("head", MeshFactory.Ellipsoid(P(0, 0.11, 0.01), 0.085, 0.115, 0.10), MaterialKind.Body, true);
        _add("head", MeshFactory.Ellipsoid(P(0, 0.09, 0.105), 0.018, 0.026, 0.022), MaterialKind.Body, true);

        foreach (var s in new[] { 1, -1 })
        {
            string sfx = s > 0 ? "_l" : "_r";
            _add("shoulder" + sfx, MeshFactory.Sphere(P(0, 0, 0), 0.06), MaterialKind.Joint, true);
            _add("shoulder" + sfx, MeshFactory.Ellipsoid(P(0, -0.145, 0), 0.05, 0.15, 0.05), MaterialKind.Body);
            _add("elbow" + sfx, MeshFactory.Sphere(P(0, 0, 0), 0.045), MaterialKind.Joint, true);
            _add("elbow" + sfx, MeshFactory.Ellipsoid(P(0, -0.13, 0), 0.04, 0.14, 0.04), MaterialKind.Body);
            _add("wrist" + sfx, MeshFactory.Sphere(P(0, 0, 0), 0.032), MaterialKind.Joint, true);
            _add("wrist" + sfx, MeshFactory.Ellipsoid(P(0, -0.048, 0), 0.02, 0.05, 0.042), MaterialKind.Body, true);
            BuildFingers(s, 1.1);
            _add("hip" + sfx, MeshFactory.Ellipsoid(P(0, -0.22, 0), 0.075, 0.23, 0.075), MaterialKind.Body);
            _add("knee" + sfx, MeshFactory.Sphere(P(0, 0, 0), 0.058), MaterialKind.Joint, true);
            _add("knee" + sfx, MeshFactory.Ellipsoid(P(0, -0.21, 0), 0.055, 0.22, 0.055), MaterialKind.Body);
            _add("ankle" + sfx, MeshFactory.Sphere(P(0, 0, 0), 0.045), MaterialKind.Joint, true);
            _add("ankle" + sfx, MeshFactory.Ellipsoid(P(0, -0.045, 0.05), 0.05, 0.04, 0.12), MaterialKind.Body, true);
        }
    }

    // ================================================================= Mensch

    /// <summary>Größe der Hand (Handfläche im Mesh; Finger werden im Skelett mit demselben Faktor skaliert).</summary>
    public static double HandK(bool female, Proportions? p = null) => (female ? 0.9 : 1.0) * (p?.Hands ?? 100) / 100;

    /// <summary>Querschnitt eines Loft-Körpers: Höhe, halbe Breite, halbe Tiefe, Versatz nach vorne.</summary>
    public readonly record struct Sec(double Y, double Rx, double Rz, double Cz);

    /// <summary>Flache Gesichtsdetails, die sich der Kopfoberfläche anpassen: Jeder Punkt wird entlang der Flächennormale
    /// auf das Kopf-Mesh projiziert und minimal angehoben (Ebenen über die Höhe gestaffelt).</summary>
    internal sealed class Decals
    {
        private readonly Point3D[] _p;
        private readonly int[] _t;
        public Decals(MeshGeometry3D mesh) { _p = mesh.Positions.ToArray(); _t = mesh.TriangleIndices.ToArray(); }
        public static Decals Of(MeshGeometry3D mesh) => new(mesh);

        /// <summary>Strahl von vorne (+Z) auf den Punkt (x, y): Treffer und geglättete Normale.</summary>
        public (Point3D P, Vector3D N)? Hit(double x, double y)
        {
            Point3D? H(double hx, double hy) => Cast(new Point3D(hx, hy, 1), new Vector3D(0, 0, -1));
            if (H(x, y) is not { } c) return null;
            const double d = 0.003;
            if (H(x + d, y) is not { } px || H(x - d, y) is not { } mx || H(x, y + d) is not { } py || H(x, y - d) is not { } my) return null;
            var n = Vector3D.CrossProduct(px - mx, py - my);
            n.Normalize();
            if (n.Z < 0) n = -n;
            return (c, n);
        }

        /// <summary>Nächster Schnittpunkt eines Strahls mit dem Mesh (Möller-Trumbore).</summary>
        internal Point3D? Cast(Point3D o, Vector3D dir)
        {
            double best = double.MaxValue;
            for (int i = 0; i + 2 < _t.Length; i += 3)
            {
                var a = _p[_t[i]]; var e1 = _p[_t[i + 1]] - a; var e2 = _p[_t[i + 2]] - a;
                var h = Vector3D.CrossProduct(dir, e2);
                double det = Vector3D.DotProduct(e1, h);
                if (Math.Abs(det) < 1e-12) continue;
                double f = 1 / det;
                var s = o - a;
                double u = f * Vector3D.DotProduct(s, h);
                if (u < 0 || u > 1) continue;
                var q = Vector3D.CrossProduct(s, e1);
                double v = f * Vector3D.DotProduct(dir, q);
                if (v < 0 || u + v > 1) continue;
                double t = f * Vector3D.DotProduct(e2, q);
                if (t > 0 && t < best) best = t;
            }
            return best < double.MaxValue ? o + dir * best : null;
        }

        /// <summary>Gefüllte Ellipse um (x, y), Halbachsen rx/ry, gedreht um rot Grad; lift = Abstand über der Haut.</summary>
        public MeshGeometry3D Ellipse(double x, double y, double rx, double ry, double rot, double lift)
        {
            const int seg = 28, rings = 4;
            var local = new List<(double u, double v)> { (0, 0) };
            for (int r = 1; r <= rings; r++)
                for (int j = 0; j < seg; j++)
                {
                    double a = 2 * Math.PI * j / seg, f = (double)r / rings;
                    local.Add((rx * f * Math.Cos(a), ry * f * Math.Sin(a)));
                }
            var tri = new List<int>();
            for (int j = 0; j < seg; j++) tri.AddRange(new[] { 0, 1 + j, 1 + (j + 1) % seg });
            for (int r = 1; r < rings; r++)
                for (int j = 0; j < seg; j++)
                {
                    int a = 1 + (r - 1) * seg + j, b = 1 + (r - 1) * seg + (j + 1) % seg;
                    int c = 1 + r * seg + j, d = 1 + r * seg + (j + 1) % seg;
                    tri.AddRange(new[] { a, c, b, b, c, d });
                }
            return Project(x, y, rot, lift, local, tri);
        }

        /// <summary>Bogen auf der Ellipse (rx, ry) um (x, y) von Winkel a0 bis a1 (Grad, 0 = rechts/+X, 90 = oben);
        /// Strichstärke w0 am Anfang, w1 am Ende, an beiden Enden spitz auslaufend.</summary>
        public MeshGeometry3D Arc(double x, double y, double rx, double ry, double a0, double a1, double w0, double w1, double lift)
        {
            const int seg = 24;
            var local = new List<(double u, double v)>();
            for (int i = 0; i <= seg; i++)
            {
                double t = (double)i / seg, a = (a0 + (a1 - a0) * t) * Math.PI / 180;
                double w = (w0 + (w1 - w0) * t) * Math.Pow(Math.Sin(Math.PI * Math.Clamp(t * 0.9 + 0.05, 0, 1)), 0.6);
                var c = (u: rx * Math.Cos(a), v: ry * Math.Sin(a));
                var n = (u: Math.Cos(a) / rx, v: Math.Sin(a) / ry);
                double len = Math.Sqrt(n.u * n.u + n.v * n.v);
                n = (n.u / len, n.v / len);
                local.Add((c.u + n.u * w / 2, c.v + n.v * w / 2));
                local.Add((c.u - n.u * w / 2, c.v - n.v * w / 2));
            }
            var tri = new List<int>();
            for (int i = 0; i < seg; i++)
            {
                int a = 2 * i, b = a + 1, c = a + 2, d = a + 3;
                tri.AddRange(new[] { a, b, c, c, b, d });
            }
            return Project(x, y, 0, lift, local, tri);
        }

        private MeshGeometry3D Project(double x, double y, double rot, double lift, List<(double u, double v)> local, List<int> tri)
        {
            var (c, n) = Hit(x, y) ?? (new Point3D(x, y, 0.09), new Vector3D(0, 0, 1));
            var eu = Vector3D.CrossProduct(new Vector3D(0, 1, 0), n); eu.Normalize();
            var ev = Vector3D.CrossProduct(n, eu); ev.Normalize();
            double cr = Math.Cos(rot * Math.PI / 180), sr = Math.Sin(rot * Math.PI / 180);
            var mesh = new MeshGeometry3D();
            foreach (var (u0, v0) in local)
            {
                double u = u0 * cr - v0 * sr, v = u0 * sr + v0 * cr;
                var q = c + eu * u + ev * v;
                var p = Cast(q + n * 0.02, -n) ?? q;
                mesh.Positions.Add(p + n * lift);
                mesh.Normals.Add(n);
            }
            // Dreiecke so ausrichten, dass die Vorderseite nach außen (n) zeigt
            var pts = mesh.Positions;
            for (int i = 0; i + 2 < tri.Count; i += 3)
            {
                var fn = Vector3D.CrossProduct(pts[tri[i + 1]] - pts[tri[i]], pts[tri[i + 2]] - pts[tri[i]]);
                if (Vector3D.DotProduct(fn, n) < 0) (tri[i + 1], tri[i + 2]) = (tri[i + 2], tri[i + 1]);
                mesh.TriangleIndices.Add(tri[i]); mesh.TriangleIndices.Add(tri[i + 1]); mesh.TriangleIndices.Add(tri[i + 2]);
            }
            mesh.Freeze();
            return mesh;
        }
    }

    /// <summary>Fingerglieder als Röhren mit runden Enden an den Fingergelenken (unskaliert, Skalierung über das Gelenk).</summary>
    public void BuildFingers(int s, double thick)
    {
        string sfx = s > 0 ? "_l" : "_r";
        for (int f = 1; f <= 4; f++)
        {
            int i = f - 1;
            double r = HandGeometry.Radius[i] * thick;
            for (int k = 0; k < 3; k++)
            {
                double len = HandGeometry.Length[i] * HandGeometry.SegFrac[k];
                double r0 = r * (1 - 0.08 * k), r1 = r * (0.92 - 0.08 * k);
                _add($"{HandGeometry.Ids[f]}{k + 1}{sfx}", MeshFactory.Tube(P(0, 0, 0), P(0, -len, 0), r0, r1, 10), MaterialKind.Body, true);
            }
        }
        for (int k = 0; k < 3; k++)
        {
            double len = HandGeometry.ThumbLen[k];
            double r0 = HandGeometry.ThumbRad[k] * thick, r1 = (k < 2 ? HandGeometry.ThumbRad[k + 1] : HandGeometry.ThumbRad[k] * 0.85) * thick;
            _add($"thumb{k + 1}{sfx}", MeshFactory.Tube(P(0, 0, 0), P(0, -len, 0), r0, r1, 10), MaterialKind.Body, true);
        }
    }
}
