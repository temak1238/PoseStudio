using PoseStudio.Geometry;
using PoseStudio.Model;

namespace PoseStudio.Rendering;

/// <summary>Treffer eines Bildschirmpunkts auf einer Figur.</summary>
public sealed record PickResult(Mannequin Figure, Joint? Joint, bool IsProp, Point3D Point, double Distance);

/// <summary>Zeigen und Ziehen in der 3D-Ansicht, unabhängig von der Oberfläche (WPF-Maus oder Touch):
/// Bildschirmpunkt ↔ Welt, Treffer auf Figuren, Hand/Fuß per IK führen, Körperteil dem Finger folgen lassen,
/// Figur über den Boden schieben. Bildschirmkoordinaten in Pixeln, Ursprung links oben.</summary>
public sealed class PoseDragger
{
    public required OrbitCamera Camera { get; init; }
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 720;
    /// <summary>Selbstkollision: Arme und Beine gleiten am Körper entlang statt einzutauchen.</summary>
    public bool Collision { get; set; } = true;

    /// <summary>Einen Zieh-Schritt ausführen; mit Kollision wird er nur so weit übernommen, wie die Körperhülle nicht
    /// tiefer eindringt als vorher (Halbierungssuche über die Gelenkwerte). Rechnet nur Gelenke; danach Update aufrufen.</summary>
    public void Step(Mannequin fig, Action step)
    {
        if (!Collision) { step(); fig.UpdateJoints(); return; }
        var col = BodyCollider.For(fig);
        fig.UpdateJoints();
        var p0 = col.Penetrations();
        var before = Snapshot(fig);
        step();
        fig.UpdateJoints();
        var after = Snapshot(fig);
        // auch Zwischenstände prüfen, damit ein großer Schritt nicht durch den Körper hindurchspringt
        double lo = 0, hi = -1;
        foreach (var t in new[] { 0.34, 0.67, 1.0 })
        {
            Apply(fig, before, after, t);
            if (!col.NoDeeper(p0)) { hi = t; break; }
            lo = t;
        }
        if (hi < 0) return;   // alles frei, Endstand ist gesetzt
        for (int i = 0; i < 7; i++)
        {
            double mid = (lo + hi) / 2;
            Apply(fig, before, after, mid);
            if (!col.NoDeeper(p0)) hi = mid; else lo = mid;
        }
        Apply(fig, before, after, lo);
    }

    private static (double B, double S, double T)[] Snapshot(Mannequin m) =>
        m.Joints.Select(j => (j.BendValue, j.SideValue, j.TwistValue)).ToArray();

    private static void Apply(Mannequin m, (double B, double S, double T)[] a, (double B, double S, double T)[] b, double t)
    {
        for (int i = 0; i < m.Joints.Count; i++)
        {
            var j = m.Joints[i];
            j.BendValue = a[i].B + (b[i].B - a[i].B) * t;
            j.SideValue = a[i].S + (b[i].S - a[i].S) * t;
            j.TwistValue = a[i].T + (b[i].T - a[i].T) * t;
        }
        m.UpdateJoints();
    }

    /// <summary>Gelenkwert setzen (Regler), mit Kollision: bleibt am Körper stehen statt hineinzugehen.</summary>
    public void SetAxis(Mannequin fig, Joint j, int axis, double value) => Step(fig, () =>
    {
        if (axis == 0) j.BendValue = value; else if (axis == 1) j.SideValue = value; else j.TwistValue = value;
    });

    /// <summary>Ellbogen/Knie schwenken (Hand/Fuß bleiben stehen), mit Kollision.</summary>
    public void Swivel(Mannequin fig, Joint j, double degrees) => Step(fig, () => fig.SwivelLimb(j, degrees));

    private double Focal => Height / 2 / Math.Tan(Camera.VerticalFov * Math.PI / 360);

    /// <summary>Weltpunkt → Bildschirm.</summary>
    public Point ToScreen(Point3D p)
    {
        var v = p - Camera.Position;
        double z = Math.Max(0.01, Vector3D.DotProduct(v, Camera.LookDirection));
        double f = Focal;
        return new Point(Width / 2 + Vector3D.DotProduct(v, Camera.Right) * f / z, Height / 2 - Vector3D.DotProduct(v, Camera.Up) * f / z);
    }

    /// <summary>Sichtstrahl durch einen Bildschirmpunkt (Richtung nicht normiert, Länge ≥ 1).</summary>
    public (Point3D Origin, Vector3D Dir) Ray(double x, double y)
    {
        double t = Math.Tan(Camera.VerticalFov * Math.PI / 360);
        double nx = (x - Width / 2) / (Height / 2) * t, ny = -(y - Height / 2) / (Height / 2) * t;
        return (Camera.Position, Camera.LookDirection + Camera.Right * nx + Camera.Up * ny);
    }

    /// <summary>Meter je Pixel in der Tiefe des Punkts p.</summary>
    public double MetersPerPixel(Point3D p)
    {
        double z = Math.Max(0.2, Vector3D.DotProduct(p - Camera.Position, Camera.LookDirection));
        return z * Math.Tan(Camera.VerticalFov * Math.PI / 360) * 2 / Math.Max(1, Height);
    }

    /// <summary>Schnittpunkt mit der Bodenebene (y = 0); null, wenn der Strahl über den Horizont zeigt.</summary>
    public Point3D? GroundHit(double x, double y)
    {
        var (o, dir) = Ray(x, y);
        if (dir.Y > -0.02) return null;
        double s = -o.Y / dir.Y;
        if (s <= 0 || s > 80) return null;
        return o + dir * s;
    }

    /// <summary>Vorderster Treffer auf einer der Figuren (einseitige Teile nur von vorn).</summary>
    public PickResult? Pick(IEnumerable<Mannequin> figures, double x, double y)
    {
        var (o, dir) = Ray(x, y);
        PickResult? best = null;
        foreach (var fig in figures)
            foreach (var part in fig.Parts)
            {
                var mesh = part.Mesh;
                var pos = mesh.Positions; var idx = mesh.TriangleIndices;
                // Strahl ins System des Teils (die meisten Teile haben Identität)
                var t = part.Transform;
                Point3D lo = o; Vector3D ld = dir;
                bool identity = t.IsIdentity;
                if (!identity)
                {
                    var inv = t; if (!inv.HasInverse) continue;
                    inv.Invert();
                    lo = inv.Transform(o); ld = inv.Transform(dir);
                }
                // Grober Test gegen die Hülle
                var b = mesh.Bounds;
                if (!RayHitsBox(lo, ld, b)) continue;
                for (int i = 0; i + 2 < idx.Count; i += 3)
                {
                    int i1 = idx[i], i2 = idx[i + 1], i3 = idx[i + 2];
                    if (!Triangle(lo, ld, pos[i1], pos[i2], pos[i3], out double dist, out double u, out double v, out bool front)) continue;
                    if (!front && !part.TwoSided) continue;
                    if (best != null && dist >= best.Distance) continue;
                    double w1 = 1 - u - v;
                    var joint = fig.IsPropPart(part) ? null : fig.JointAt(part, i1, i2, i3, w1, u, v);
                    var hitLocal = lo + ld * dist;
                    best = new PickResult(fig, joint ?? part.Joint, fig.IsPropPart(part), identity ? hitLocal : t.Transform(hitLocal), dist);
                }
            }
        return best;
    }

    /// <summary>Objekt in der Hand mit Fangbereich treffen (für Finger: dünne Klingen/Stäbe sind sonst kaum zu erwischen).
    /// True, wenn ein sichtbarer Punkt des Objekts höchstens <paramref name="tolerancePx"/> vom Zeiger entfernt ist.</summary>
    public bool NearProp(Mannequin fig, double x, double y, double tolerancePx)
    {
        if (!fig.Prop.Active) return false;
        double t2 = tolerancePx * tolerancePx;
        foreach (var part in fig.Parts)
        {
            if (!fig.IsPropPart(part)) continue;
            var pos = part.Mesh.Positions; var t = part.Transform;
            int step = Math.Max(1, pos.Count / 300);
            for (int i = 0; i < pos.Count; i += step)
            {
                var p = ToScreen(t.Transform(pos[i]));
                double dx = p.X - x, dy = p.Y - y;
                if (dx * dx + dy * dy <= t2) return true;
            }
        }
        return false;
    }

    private static bool RayHitsBox(Point3D o, Vector3D d, Rect3D b)
    {
        if (b.IsEmpty) return false;
        double t0 = 0, t1 = double.MaxValue;
        for (int a = 0; a < 3; a++)
        {
            double oo = a == 0 ? o.X : a == 1 ? o.Y : o.Z, dd = a == 0 ? d.X : a == 1 ? d.Y : d.Z;
            double mn = a == 0 ? b.X : a == 1 ? b.Y : b.Z, mx = mn + (a == 0 ? b.SizeX : a == 1 ? b.SizeY : b.SizeZ);
            if (Math.Abs(dd) < 1e-12) { if (oo < mn || oo > mx) return false; continue; }
            double ta = (mn - oo) / dd, tb = (mx - oo) / dd;
            if (ta > tb) (ta, tb) = (tb, ta);
            t0 = Math.Max(t0, ta); t1 = Math.Min(t1, tb);
            if (t0 > t1) return false;
        }
        return true;
    }

    /// <summary>Möller-Trumbore; dist in Vielfachen von d, u/v = Gewichte der Ecken 2 und 3.</summary>
    private static bool Triangle(Point3D o, Vector3D d, Point3D a, Point3D b, Point3D c, out double dist, out double u, out double v, out bool front)
    {
        dist = u = v = 0; front = false;
        var e1 = b - a; var e2 = c - a;
        var p = Vector3D.CrossProduct(d, e2);
        double det = Vector3D.DotProduct(e1, p);
        if (Math.Abs(det) < 1e-14) return false;
        double inv = 1 / det;
        var s = o - a;
        u = Vector3D.DotProduct(s, p) * inv;
        if (u < 0 || u > 1) return false;
        var q = Vector3D.CrossProduct(s, e1);
        v = Vector3D.DotProduct(d, q) * inv;
        if (v < 0 || u + v > 1) return false;
        dist = Vector3D.DotProduct(e2, q) * inv;
        if (dist <= 1e-6) return false;
        front = det > 0;   // gegen den Uhrzeigersinn von der Kamera aus = Vorderseite
        return true;
    }

    // ================================================================= Ziehen

    public static bool IsLimbEnd(Joint j) => j.Id.StartsWith("wrist") || j.Id.StartsWith("ankle");

    /// <summary>Hand/Fuß führen: Zielpunkt folgt dem Zeiger in der Bildebene, Arm bzw. Bein per IK.
    /// <paramref name="targetRel"/> merkt sich das Ziel relativ zur Figur über die Bewegung hinweg (zu Beginn null).</summary>
    public void DragLimbEnd(Mannequin fig, Joint j, double dx, double dy, ref Vector3D? targetRel)
    {
        var root = fig.RootPosition;
        targetRel ??= (Vector3D)j.World.Transform(new Point3D(0, 0, 0)) - root;
        var cur = (Point3D)(targetRel.Value + root);
        double px = MetersPerPixel(cur);
        var target = cur + Camera.Right * dx * px - Camera.Up * dy * px;
        if (Collision) target = BodyCollider.For(fig).PushOut(j, target);   // Ziel an die Körperoberfläche statt hinein
        targetRel = (Vector3D)target - root;
        Step(fig, () => fig.ReachTo(j, target));
    }

    /// <summary>Objekt in der Hand mit dem Zeiger in der Bildebene verschieben (die Arme folgen per Griff-IK).</summary>
    public void DragProp(Mannequin fig, double dx, double dy)
    {
        var p = fig.Prop;
        if (!p.Active) return;
        var pos = fig.PropWorld.Transform(new Point3D(0, 0, 0));
        double px = MetersPerPixel(pos);
        var world = Camera.Right * dx * px - Camera.Up * dy * px;
        var inv = fig.ChestWorld;
        if (!inv.HasInverse) return;
        inv.Invert();
        var local = inv.Transform(world);   // Bewegung im Brustkorb-System (das Objekt hängt am Oberkörper)
        p.X += local.X * 100; p.Y += local.Y * 100; p.Z += local.Z * 100;
        p.Clamp();
        fig.SetProp(p);
    }

    /// <summary>Figur folgt dem Zeiger auf dem Boden (lastGround = vorheriger Bodenpunkt).</summary>
    public void DragFigure(Mannequin fig, double x, double y, ref Point3D? lastGround)
    {
        var hit = GroundHit(x, y);
        if (hit == null || lastGround == null) { lastGround = hit; return; }
        var d = hit.Value - lastGround.Value;
        lastGround = hit;
        var r = fig.RootPosition;
        fig.RootPosition = new Vector3D(r.X + d.X, r.Y, r.Z + d.Z);
    }

    /// <summary>Punkt, der dem Zeiger folgen soll (Ende des Körperteils), im System des Gelenks.</summary>
    public static Point3D ProbePoint(Mannequin fig, Joint j)
    {
        if (j.Parent == null) return new Point3D(0, 0.5, 0);
        if (j.Id == "head") return new Point3D(0, 0.09, 0.35);   // Punkt vor dem Gesicht: der Blick folgt
        var child = fig.Joints.FirstOrDefault(c => ReferenceEquals(c.Parent, j));
        if (child != null) return (Point3D)child.Offset;
        if (j.IsFinger) return new Point3D(0, -0.02, 0);
        return j.Id.StartsWith("ankle") ? new Point3D(0, -0.04, 0.15) : new Point3D(0, -0.15, 0);
    }

    /// <summary>Körperteil so bewegen, dass sein Ende dem Zeiger folgt (gedämpfte kleinste Quadrate über Beugen/Seitlich;
    /// Kopf: Drehen/Nicken) – funktioniert aus jeder Kameraperspektive. Rechnet nur Gelenke; danach Update aufrufen.</summary>
    public void FollowPointer(Mannequin fig, Joint j, double mx, double my)
    {
        var axes = new List<(Func<double> get, Action<double> set, AxisDef def)>();
        if (j.Bend != null) axes.Add((() => j.BendValue, v => j.BendValue = v, j.Bend));
        if (j.Id == "head" && j.Twist != null) axes.Add((() => j.TwistValue, v => j.TwistValue = v, j.Twist));
        else if (j.Side != null) axes.Add((() => j.SideValue, v => j.SideValue = v, j.Side));
        if (axes.Count == 0) return;

        var probe = ProbePoint(fig, j);
        var p0 = ToScreen(j.World.Transform(probe));
        var jac = new (double X, double Y)[axes.Count];
        for (int i = 0; i < axes.Count; i++)
        {
            var (get, set, _) = axes[i];
            double old = get();
            set(old + 1);
            fig.UpdateJoints();
            var p1 = ToScreen(j.World.Transform(probe));
            jac[i] = (p1.X - p0.X, p1.Y - p0.Y);   // Pixel pro Grad
            set(old);
        }
        fig.UpdateJoints();

        static double Dot((double X, double Y) a, (double X, double Y) b) => a.X * b.X + a.Y * b.Y;
        const double damping = 0.3;
        var m = (mx, my);
        double[] delta;
        if (axes.Count == 1) delta = new[] { Dot(jac[0], m) / (Dot(jac[0], jac[0]) + damping) };
        else
        {
            double a = Dot(jac[0], jac[0]) + damping, b = Dot(jac[0], jac[1]), c = Dot(jac[1], jac[1]) + damping;
            double r0 = Dot(jac[0], m), r1 = Dot(jac[1], m);
            double det = a * c - b * b;
            if (Math.Abs(det) < 1e-9) return;
            delta = new[] { (c * r0 - b * r1) / det, (a * r1 - b * r0) / det };
        }
        Step(fig, () =>
        {
            for (int i = 0; i < axes.Count; i++)
            {
                var (get, set, def) = axes[i];
                set(Math.Clamp(get() + Math.Clamp(delta[i], -8, 8), def.Min, def.Max));
            }
        });
    }
}
