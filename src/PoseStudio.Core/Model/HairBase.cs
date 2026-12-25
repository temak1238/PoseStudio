using System.Numerics;
using PoseStudio.Geometry;

namespace PoseStudio.Model;

/// <summary>Kopfoberfläche unter den Haaren als Gitter: Spalten rundum (0 = vorne, + = links der Figur), Reihen vom Scheitel
/// bis zum Haaransatz. Daraus entsteht die Haarkappe mit gekämmter Struktur.</summary>
internal sealed class HairBase
{
    public const int Cols = 192, Rows = 44;
    private readonly Vector3[] _p = new Vector3[(Rows + 1) * Cols], _n = new Vector3[(Rows + 1) * Cols];
    public Vector3 Center { get; private init; }
    /// <summary>Höhe der Augenbrauen (dort endet der Pony).</summary>
    public double BrowY { get; private init; }

    /// <summary>Weich interpolierte Höhe aus Stützstellen (Winkel 0–180, beide Seiten gleich).</summary>
    public static float Lerp((float A, float Y)[] line, float theta)
    {
        theta = Math.Abs(theta); if (theta > 180) theta = 360 - theta;
        int i = 0; while (i < line.Length - 2 && theta > line[i + 1].A) i++;
        float t = Math.Clamp((theta - line[i].A) / (line[i + 1].A - line[i].A), 0, 1); t = t * t * (3 - 2 * t);
        return line[i].Y + (line[i + 1].Y - line[i].Y) * t;
    }

    /// <summary>hit: Oberfläche in Richtung vom Mittelpunkt; line: Höhe des Haaransatzes je Winkel (beide vor shift).</summary>
    public static HairBase Build(Func<Vector3, Vector3> hit, Func<float, float> line, Vector3 shift, Vector3 center, double browY)
    {
        var b = new HairBase { Center = center, BrowY = browY };
        static Vector3 Dir(float phi, float th) => new(MathF.Sin(phi) * MathF.Sin(th), MathF.Cos(phi), MathF.Sin(phi) * MathF.Cos(th));
        System.Threading.Tasks.Parallel.For(0, Cols, j =>
        {
            float th = 2 * MathF.PI * (j + 0.5f) / Cols, y = line(th * 180 / MathF.PI), lo = 0.2f, hi = 2.75f;
            for (int i = 0; i < 14; i++) { float m = (lo + hi) / 2; if (hit(Dir(m, th)).Y > y) lo = m; else hi = m; }
            for (int i = 0; i <= Rows; i++)
            {
                float phi = MathF.Max(0.004f, lo * i / Rows); const float e = 0.02f;
                var p = hit(Dir(phi, th));
                var n = Vector3.Cross(hit(Dir(phi + e, th)) - hit(Dir(phi - e, th)), hit(Dir(phi, th + e / MathF.Sin(MathF.Max(phi, 0.1f)))) - hit(Dir(phi, th - e / MathF.Sin(MathF.Max(phi, 0.1f)))));
                n = n.LengthSquared() > 1e-14f ? Vector3.Normalize(n) : Dir(phi, th);
                if (Vector3.Dot(n, Dir(phi, th)) < 0) n = -n;
                b._p[i * Cols + j] = p + shift; b._n[i * Cols + j] = n;
            }
        });
        return b;
    }

    /// <summary>Haarkappe: Dicke wächst vom Ansatz zum Oberkopf; feine Rillen laufen vom Wirbel bzw. zu den Haargummis hin.</summary>
    public MeshGeometry3D Cap(double thickness, IReadOnlyList<Vector3> ties, int seed)
    {
        var pts = new List<Point3D>((Rows + 1) * Cols); var tri = new List<int>();
        for (int i = 0; i <= Rows; i++)
            for (int j = 0; j < Cols; j++)
            {
                var p = _p[i * Cols + j]; var n = _n[i * Cols + j];
                float v = (float)i / Rows, edge = Math.Clamp((1 - v) / 0.22f, 0, 1); edge = MathF.Sqrt(edge * (2 - edge));
                var d = Vector3.Normalize(p - Center);
                float ang, fade;
                if (ties.Count == 0) { ang = 2 * MathF.PI * j / Cols; fade = Math.Clamp(v * 3 - 0.15f, 0, 1); }
                else
                {
                    var tie = ties.Count == 1 ? ties[0] : ties.MinBy(t => (t - d).LengthSquared());
                    var u = Vector3.Normalize(Vector3.Cross(tie, Math.Abs(tie.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)); var w = Vector3.Cross(tie, u);
                    ang = MathF.Atan2(Vector3.Dot(d, w), Vector3.Dot(d, u));
                    fade = Math.Clamp(((d - tie).Length() - 0.12f) * 3f, 0, 1);
                    // Scheitel zwischen zwei Zöpfen
                    if (ties.Count == 2) edge *= 1 - 0.55f * MathF.Exp(-p.X * p.X / (0.0035f * 0.0035f));
                }
                float g = 0.5f * MathF.Abs(MathF.Sin(13 * ang + seed)) + 0.3f * MathF.Abs(MathF.Sin(21 * ang + 1.3f * seed + 0.6f * MathF.Sin(3 * ang))) + 0.2f * MathF.Sin(5 * ang + seed);
                float off = 0.0012f + edge * ((float)thickness * 0.75f + g * fade * 0.0034f);
                var q = p + n * off;
                pts.Add(new Point3D(q.X, q.Y, q.Z));
                if (i < Rows)
                {
                    int a = i * Cols + j, b = i * Cols + (j + 1) % Cols, c = a + Cols, e = b + Cols;
                    tri.AddRange(new[] { a, c, b, b, c, e });
                }
            }
        return MeshFactory.Build(pts, tri);
    }
}
