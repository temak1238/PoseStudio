using PoseStudio.Geometry;

namespace PoseStudio.Model;

/// <summary>Frisuren aus Strähnen. Jede Strähne ist eine Kette von Punkten, die bei jeder Pose neu berechnet wird:
/// Sie wächst in Kämmrichtung aus der Kopfhaut, biegt sich mit Schwerkraft, Wind und Schwung und wird aus Kopf,
/// Hals, Rumpf, Schultern und Oberarmen herausgeschoben. Gezeichnet wird jede Strähne als flaches, spitz zulaufendes Band.</summary>
public sealed partial class Mannequin
{
    private sealed class Strand
    {
        public Point3D Root;        // Kopf-System (unskaliert)
        public Vector3D Dir;        // Kämmrichtung am Ansatz (Kopf-System)
        public Vector3D Normal;     // Kopfhaut-Normale am Ansatz (Kopf-System)
        public double Length, Width, Stiffness, WindFactor;
        public double Hug;          // so weit (Kopf-Einheiten entlang der Strähne) liegt sie an der Kopfhaut an
        public int Segments;
        public double Phase, WindJitter;
        public Vector3D Jitter;     // zufällige Abweichung der Kraftrichtung
        public double Layer;        // liegt über den unteren Lagen (m, Kopf-Einheiten)
        // Zusammengebundene Haare: unsichtbare Leitsträhne, die übrigen folgen ihr mit Abstand
        public bool Hidden;
        public Strand? Guide;
        public double Angle, Radius, Reach = 1;
        public int Braid = -1;      // 0..2 = Strang eines geflochtenen Zopfs
        public Point3D[] Pts = Array.Empty<Point3D>();
    }

    private readonly List<Strand> _strands = new();
    private Part? _hairPart;
    private const int HairSlices = 8;

    /// <summary>Frisur, Pony, Länge, Wind usw.</summary>
    public HairSettings HairStyle { get; private set; } = new();

    /// <summary>Frisur übernehmen. Neue Frisur/neuer Pony bauen die Strähnen neu auf, alles andere wird nur neu berechnet.</summary>
    public void SetHair(HairSettings h)
    {
        var n = h.Clone(); n.Clamp();
        bool rebuild = n.Style != HairStyle.Style || n.Bangs != HairStyle.Bangs || n.Seed != HairStyle.Seed
                       || Math.Abs(n.Length - HairStyle.Length) > 1e-9 || Math.Abs(n.Volume - HairStyle.Volume) > 1e-9
                       || Math.Abs(n.Messiness - HairStyle.Messiness) > 1e-9 || n.MhHair != HairStyle.MhHair || n.Wave > 0 != HairStyle.Wave > 0;
        HairStyle = n;
        if (rebuild) BuildParts();
        RecomputeDynamics(); // neue Frisur/Wind immer ausrechnen, auch eingefroren
    }

    private bool HasStrandHair => Hair && (Style == FigureStyle.Mannequin ? HairStyle.Style != "auto" : !Style.IsReal() || RealMhHair() == null);

    /// <summary>Realistische Figur: gewählte MakeHuman-Frisur (null = eigene Strähnen-Frisur).
    /// "auto" → passende MakeHuman-Frisur (Frau lang, Mann kurz).</summary>
    internal MhCloth? RealMhHair()
    {
        if (!Hair || !Style.IsReal()) return null;
        var id = HairStyle.MhHair;
        if (id == "none" && HairStyle.Style != "auto") return null;
        if (id is "auto" or "none") id = Style.IsFemale() ? "culturalibre_hair_01" : "culturalibre_hair_02";
        return MhCloth.Find(id);
    }

    /// <summary>Haarkappe, Dutt/Haargummis und die Strähnen anlegen (nach dem Körper).</summary>
    private void BuildHair()
    {
        _strands.Clear();
        _hairFrozen = null;
        _hairPart = null;
        if (!HasStrandHair) return;
        bool female = Style.IsFemale();
        var def = HairStyle.Resolve(female);
        var bangs = BangsDef.Find(HairStyle.Bangs) ?? BangsDef.All[0];
        var (C, R) = ScalpOf();
        double vol = HairStyle.Volume / 100;
        // Kopfgröße relativ zum Menschenkopf (Längen und Breiten skalieren mit)
        double kR = Math.Clamp(R.Y / 0.092, 0.9, 1.25);
        double thick = 0.008 * kR * (0.4 + 0.6 * vol);

        // ---- Kappe: Grundschicht auf der echten Kopfoberfläche, Rillen laufen in Kämmrichtung
        var ties = def.Groups.Where(g => g.Tie != null).Select(g => g.Tie!.Value).ToList();
        if (def.Bun is { } b0) ties.Add((b0.Phi, b0.Theta));
        bool allTied = def.Groups.All(g => g.Tie != null);
        var tieDirs = !allTied ? new List<System.Numerics.Vector3>() : ties.Select(t => { var (_, tn) = ScalpPoint(C, R, t.Phi, t.Theta); return System.Numerics.Vector3.Normalize(new System.Numerics.Vector3((float)tn.X, (float)tn.Y, (float)tn.Z)); }).ToList();
        double browY;
        var hb = _sculpt?.HairSurface() ?? _mhHairBase?.Invoke() ?? MannequinHairBase.Value;
        AddPart("head", hb.Cap(thick, tieDirs, HairStyle.Seed), MaterialKind.Hair, true);
        browY = hb.BrowY;
        // Strähnen setzen auf der Kappe an
        double lift0 = thick * 0.8;
        R = new Vector3D(R.X + lift0, R.Y + lift0, R.Z + lift0);
        if (def.Bun is { } bun)
        {
            var (p, nrm) = ScalpPoint(C, R, bun.Phi, bun.Theta);
            double r = bun.Radius * kR * Math.Sqrt(vol);
            AddPart("head", BunMesh(p + nrm * r * 0.42, nrm, r), MaterialKind.Hair, true);
        }

        var rnd = new Random(HairStyle.Seed * 7919 + def.Id.Length * 31 + bangs.Id.Length);
        double mess = HairStyle.Messiness / 100;
        double lenK = HairStyle.Length / 100;
        var groups = def.Groups.Concat(bangs.Groups).ToList();
        if (def.SideLocks > 0)
            foreach (var s in new[] { 1, -1 })
                foreach (var (th, ph, k, w) in new[] { (56.0, 34.0, 1.0, 0.024), (64.0, 38.0, 0.90, 0.028), (73.0, 42.0, 0.78, 0.028) })
                    groups.Add(new StrandGroup
                    {
                        PhiFrom = ph, PhiTo = ph, ThetaFrom = s * th, ThetaTo = s * th, Length = def.SideLocks * k + 0.055, Width = w,
                        Stiffness = 3, FixedLength = true, Segments = 10, Spread = 0.06
                    });

        int layer = 0;
        foreach (var g in groups)
        {
            if (g.Tie is { } tie)
            {
                // Zopf: alle Strähnen folgen einer Leitsträhne aus dem Haargummi
                var (tp, tn) = ScalpPoint(C, R, tie.Phi, tie.Theta);
                var tdir = g.TieDirection; tdir.Normalize();
                var tieCenter = tp + tn * 0.008 * kR;
                double tr = (g.Braid ? 0.016 : 0.013) * kR * Math.Sqrt(vol);
                AddPart("head", MeshFactory.Ellipsoid(tieCenter, tr * 1.25, tr * 1.25, tr * 1.25), MaterialKind.Hair, true);
                var guide = AddStrand(tieCenter, tdir, tn, g, g.Length * lenK, rnd, 0, kR, vol);
                guide.Hidden = true;
                if (g.Braid)
                    for (int i = 0; i < 3; i++) Follow(guide, 0, 0, g.Width * kR * Math.Sqrt(vol), 1).Braid = i;
                else
                {
                    double rad = 0.030 * kR * Math.Sqrt(g.Cols / 15.0) * vol;
                    int inner = g.Cols / 3, outer = g.Cols - inner;
                    for (int i = 0; i < g.Cols; i++)
                    {
                        bool inn = i < inner;
                        double an = 2 * Math.PI * (inn ? (i + 0.5) / inner : (double)(i - inner) / outer) + (rnd.NextDouble() - 0.5) * 0.5;
                        Follow(guide, an, rad * (inn ? 0.45 : 0.85 + rnd.NextDouble() * 0.3 * (0.5 + mess)), g.Width * kR * (0.9 + rnd.NextDouble() * 0.3), 1 - (0.10 + 0.25 * mess) * rnd.NextDouble());
                    }
                }
                continue;
            }
            bool fringe = g.FixedLength && !g.Scales;
            for (int r = g.Rows - 1; r >= 0; r--) // untere Reihen zuerst, obere liegen darüber
            {
                layer++;
                for (int c = 0; c < g.Cols; c++)
                {
                    double fr = g.Rows > 1 ? (double)r / (g.Rows - 1) : 0.5, fc = g.Cols > 1 ? (c + (r % 2) * 0.5) / (g.Cols - 0.5) : 0.5;
                    double phi = g.PhiFrom + (g.PhiTo - g.PhiFrom) * fr + (g.Rows * g.Cols > 1 ? (rnd.NextDouble() - 0.5) * 7 : 0);
                    double theta = g.ThetaFrom + (g.ThetaTo - g.ThetaFrom) * fc
                                   + (g.Cols > 1 ? (rnd.NextDouble() - 0.5) * 0.6 * (g.ThetaTo - g.ThetaFrom) / (g.Cols - 1) : 0);
                    var (p, nrm) = ScalpPoint(C, R, phi, theta);
                    // Kämmrichtung: entlang des Längengrads vom Scheitel weg, um die Normale gedreht (Sweep)
                    var (pp, _) = ScalpPoint(C, R, phi + 1, theta);
                    var comb = pp - p; comb.Normalize();
                    double turn = g.Sweep + (g.Scatter > 0 ? (rnd.NextDouble() * 2 - 1) * g.Scatter * (0.5 + mess) : 0);
                    if (turn != 0) comb = RotateAround(comb, nrm, -turn);
                    var dir = comb + nrm * (g.Spread + 0.35 * (vol - 1));
                    dir.Normalize();
                    // Strähnen weiter oben laufen erst über den Kopf: entsprechend länger, damit die Spitzen etwa gleich enden
                    double len = g.Length * (g.Scales ? lenK : 1);
                    if (fringe)
                    {
                        // Pony: Weg über die Stirn bis knapp über die Brauen, außen länger (Übergang zu den Seiten)
                        double phiB = Math.Acos(Math.Clamp((browY + 0.006 - C.Y) / R.Y, -0.95, 0.95)) * 180 / Math.PI;
                        double side = Math.Pow(Math.Abs(theta) / 60, 3);
                        len = Math.Max(15, phiB - phi) * Math.PI / 180 * (R.Y + R.Z) / 2 * g.Length * (1 + 0.28 * side) * (0.93 + rnd.NextDouble() * 0.14) / Math.Cos(g.Sweep * 0.6 * Math.PI / 180) / kR;
                    }
                    if (!g.FixedLength) len += (Math.Cos(phi * Math.PI / 180) + 0.25) * R.Y * 1.15;
                    // Anliegen: bis zur breitesten Stelle des Kopfes (nach hinten Gekämmtes über den Scheitel), Pony fast ganz
                    double hugDeg = g.HugAll || fringe ? 400 : g.Spread > 0.3 ? 0 : Math.Abs(Math.Abs(g.Sweep) - 180) < 1 ? phi + 75 : g.FixedLength ? 40 : Math.Max(0, 84 - phi);
                    double hug = Math.Min(hugDeg * Math.PI / 180 * (R.X + R.Y + R.Z) / 3, len * 0.85);
                    AddStrand(p - nrm * 0.005, dir, nrm, g, len, rnd, mess, kR, vol, hug).Layer = layer * 0.0005 + rnd.NextDouble() * 0.0012;
                }
            }
        }

        // ---- Ein gemeinsames Mesh für alle Strähnen (Punkte werden in UpdateHair gesetzt)
        var mesh = new MeshGeometry3D();
        int total = 0;
        foreach (var s in _strands)
        {
            if (s.Hidden) continue;
            int rings = RingCount(s);
            for (int k = 0; k < rings - 1; k++)
                for (int j = 0; j < HairSlices; j++)
                {
                    int a = total + k * HairSlices + j, b = total + k * HairSlices + (j + 1) % HairSlices;
                    int c = a + HairSlices, d = b + HairSlices;
                    // Reihenfolge so, dass die Vorderseite nach außen zeigt (Ring-Ebene: Breite × Dicke, Dicke = Breite × Richtung)
                    mesh.TriangleIndices.Add(a); mesh.TriangleIndices.Add(c); mesh.TriangleIndices.Add(b);
                    mesh.TriangleIndices.Add(b); mesh.TriangleIndices.Add(c); mesh.TriangleIndices.Add(d);
                }
            total += rings * HairSlices;
        }
        for (int i = 0; i < total; i++) { mesh.Positions.Add(new Point3D(0, 1.5, 0)); mesh.Normals.Add(new Vector3D(0, 0, 1)); }
        if (total == 0) return;
        AddPart("head", mesh, MaterialKind.Hair, true, dynamic: true);
        _hairPart = Joints.First(j => j.Id == "head").Parts[^1];
    }

    private Strand AddStrand(Point3D root, Vector3D dir, Vector3D normal, StrandGroup g, double len, Random rnd, double mess, double kR, double vol, double hug = 0)
    {
        var st = new Strand
        {
            Root = root, Dir = dir, Normal = normal, Hug = hug,
            Length = len * kR * (1 + (rnd.NextDouble() - 0.5) * 0.3 * mess),
            Width = g.Width * kR * (0.85 + rnd.NextDouble() * 0.3) * (0.8 + 0.2 * vol),
            Stiffness = g.Stiffness, WindFactor = g.WindFactor * (1 + (rnd.NextDouble() - 0.5) * 0.6 * mess),
            Segments = g.Segments, Phase = rnd.NextDouble() * Math.PI * 2, WindJitter = rnd.NextDouble(),
            Jitter = new Vector3D(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5) * mess
        };
        _strands.Add(st);
        return st;
    }

    /// <summary>Sichtbare Strähne eines Zopfs, die der Leitsträhne mit Abstand folgt.</summary>
    private Strand Follow(Strand guide, double angle, double radius, double width, double reach)
    {
        var st = new Strand { Guide = guide, Angle = angle, Radius = radius, Width = width, Reach = reach, Segments = guide.Segments, Phase = guide.Phase + angle * 0.3 };
        _strands.Add(st);
        return st;
    }

    private const int BraidRings = 84;
    /// <summary>Zwischenpunkte je Abschnitt (Wellen brauchen mehr).</summary>
    private int Sub => HairStyle.Wave > 0 ? 4 : 2;
    private int RingCount(Strand s) => s.Braid >= 0 ? BraidRings + 1 : s.Segments * Sub + 1;

    /// <summary>Haarkappe der Gliederpuppe (Ellipsoid-Kopf ohne Ohren).</summary>
    private static readonly Lazy<HairBase> MannequinHairBase = new(() =>
    {
        var c = new System.Numerics.Vector3(0, 0.11f, 0.01f); var r = new System.Numerics.Vector3(0.085f, 0.115f, 0.10f);
        var line = new[] { (0f, 0.170f), (30f, 0.168f), (55f, 0.140f), (75f, 0.095f), (100f, 0.080f), (130f, 0.055f), (180f, 0.040f) };
        return HairBase.Build(d => c + d / (d / r).Length(), th => HairBase.Lerp(line, th), default, c, 0.128);
    });

    /// <summary>Dutt: gewickelte Kugel mit spiralförmigen Rillen um die Achse n.</summary>
    private static MeshGeometry3D BunMesh(Point3D c, Vector3D n, double r)
    {
        n.Normalize(); var (u, v) = Perp(n);
        const int cols = 72, rows = 36;
        var pts = new List<Point3D>(); var tri = new List<int>();
        for (int i = 0; i <= rows; i++)
            for (int j = 0; j < cols; j++)
            {
                double ph = Math.PI * Math.Clamp((double)i / rows, 0.002, 0.998), th = 2 * Math.PI * j / cols, sp = Math.Sin(ph);
                double g = Math.Abs(Math.Sin(2.5 * th + 7.5 * Math.Cos(ph))); // Wicklung
                double k = r * (1 - 0.13 * (1 - Math.Sqrt(g)) * Math.Min(1, sp * 2.5));
                pts.Add(c + n * (Math.Cos(ph) * k * 0.86) + u * (sp * Math.Cos(th) * k) + v * (sp * Math.Sin(th) * k));
                if (i == rows) continue;
                int a = i * cols + j, b = i * cols + (j + 1) % cols;
                tri.AddRange(new[] { a, a + cols, b, b, a + cols, b + cols });
            }
        // Vorderseite nach außen
        int m = rows / 2 * cols;
        if (Vector3D.DotProduct(Vector3D.CrossProduct(pts[m + cols] - pts[m], pts[m + 1] - pts[m]), pts[m] - c) < 0)
            for (int i = 0; i < tri.Count; i += 3) (tri[i + 1], tri[i + 2]) = (tri[i + 2], tri[i + 1]);
        return MeshFactory.Build(pts, tri);
    }

    private static (Point3D P, Vector3D N) ScalpPoint(Point3D c, Vector3D r, double phiDeg, double thetaDeg)
    {
        double ph = phiDeg * Math.PI / 180, th = thetaDeg * Math.PI / 180;
        var d = new Vector3D(Math.Sin(ph) * Math.Sin(th), Math.Cos(ph), Math.Sin(ph) * Math.Cos(th));
        var p = c + new Vector3D(r.X * d.X, r.Y * d.Y, r.Z * d.Z);
        var n = new Vector3D(d.X / r.X, d.Y / r.Y, d.Z / r.Z);
        n.Normalize();
        return (p, n);
    }

    private static Vector3D RotateAround(Vector3D v, Vector3D axis, double deg)
    {
        var m = Matrix3D.Identity;
        m.Rotate(new Quaternion(axis, deg));
        return m.Transform(v);
    }

    private static (Vector3D U, Vector3D V) Perp(Vector3D d)
    {
        var u = Vector3D.CrossProduct(d, Math.Abs(d.Y) < 0.9 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0));
        u.Normalize();
        var v = Vector3D.CrossProduct(d, u);
        return (u, v);
    }

    // ------------------------------------------------------------------ Kollision

    /// <summary>Elliptische Kapsel im System eines Gelenks: Achse entlang lokal Y von Center+ya bis Center+yb, Radien rx/ry/rz.</summary>
    private readonly record struct Collider(Matrix3D ToLocal, Matrix3D ToWorld, Point3D Center, double Ya, double Yb, double Rx, double Ry, double Rz);

    private List<Collider> HairColliders(double margin)
    {
        var list = new List<Collider>();
        void Add(Joint j, Vector3D scale, Point3D c, double ya, double yb, double rx, double ry, double rz)
        {
            var w = Matrix3D.Identity; w.Scale(scale); w.Append(j.World);
            var inv = w; if (!inv.HasInverse) return; inv.Invert();
            list.Add(new Collider(inv, w, c, ya, yb, rx + margin, ry + margin, rz + margin));
        }
        var head = this["head"];
        double us = head.UniformScale;
        var (C, R) = ScalpOf();
        Add(head, new Vector3D(us, us, us), C, 0, 0, R.X * 1.02, R.Y * 1.02, R.Z * 1.02);
        bool sc = Style.IsSculpted(), fem = Style.IsFemale();
        var neck = this["neck"];
        Add(neck, neck.SegScale, new Point3D(0, 0.03, 0.005), -0.05, 0.05, 0.05, 0.05, 0.05);
        var chest = this["chest"];
        Add(chest, chest.SegScale, new Point3D(0, 0.14, sc ? -0.012 : 0), -0.12, 0.1, sc ? 0.148 : 0.165, 0.1, 0.1);
        if (sc && fem) // Brust: lange Strähnen fallen darüber
            foreach (int s in new[] { 1, -1 }) Add(chest, chest.SegScale, new Point3D(s * 0.068, 0.11, 0.055), 0, 0.02, 0.055, 0.052, 0.052 * Math.Sqrt(Proportions.Bust / 100));
        var spine = this["spine"];
        Add(spine, spine.SegScale, new Point3D(0, 0.08, 0), -0.08, 0.08, 0.14, 0.09, 0.09);
        Add(Root, Root.SegScale, new Point3D(0, -0.02, -0.01), -0.05, 0.05, 0.16, 0.1, 0.105);
        foreach (var sfx in new[] { "_l", "_r" })
        {
            var sh = this["shoulder" + sfx];
            Add(sh, sh.SegScale, new Point3D(0, -0.13, 0), -0.13, 0.13, 0.05, 0.05, 0.05);
        }
        return list;
    }

    private static Point3D Collide(Point3D p, List<Collider> cols)
    {
        foreach (var c in cols)
        {
            var l = c.ToLocal.Transform(p);
            double y = Math.Clamp(l.Y - c.Center.Y, c.Ya, c.Yb);
            var axis = new Point3D(c.Center.X, c.Center.Y + y, c.Center.Z);
            var v = l - axis;
            var s = new Vector3D(v.X / c.Rx, v.Y / c.Ry, v.Z / c.Rz);
            double len = s.Length;
            if (len >= 1) continue;
            if (len < 1e-6) { v = new Vector3D(0, 0, -c.Rz); len = 1; s = new Vector3D(0, 0, -1); }
            p = c.ToWorld.Transform(axis + v / len);
        }
        return p;
    }

    // ------------------------------------------------------------------ Berechnung

    private void UpdateHair()
    {
        if (_hairPart == null || _strands.Count == 0) return;
        var head = this["head"];
        double us = head.UniformScale;
        var hm = Matrix3D.Identity; hm.Scale(new Vector3D(us, us, us)); hm.Append(head.World);
        if (ApplyFrozen(_hairPart, _hairFrozen, hm)) return;
        double world = new Vector3D(hm.M11, hm.M12, hm.M13).Length; // Meter je Kopf-Einheit (mit Körpergröße)
        double vol = HairStyle.Volume / 100;
        var cols = HairColliders(0.004 * world + 0.006 * (vol - 1) * world);

        // Kräfte in Weltkoordinaten: Schwerkraft, Wind (relativ zur Blickrichtung der Figur), Schwung
        var fwd = Root.World.Transform(new Vector3D(0, 0, 1)); fwd.Y = 0;
        if (fwd.LengthSquared < 1e-9) fwd = new Vector3D(0, 0, 1);
        fwd.Normalize();
        var left = Vector3D.CrossProduct(new Vector3D(0, 1, 0), fwd);
        double wa = HairStyle.WindDirection * Math.PI / 180;
        var windDir = -fwd * Math.Cos(wa) + left * Math.Sin(wa);
        double wind = Math.Pow(HairStyle.Wind / 100, 1.35) * 1.6, lift = HairStyle.Lift / 100 * 0.75;
        var up = new Vector3D(0, 1, 0);
        var (sC, sR) = ScalpOf();
        var headCenter = hm.Transform(sC);
        var hmInv = hm; hmInv.Invert();
        double lie = 1 + (0.008 * (0.4 + 0.6 * vol) * 0.9 + 0.0015) / 0.092; // Abstand der anliegenden Haare von der Kopfhaut (relativ)
        // Kopfhaut-Punkt in Richtung des gegebenen Punkts (Anliegen)
        Point3D OnScalp(Point3D w, double layer)
        {
            var l = hmInv.Transform(w); var v = l - sC;
            double k = Math.Sqrt(v.X * v.X / (sR.X * sR.X) + v.Y * v.Y / (sR.Y * sR.Y) + v.Z * v.Z / (sR.Z * sR.Z));
            return k < 1e-9 ? w : hm.Transform(sC + v * ((lie + layer / 0.092) / k));
        }

        int count = _hairPart.Mesh.Positions.Count;
        var pos = new Point3DCollection(count);
        var nrm = new Vector3DCollection(count);
        var pts = new Point3D[32]; var smooth = new List<Point3D>(64);
        var headOnly = cols.Take(1).ToList(); // der Kopf steht vorn: anliegendes Kurzhaar kommt nirgends sonst an
        foreach (var s in _strands)
        {
            var hit = s.Length < 0.16 && s.Hug > s.Length * 0.8 ? headOnly : cols;
            if (s.Guide != null) { WriteFollower(s, world, pos, nrm, smooth); continue; }
            int n = s.Segments;
            if (pts.Length < n + 1) pts = new Point3D[n + 1];
            double seg = s.Length * world / n;
            var p = hm.Transform(s.Root);
            var d = hm.Transform(s.Dir); d.Normalize();
            pts[0] = p;
            for (int i = 1; i <= n; i++)
            {
                double t = (double)i / n;
                var radial = p - headCenter; radial.Y = 0;
                if (radial.LengthSquared > 1e-9) radial.Normalize();
                double gust = wind * s.WindFactor * (0.75 + 0.5 * s.WindJitter);
                var f = new Vector3D(0, -1, 0)
                        + (windDir + up * 0.2) * gust
                        + (up * 1.5 + radial * 0.8) * lift * s.WindFactor
                        + s.Jitter * (0.6 + gust * 0.5);
                // Flattern: seitliche Welle entlang der Strähne, stärker mit Wind und zur Spitze hin
                var side = Vector3D.CrossProduct(d, up);
                if (side.LengthSquared > 1e-9) { side.Normalize(); f += side * Math.Sin(i * 0.9 + s.Phase) * (0.15 + gust * 0.35) * t; }
                double stiff = s.Stiffness * Math.Pow(1 - t, 1.6) + 0.25;
                var nd = d * stiff + f * (0.35 + t);
                nd.Normalize();
                var q = p + nd * seg;
                // Am Kopf anliegen, solange die Strähne noch auf der Kopfhaut verläuft – Wind und Schwung lösen sie davon
                double along = i * seg, hugW = s.Hug * world;
                if (along < hugW)
                {
                    double hold = Math.Clamp(1 - (gust + lift * 2) * 0.4, 0.1, 1) * Math.Clamp((hugW - along) / (0.3 * hugW) + 0.35, 0, 1);
                    q = (Point3D)((Vector3D)q * (1 - hold) + (Vector3D)OnScalp(q, s.Layer) * hold);
                    nd = q - p; if (nd.LengthSquared < 1e-12) nd = d; nd.Normalize();
                    q = p + nd * seg;
                }
                q = Collide(q, hit);
                nd = q - p; if (nd.LengthSquared < 1e-12) nd = d; nd.Normalize();
                q = Collide(p + nd * seg, hit);
                nd = q - p; if (nd.LengthSquared < 1e-12) nd = d; nd.Normalize();
                p += nd * seg;
                d = nd;
                pts[i] = p;
            }
            if (s.Hidden) { s.Pts = pts[..(n + 1)]; continue; }
            Smooth(pts, n, Sub, smooth);
            AddWave(s, world, smooth);
            WriteStrandMesh(s.Width * world, 0.24, true, Vector3D.CrossProduct(hm.Transform(s.Dir), hm.Transform(s.Normal)), world, pos, nrm, smooth);
        }
        // Hilfspunkte (Schatten-Farbverlauf) am Ende erhalten
        int dummies = _hairPart.Mesh.Positions.Count - pos.Count;
        for (int i = 0; i < dummies; i++) { pos.Add(pos.Count > 0 ? pos[0] : new Point3D()); nrm.Add(new Vector3D(0, 0, 1)); }
        var mesh = _hairPart.Mesh;
        mesh.Positions = pos;
        mesh.Normals = nrm;
        _hairFrozen = Capture(mesh, hm);
    }

    /// <summary>Kette glätten (Catmull-Rom, sub Punkte je Abschnitt).</summary>
    private static void Smooth(Point3D[] pts, int n, int sub, List<Point3D> smooth)
    {
        smooth.Clear();
        for (int i = 0; i < n; i++)
        {
            var p0 = (Vector3D)pts[Math.Max(0, i - 1)]; var p1 = (Vector3D)pts[i]; var p2 = (Vector3D)pts[i + 1]; var p3 = (Vector3D)pts[Math.Min(n, i + 2)];
            for (int k = 0; k < sub; k++)
            {
                double t = (double)k / sub;
                smooth.Add((Point3D)(0.5 * (p1 * 2 + (p2 - p0) * t + (p0 * 2 - p1 * 5 + p2 * 4 - p3) * (t * t) + (p1 * 3 - p0 - p2 * 3 + p3) * (t * t * t))));
            }
        }
        smooth.Add(pts[n]);
    }

    /// <summary>Wellen/Locken: seitliche und halb so starke Bewegung nach außen, zur Spitze hin kräftiger; am Kopf anliegendes Haar bleibt glatt.</summary>
    private void AddWave(Strand s, double world, List<Point3D> pts)
    {
        double w = HairStyle.Wave / 100;
        if (w <= 0) return;
        int n = pts.Count; double along = 0;
        var (u, v) = Perp(pts[^1] - pts[0] is { LengthSquared: > 1e-9 } d ? d / d.Length : new Vector3D(0, -1, 0));
        var last = pts[0];
        for (int i = 1; i < n; i++)
        {
            along += (pts[i] - last).Length; last = pts[i];
            double t = Math.Clamp((along - s.Hug * world * 0.75) / (0.10 * world), 0, 1), a = along / (0.085 * world) * 2 * Math.PI + s.Phase, amp = (0.004 + 0.010 * w) * w * world * t * t;
            pts[i] += u * (Math.Sin(a) * amp) + v * (Math.Cos(a) * amp * 0.6);
        }
    }

    /// <summary>Strähne eines Zopfs: Punkte der Leitsträhne, seitlich versetzt (Schweif bauchig, zur Spitze zusammen; geflochten
    /// als drei umeinander laufende Stränge).</summary>
    private void WriteFollower(Strand s, double world, Point3DCollection pos, Vector3DCollection nrm, List<Point3D> smooth)
    {
        var g = s.Guide!.Pts; int gn = g.Length - 1, rings = RingCount(s);
        var line = new List<Point3D>(gn * 6 + 1); Smooth(g, gn, 6, line);
        smooth.Clear();
        var dir = line[1] - line[0]; dir.Normalize();
        var (u, v) = Perp(dir);
        double total = 0; for (int i = 1; i < line.Count; i++) total += (line[i] - line[i - 1]).Length;
        Vector3D first = u;
        for (int k = 0; k < rings; k++)
        {
            double t = (double)k / (rings - 1) * s.Reach, f = t * (line.Count - 1); int i = Math.Min((int)f, line.Count - 2);
            var p = line[i] + (line[i + 1] - line[i]) * (f - i);
            dir = line[i + 1] - line[i]; if (dir.LengthSquared > 1e-14) dir.Normalize();
            u -= dir * Vector3D.DotProduct(u, dir); if (u.LengthSquared < 1e-9) u = Perp(dir).U; u.Normalize(); v = Vector3D.CrossProduct(dir, u);
            if (s.Braid >= 0)
            {
                double a = t * total / (0.078 * world) * 2 * Math.PI + s.Braid * 2 * Math.PI / 3, end = Math.Clamp((0.94 - t) / 0.12, 0, 1), start = Math.Clamp(t / 0.05, 0, 1);
                double A = s.Width * world * 0.62 * end * start * (1 - 0.35 * t);
                p += u * (Math.Sin(a) * A) + v * (Math.Sin(2 * a) * A * 0.42);
            }
            else
            {
                double grow = Math.Clamp(t / 0.28, 0, 1), shrink = Math.Clamp((t - 0.45) / 0.55, 0, 1); grow = grow * (2 - grow);
                double r = s.Radius * world * (0.30 + 0.70 * grow) * (1 - 0.72 * shrink * shrink);
                var o = u * Math.Cos(s.Angle) + v * Math.Sin(s.Angle);
                if (k == 0) first = Vector3D.CrossProduct(dir, o);
                p += o * r;
            }
            smooth.Add(p);
        }
        AddWave(s, world, smooth);
        if (s.Braid >= 0) WriteStrandMesh(s.Width * world, 0.62, false, u, world, pos, nrm, smooth);
        else WriteStrandMesh(s.Width * world, 0.34, false, first, world, pos, nrm, smooth);
    }

    /// <summary>Punktfolge als Büschel ausgeben: gewölbtes Band, am Ansatz schmal, zur Spitze auslaufend.
    /// bend = Band folgt quer der Rundung des Kopfs.</summary>
    private static void WriteStrandMesh(double widthM, double flat, bool bend, Vector3D width, double scale, Point3DCollection pos, Vector3DCollection nrm, List<Point3D> smooth)
    {
        int rings = smooth.Count;
        for (int k = 0; k < rings; k++)
        {
            var dir = k == 0 ? smooth[1] - smooth[0] : k == rings - 1 ? smooth[k] - smooth[k - 1] : smooth[k + 1] - smooth[k - 1];
            if (dir.LengthSquared < 1e-12) dir = new Vector3D(0, -1, 0);
            dir.Normalize();
            // Breitenachse mitführen (ohne Verdrehen), senkrecht zur Richtung halten
            width -= dir * Vector3D.DotProduct(width, dir);
            if (width.LengthSquared < 1e-12) width = Perp(dir).U;
            width.Normalize();
            var thick = Vector3D.CrossProduct(width, dir);
            double t = (double)k / (rings - 1), root = Math.Min(1, t / 0.22), tip = Math.Clamp((t - 0.42) / 0.58, 0, 1);
            double w = widthM * (0.14 + 0.86 * root * (2 - root)) * Math.Pow(Math.Max(0, 1 - Math.Pow(tip, 1.9)), 0.75) / 2;
            double th = Math.Max(w * flat, 0.0008 * scale * (1 - t));
            for (int j = 0; j < HairSlices; j++)
            {
                double a = 2 * Math.PI * j / HairSlices, ca = Math.Cos(a), sa = Math.Sin(a);
                double sag = bend ? w * ca * w * ca / (0.17 * scale) : 0;
                pos.Add(smooth[k] + width * (w * ca) + thick * (th * sa - sag));
                var nn = width * (ca / Math.Max(w, 1e-5)) * (bend ? 1 : 1) + thick * (sa / Math.Max(th, 1e-5));
                if (nn.LengthSquared > 1e-12) nn.Normalize();
                nrm.Add(nn);
            }
        }
    }
}
