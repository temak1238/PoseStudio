using System.Runtime.CompilerServices;
using PoseStudio.Geometry;

namespace PoseStudio.Model;

/// <summary>Grobe Körperhülle aus Kapseln (Rumpf, Hals, Kopf, Arme, Hände, Beine, Füße) für die Selbstkollision beim Ziehen.
/// Die Radien werden aus dem Netz der Figur gemessen (passen damit zu Stil, Körperform und Größe); die Lage folgt den
/// Gelenken – eine Prüfung braucht nur die Gelenklagen (UpdateJoints), keine Hautberechnung.</summary>
public sealed class BodyCollider
{
    private enum Group { Torso, Neck, Head, ArmL, ArmR, LegL, LegR }

    /// <summary>Kapsel: Strecke A–B (je als Punkt im System eines Gelenks) mit Radius.</summary>
    private sealed record Capsule(string Name, Group Group, Joint JA, Point3D A, Joint JB, Point3D B, double Radius);

    private readonly List<Capsule> _caps = new();
    private readonly List<(int I, int K)> _pairs = new();
    private readonly long _key;

    private static readonly ConditionalWeakTable<Mannequin, BodyCollider> Cache = new();

    /// <summary>Hülle der Figur (neu gemessen, wenn sich die Teile geändert haben).</summary>
    public static BodyCollider For(Mannequin m)
    {
        long key = Key(m);
        if (Cache.TryGetValue(m, out var c) && c._key == key) return c;
        c = new BodyCollider(m, key);
        Cache.AddOrUpdate(m, c);
        return c;
    }

    private static long Key(Mannequin m) => m.PartsVersion * 1_000_003L + (long)Math.Round(m.Proportions.HeightCm * 10) + (long)m.Style * 7919;

    private BodyCollider(Mannequin m, long key)
    {
        _key = key;
        Joint? J(string id) => m.Joints.FirstOrDefault(j => j.Id == id);
        var origin = new Point3D(0, 0, 0);
        double height = Math.Max(0.5, m.ComputeMaxY() - m.ComputeMinY());

        // Weltpunkte der Körperteile je Gelenk (ohne Kleidung, Haare, Augen …)
        var pts = new Dictionary<Joint, List<Point3D>>();
        foreach (var p in m.Parts)
        {
            if (p.Kind is not (MaterialKind.Body or MaterialKind.Joint)) continue;
            if (!pts.TryGetValue(p.Joint, out var list)) pts[p.Joint] = list = new();
            var pos = p.Mesh.Positions; var t = p.Transform;
            int step = Math.Max(1, pos.Count / 400);
            for (int i = 0; i < pos.Count; i += step) list.Add(t.Transform(pos[i]));
        }

        double Radius(Joint j, Point3D a, Point3D b, double quantile, double fallback)
        {
            if (!pts.TryGetValue(j, out var list) || list.Count < 8) return fallback * height;
            // nur der mittlere Abschnitt des Knochens zählt – an den Enden hängen Gelenkbereiche (Gesäß, Schulter, Knie)
            var ab = b - a; double l2 = Math.Max(1e-9, ab.LengthSquared);
            var mid = list.Where(q => { double t = Vector3D.DotProduct(q - a, ab) / l2; return t > 0.2 && t < 0.85; }).ToList();
            if (mid.Count >= 8) list = mid;
            var d = list.Select(q => SegmentDistance(q, a, b)).OrderBy(x => x).ToList();
            return Math.Clamp(d[(int)(quantile * (d.Count - 1))], 0.01 * height, 0.2 * height);
        }

        Point3D W(Joint j, Point3D local) => j.World.Transform(local);
        Point3D Local(Joint j, Point3D world) { var inv = j.World; inv.Invert(); return inv.Transform(world); }

        void Seg(string name, Group g, Joint? ja, Joint? jb, double q, double fallback)
        {
            if (ja == null || jb == null) return;
            var a = W(ja, origin); var b = W(jb, origin);
            _caps.Add(new Capsule(name, g, ja, origin, jb, origin, Radius(ja, a, b, q, fallback)));
        }

        // Rumpf: Radius = halbe Tiefe (vorn–hinten), nicht die Breite – sonst stoßen Hände vor dem Bauch viel zu früh an
        var pelvisJ = J("pelvis");
        var fwd = pelvisJ != null ? pelvisJ.World.Transform(new Vector3D(0, 0, 1)) : new Vector3D(0, 0, 1);
        if (fwd.LengthSquared > 1e-9) fwd.Normalize();
        void Torso(string name, Joint? ja, Joint? jb, double fallback)
        {
            if (ja == null || jb == null) return;
            var a = W(ja, origin); var b = W(jb, origin);
            double r = fallback * height;
            if (pts.TryGetValue(ja, out var list) && list.Count >= 8)
            {
                var d = list.Select(q => Math.Abs(Vector3D.DotProduct(q - ClosestOnSegment(q, a, b), fwd))).OrderBy(x => x).ToList();
                r = Math.Clamp(d[(int)(0.85 * (d.Count - 1))], 0.03 * height, 0.12 * height);
            }
            _caps.Add(new Capsule(name, Group.Torso, ja, origin, jb, origin, r));
        }

        // Rumpf (eher knapp, damit Arme vor dem Bauch nicht zu früh anstoßen)
        Torso("Becken", J("pelvis"), J("spine"), 0.06);
        Torso("Bauch", J("spine"), J("chest"), 0.055);
        Torso("Brust", J("chest"), J("neck"), 0.06);
        Seg("Hals", Group.Neck, J("neck"), J("head"), 0.45, 0.03);
        // Kopf als Kugel um den Schwerpunkt der Kopfpunkte
        if (J("head") is { } head)
        {
            var c = pts.TryGetValue(head, out var hl) && hl.Count > 8
                ? new Point3D(hl.Average(q => q.X), hl.Average(q => q.Y), hl.Average(q => q.Z))
                : W(head, new Point3D(0, 0.1, 0));
            double r = hl != null && hl.Count > 8 ? hl.Select(q => (q - c).Length).OrderBy(x => x).ElementAt((int)(0.45 * (hl.Count - 1))) : 0.06 * height;
            var lc = Local(head, c);
            _caps.Add(new Capsule("Kopf", Group.Head, head, lc, head, lc, Math.Clamp(r, 0.03 * height, 0.12 * height)));
        }
        foreach (var (s, armG, legG) in new[] { ("_l", Group.ArmL, Group.LegL), ("_r", Group.ArmR, Group.LegR) })
        {
            Seg("Oberarm" + s, armG, J("shoulder" + s), J("elbow" + s), 0.5, 0.03);
            Seg("Unterarm" + s, armG, J("elbow" + s), J("wrist" + s), 0.5, 0.025);
            if (J("wrist" + s) is { } w)
            {
                // Hand: vom Handgelenk zu den Fingeransätzen (verlängert), sonst Richtung Fingerspitzen
                var fingers = m.Joints.Where(f => f.IsFinger && ReferenceEquals(f.Parent, w)).ToList();
                var end = fingers.Count > 0
                    ? Local(w, W(w, origin) + (new Point3D(fingers.Average(f => W(f, origin).X), fingers.Average(f => W(f, origin).Y), fingers.Average(f => W(f, origin).Z)) - W(w, origin)) * 1.5)
                    : new Point3D(0, -0.12, 0);
                double hr = Math.Clamp(0.022 * height, 0.012, 0.05);
                _caps.Add(new Capsule("Hand" + s, armG, w, new Point3D(0, 0, 0), w, end, hr));
            }
            Seg("Oberschenkel" + s, legG, J("hip" + s), J("knee" + s), 0.7, 0.05);
            Seg("Unterschenkel" + s, legG, J("knee" + s), J("ankle" + s), 0.75, 0.035);
            if (J("ankle" + s) is { } an)
                _caps.Add(new Capsule("Fuß" + s, legG, an, new Point3D(0, -0.03, 0.02), an, new Point3D(0, -0.04, 0.15), Math.Clamp(0.025 * height, 0.015, 0.05)));
        }

        // Prüfpaare: Gliedmaßen gegen Rumpf, Kopf und andere Gliedmaßen; direkt verbundene Teile ausgenommen
        for (int i = 0; i < _caps.Count; i++)
            for (int k = i + 1; k < _caps.Count; k++)
                if (Checks(_caps[i], _caps[k])) _pairs.Add((i, k));
    }

    private static bool Checks(Capsule a, Capsule b)
    {
        if (a.Group == b.Group) return false;                          // innerhalb eines Arms/Beins/des Rumpfs nicht
        bool limbA = a.Group >= Group.ArmL, limbB = b.Group >= Group.ArmL;
        if (!limbA && !limbB) return false;                           // Rumpf/Hals/Kopf untereinander nicht
        static bool Attached(Capsule limb, Capsule body) =>
            (limb.Name.StartsWith("Oberarm") && body.Name is "Brust" or "Hals") ||
            (limb.Name.StartsWith("Oberschenkel") && body.Name is "Becken");
        if (Attached(a, b) || Attached(b, a)) return false;
        return true;
    }

    private (Point3D A, Point3D B) Ends(Capsule c) => (c.JA.World.Transform(c.A), c.JB.World.Transform(c.B));

    /// <summary>Summe der Eindringtiefen aller Prüfpaare in Metern (0 = keine Überschneidung). Braucht aktuelle Gelenklagen.</summary>
    public double Penetration() => Penetrations().Sum();

    /// <summary>Eindringtiefe je Prüfpaar in Metern (≥ 0).</summary>
    public double[] Penetrations()
    {
        var ends = _caps.Select(Ends).ToArray();
        var res = new double[_pairs.Count];
        for (int n = 0; n < _pairs.Count; n++)
        {
            var (i, k) = _pairs[n];
            double d = SegmentSegmentDistance(ends[i].A, ends[i].B, ends[k].A, ends[k].B);
            res[n] = Math.Max(0, _caps[i].Radius + _caps[k].Radius - d);
        }
        return res;
    }

    /// <summary>True, wenn kein Paar tiefer eindringt als in <paramref name="baseline"/> (+ Toleranz).</summary>
    public bool NoDeeper(double[] baseline, double tolerance = 0.001)
    {
        var now = Penetrations();
        for (int n = 0; n < now.Length; n++)
        {
            // leichte Berührung ist erlaubt (Haut gibt nach)
            var (i, k) = _pairs[n];
            // zwischen zwei Gliedmaßen weniger (Beine/Arme sollen sich nur berühren), am Rumpf mehr (weiches Gewebe)
            bool limbs = _caps[i].Group >= Group.ArmL && _caps[k].Group >= Group.ArmL;
            double soft = (limbs ? 0.15 : 0.3) * (_caps[i].Radius + _caps[k].Radius);
            // Toleranz nur bis zur Berührungsgrenze – sonst wandert ein Paar Schritt für Schritt tiefer
            double allowed = baseline[n] > soft ? baseline[n] + 1e-5 : soft + tolerance;
            if (now[n] > allowed) return false;
        }
        return true;
    }

    /// <summary>Abstand der Hülle eines Körperteils (z. B. Hand) zur nächsten fremden Kapsel einer Gruppe (negativ = steckt darin).</summary>
    public double Clearance(string partName, string otherName)
    {
        var a = _caps.FirstOrDefault(c => c.Name == partName); var b = _caps.FirstOrDefault(c => c.Name == otherName);
        if (a == null || b == null) return double.NaN;
        var ea = Ends(a); var eb = Ends(b);
        return SegmentSegmentDistance(ea.A, ea.B, eb.A, eb.B) - a.Radius - b.Radius;
    }

    /// <summary>Zielpunkt für Hand/Fuß aus dem Körper an die Oberfläche schieben (gegen alles außer dem eigenen Arm/Bein).</summary>
    public Point3D PushOut(Joint end, Point3D target)
    {
        var own = _caps.FirstOrDefault(c => ReferenceEquals(c.JA, end) && (c.Name.StartsWith("Hand") || c.Name.StartsWith("Fuß")));
        if (own == null) return target;
        double r0 = own.Radius;
        for (int iter = 0; iter < 3; iter++)
        {
            bool moved = false;
            foreach (var c in _caps)
            {
                if (c.Group == own.Group) continue;
                var (a, b) = Ends(c);
                var q = ClosestOnSegment(target, a, b);
                var v = target - q;
                double d = v.Length, need = c.Radius + r0;
                if (d >= need) continue;
                if (d < 1e-6) v = new Vector3D(0, 0, 1); else v /= d;
                target = q + v * need;
                moved = true;
            }
            if (!moved) break;
        }
        return target;
    }

    /// <summary>Namen und Radien (für Tests).</summary>
    public IEnumerable<(string Name, double Radius)> Capsules => _caps.Select(c => (c.Name, c.Radius));
    public int PairCount => _pairs.Count;

    // ================================================================= Geometrie

    private static Point3D ClosestOnSegment(Point3D p, Point3D a, Point3D b)
    {
        var ab = b - a;
        double l2 = ab.LengthSquared;
        if (l2 < 1e-12) return a;
        double t = Math.Clamp(Vector3D.DotProduct(p - a, ab) / l2, 0, 1);
        return a + ab * t;
    }

    private static double SegmentDistance(Point3D p, Point3D a, Point3D b) => (p - ClosestOnSegment(p, a, b)).Length;

    /// <summary>Kürzester Abstand zweier Strecken (Ericson, Real-Time Collision Detection 5.1.9).</summary>
    private static double SegmentSegmentDistance(Point3D p1, Point3D q1, Point3D p2, Point3D q2)
    {
        var d1 = q1 - p1; var d2 = q2 - p2; var r = p1 - p2;
        double a = d1.LengthSquared, e = d2.LengthSquared, f = Vector3D.DotProduct(d2, r);
        double s, t;
        if (a <= 1e-12 && e <= 1e-12) return (p1 - p2).Length;
        if (a <= 1e-12) { s = 0; t = Math.Clamp(f / e, 0, 1); }
        else
        {
            double c = Vector3D.DotProduct(d1, r);
            if (e <= 1e-12) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
            else
            {
                double b = Vector3D.DotProduct(d1, d2), denom = a * e - b * b;
                s = denom > 1e-12 ? Math.Clamp((b * f - c * e) / denom, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
                else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0, 1); }
            }
        }
        return ((p1 + d1 * s) - (p2 + d2 * t)).Length;
    }
}
