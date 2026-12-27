using PoseStudio.Geometry;

namespace PoseStudio.Model;

/// <summary>Haut unter der Kleidung der realistischen Figur: findet Stellen, an denen sie durch den Stoff sticht, und legt sie darunter.</summary>
internal sealed class ClothFit
{
    /// <summary>So weit darf die Haut höchstens durchstechen, um noch zum selben Stoff zu gehören, bzw. der Stoff abstehen.</summary>
    private const double Deep = 0.025, Far = 0.03, Cell = 0.02, Block = 0.06;
    /// <summary>Weiter wird kein Hautpunkt verschoben – sonst kämen dünne Körperteile auf der anderen Seite wieder heraus.</summary>
    private const double MaxPush = 0.015;
    private readonly IReadOnlyList<Point3D> _p;
    private readonly IReadOnlyList<int> _t;
    private readonly Dictionary<long, List<int>> _cells = new();
    /// <summary>Grobe Blöcke, in deren Nähe überhaupt Stoff liegt – der größte Teil der Haut scheidet damit sofort aus.</summary>
    private readonly HashSet<long> _near = new();

    public ClothFit(IReadOnlyList<Point3D> points, IReadOnlyList<int> triangles)
    {
        _p = points; _t = triangles; var blocks = new HashSet<(int, int, int)>();
        for (int t = 0; t < _t.Count; t += 3)
        {
            Point3D a = _p[_t[t]], b = _p[_t[t + 1]], c = _p[_t[t + 2]];
            int x0 = At(Math.Min(a.X, Math.Min(b.X, c.X)), Cell), x1 = At(Math.Max(a.X, Math.Max(b.X, c.X)), Cell), y0 = At(Math.Min(a.Y, Math.Min(b.Y, c.Y)), Cell), y1 = At(Math.Max(a.Y, Math.Max(b.Y, c.Y)), Cell),
                z0 = At(Math.Min(a.Z, Math.Min(b.Z, c.Z)), Cell), z1 = At(Math.Max(a.Z, Math.Max(b.Z, c.Z)), Cell);
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
            {
                if (!_cells.TryGetValue(Pack(x, y, z), out var l)) _cells[Pack(x, y, z)] = l = new(8);
                l.Add(t);
            }
            blocks.Add((At(a.X, Block), At(a.Y, Block), At(a.Z, Block)));
        }
        foreach (var (x, y, z) in blocks)
            for (int i = -1; i <= 1; i++) for (int j = -1; j <= 1; j++) for (int k = -1; k <= 1; k++) _near.Add(Pack(x + i, y + j, z + k));
    }

    private static int At(double v, double size) => (int)Math.Floor(v / size);
    private static long Pack(int x, int y, int z) => ((long)(x + 100000) << 40) | ((long)(y + 100000) << 20) | (uint)(z + 100000);
    private static long Key(Point3D p, double size = Cell) => Pack(At(p.X, size), At(p.Y, size), At(p.Z, size));

    /// <summary>Abstand vom Hautpunkt zur äußersten Stofflage entlang der Normalen; negativ = die Haut liegt außen, null = hier ist kein Stoff.</summary>
    public double? Outermost(Point3D p, Vector3D n)
    {
        if (!_near.Contains(Key(p, Block))) return null;
        double best = double.NegativeInfinity;
        long last = -1;
        for (double s = -Deep; s <= Far + 1e-9; s += Cell / 4)
        {
            var key = Key(p + n * s); if (key == last) continue; last = key;
            if (!_cells.TryGetValue(key, out var list)) continue;
            foreach (int t in list)
            {
                var a = _p[_t[t]]; var e1 = _p[_t[t + 1]] - a; var e2 = _p[_t[t + 2]] - a;
                var h = Vector3D.CrossProduct(n, e2); double det = Vector3D.DotProduct(e1, h);
                // nur Stoff, der ungefähr so liegt wie die Haut (nicht Säume und gegenüberliegende Flächen quer dazu)
                if (Math.Abs(det) < 0.25 * Vector3D.CrossProduct(e1, e2).Length || det == 0) continue;
                var d = p - a; double u = Vector3D.DotProduct(d, h) / det; if (u < -1e-6 || u > 1 + 1e-6) continue;
                var q = Vector3D.CrossProduct(d, e1); double v = Vector3D.DotProduct(n, q) / det; if (v < -1e-6 || u + v > 1 + 1e-6) continue;
                double r = Vector3D.DotProduct(e2, q) / det;
                if (r > best && r >= -Deep && r <= Far) best = r;
            }
        }
        return double.IsNegativeInfinity(best) ? null : best;
    }

    /// <summary>Hautpunkte unter den Stoff schieben; geprüft werden Ecken, Kantenmitten und Mitte jedes Hautdreiecks. Was danach noch durchsticht und überwiegend
    /// von Stoff bedeckt ist (Zehen im Strumpf), entfällt. Liefert die verbleibenden Dreiecke.</summary>
    public List<int> Tuck(Point3D[] pos, Vector3D[] nrm, List<int> tris, double gap, Func<int, (Point3D A, Point3D B)?> foot)
    {
        tris = HideFeet(pos, tris, foot);
        var moved = new double[pos.Length];
        var check = Enumerable.Range(0, tris.Count / 3).Where(k => _near.Contains(Key(pos[tris[k * 3]], Block))).ToArray();
        var push = new double[pos.Length]; var mid = new double[tris.Count / 3];
        for (int round = 0; round < 3 && check.Length > 0; round++)
        {
            Array.Clear(push); Array.Clear(mid);
            Parallel.ForEach(check.SelectMany(k => new[] { tris[k * 3], tris[k * 3 + 1], tris[k * 3 + 2] }).Distinct().ToArray(), v => { if (Outermost(pos[v], nrm[v]) is { } d && d < gap) push[v] = gap - d; });
            Parallel.ForEach(check, k => { foreach (var (p, n) in Samples(pos, nrm, tris, k * 3)) if (Outermost(p, n) is { } d && d < gap * 0.5) mid[k] = Math.Max(mid[k], gap * 0.5 - d); });
            foreach (int k in check) if (mid[k] > 0) for (int i = 0; i < 3; i++) push[tris[k * 3 + i]] = Math.Max(push[tris[k * 3 + i]], mid[k]);
            for (int v = 0; v < push.Length; v++)
            {
                if (push[v] <= 0) continue;
                double by = Math.Min(push[v], (foot(v) == null ? MaxPush : 0.008) - moved[v]); if (by <= 0) { push[v] = 0; continue; }
                pos[v] -= nrm[v] * by; moved[v] += by;
            }
            // danach nur noch dort nachsehen, wo sich etwas bewegt hat
            check = check.Where(k => push[tris[k * 3]] > 0 || push[tris[k * 3 + 1]] > 0 || push[tris[k * 3 + 2]] > 0).ToArray();
        }
        var drop = new bool[mid.Length]; // auch Stellen, die am Anschlag stehen
        Parallel.ForEach(Enumerable.Range(0, mid.Length).Where(k => mid[k] > 0 || moved[tris[k * 3]] > 0 || moved[tris[k * 3 + 1]] > 0 || moved[tris[k * 3 + 2]] > 0 || foot(tris[k * 3]) != null).ToArray(), k =>
        {
            int covered = 0; bool through = false;
            foreach (var (p, n) in Samples(pos, nrm, tris, k * 3)) if (Outermost(p, n) is { } d) { covered++; through |= d < 0; }
            drop[k] = through && covered >= 2;
        });
        return Without(tris, drop);
    }

    private static List<int> Without(List<int> tris, bool[] drop)
    {
        if (!drop.Contains(true)) return tris;
        var keep = new List<int>(tris.Count);
        for (int k = 0; k < drop.Length; k++) if (!drop[k]) { keep.Add(tris[k * 3]); keep.Add(tris[k * 3 + 1]); keep.Add(tris[k * 3 + 2]); }
        return keep;
    }

    /// <summary>Füße in Strumpf oder Schuh: Zehen sind zu dünn zum Verschieben. Was von der Fußmitte aus gesehen unter (oder knapp außerhalb von) Stoff liegt, entfällt;
    /// offene Stellen wie der Spann im Ballerina bleiben.</summary>
    private List<int> HideFeet(Point3D[] pos, List<int> tris, Func<int, (Point3D A, Point3D B)?> foot)
    {
        var drop = new bool[tris.Count / 3];
        Parallel.For(0, drop.Length, k =>
        {
            for (int i = 0; i < 3; i++)
            {
                int v = tris[k * 3 + i]; if (foot(v) is not { } f) return;
                var ab = f.B - f.A; double t = Math.Clamp(Vector3D.DotProduct(pos[v] - f.A, ab) / ab.LengthSquared, 0, 1);
                var d = pos[v] - (f.A + ab * t); if (d.LengthSquared < 1e-10) return; d.Normalize();
                if (Outermost(pos[v], d) == null) return;
            }
            drop[k] = true;
        });
        // zwei Reihen unter dem Rand der Öffnung bleiben, sonst sieht man dort durch den Fuß hindurch
        for (int ring = 0; ring < 2; ring++)
        {
            var open = new HashSet<int>();
            for (int k = 0; k < drop.Length; k++) if (!drop[k]) { open.Add(tris[k * 3]); open.Add(tris[k * 3 + 1]); open.Add(tris[k * 3 + 2]); }
            for (int k = 0; k < drop.Length; k++) if (drop[k] && (open.Contains(tris[k * 3]) || open.Contains(tris[k * 3 + 1]) || open.Contains(tris[k * 3 + 2]))) drop[k] = false;
        }
        return Without(tris, drop);
    }

    private static IEnumerable<(Point3D, Vector3D)> Samples(IReadOnlyList<Point3D> p, IReadOnlyList<Vector3D> n, IReadOnlyList<int> t, int k)
    {
        foreach (var (a, b, c) in new[] { (0.5, 0.5, 0.0), (0.0, 0.5, 0.5), (0.5, 0.0, 0.5), (1 / 3.0, 1 / 3.0, 1 / 3.0) })
        {
            var q = (Point3D)((Vector3D)p[t[k]] * a + (Vector3D)p[t[k + 1]] * b + (Vector3D)p[t[k + 2]] * c);
            var m = n[t[k]] * a + n[t[k + 1]] * b + n[t[k + 2]] * c; if (m.LengthSquared < 1e-12) continue;
            m.Normalize(); yield return (q, m);
        }
    }

    /// <summary>Zahl der Hautdreiecke, die sichtbar durch den Stoff stechen.</summary>
    public int Poking(IReadOnlyList<Point3D> pos, IReadOnlyList<Vector3D> nrm, IReadOnlyList<int> tris)
    {
        int n = 0;
        Parallel.For(0, tris.Count / 3, k => { foreach (var (p, m) in Samples(pos, nrm, tris, k * 3)) if (Outermost(p, m) is < -0.0003) { Interlocked.Increment(ref n); break; } });
        return n;
    }
}
