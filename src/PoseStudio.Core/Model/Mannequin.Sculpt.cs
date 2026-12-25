using System.Numerics;
using PoseStudio.Geometry;

namespace PoseStudio.Model;

/// <summary>Figuren mit nahtlosem Körper (Mensch, Anime): Haut, Gesicht, Nähte und Kleidung aus <see cref="BodySculpt"/>
/// als Teile je Gelenk mit freien Gewichten anlegen.</summary>
public sealed partial class Mannequin
{
    private BodySculpt? _sculpt;

    private void BuildSculpt()
    {
        var s = _sculpt = BodySculpt.For(Style.IsFemale(), Build, Proportions);
        _styleOffsets = BodySculpt.Offsets(Style.IsFemale());
        bool shoes = Clothing.Shoes != "none";
        AddSculptSkin(s, s.Body, MaterialKind.Body);
        AddSculptSkin(s, s.Chest, MaterialKind.Body);
        AddSculptSkin(s, s.Head, MaterialKind.Body);
        for (int i = 0; i < 2; i++)
        {
            AddSculptSkin(s, s.Hands[i], MaterialKind.Body);
            AddSculptSkin(s, shoes ? s.Sock(i) : s.Feet[i], MaterialKind.Body);
        }
        foreach (var (kind, mesh) in s.Face) AddPart("head", ToMesh(mesh), kind, true);
        foreach (var seam in s.Seams) AddSculptSkin(s, seam, MaterialKind.Seam);
    }

    private static MeshGeometry3D ToMesh(BodySculpt.Skin s)
    {
        var m = new MeshGeometry3D();
        foreach (var p in s.P) m.Positions.Add(new Point3D(p.X, p.Y, p.Z));
        foreach (var n in s.N) m.Normals.Add(new Vector3D(n.X, n.Y, n.Z));
        foreach (var t in s.T) m.TriangleIndices.Add(t);
        return m;
    }

    /// <summary>Hautstück als Teile je Gelenk anlegen (Auswahl, Hervorhebung), mit freien Gewichten.</summary>
    private void AddSculptSkin(BodySculpt s, BodySculpt.Skin skin, MaterialKind kind)
    {
        foreach (var r in skin.Prepared ??= Prepare(s, skin))
        {
            var part = AddPart(r.Joint, r.Mesh, kind);
            if (kind != MaterialKind.Body) part.TwoSided = true;
            var gj = new Joint[r.J.Length];
            for (int i = 0; i < gj.Length; i++) if (r.J[i] != null) gj[i] = this[r.J[i]!];
            part.Gen = new GenSkin { J = gj, W = r.W, P = r.P, N = r.N };
            part.Transform = Matrix3D.Identity;
        }
    }

    /// <summary>Hautstück nach überwiegendem Gelenk aufteilen und Gewichte rechnen (einmal je Hautstück, wird aufgehoben).</summary>
    private static List<BodySculpt.Piece> Prepare(BodySculpt s, BodySculpt.Skin skin)
    {
        int n = skin.P.Count;
        var result = new List<BodySculpt.Piece>();
        if (skin.T.Count == 0) return result;
        var w = new (string J, float W)[n][];
        System.Threading.Tasks.Parallel.For(0, n, () => new List<(string, float)>(12), (i, _, l) => { s.Weights(skin.P[i], l); w[i] = l.ToArray(); return l; }, _ => { });
        var by = new Dictionary<string, List<int>>();
        for (int t = 0; t < skin.T.Count; t += 3)
        {
            // Gelenk mit dem größten Einzelgewicht im Dreieck
            string best = "pelvis"; float bw = 0;
            for (int k = 0; k < 3; k++) foreach (var (j, x) in w[skin.T[t + k]]) if (x > bw) { bw = x; best = j; }
            if (!by.TryGetValue(best, out var list)) by[best] = list = new();
            list.Add(skin.T[t]); list.Add(skin.T[t + 1]); list.Add(skin.T[t + 2]);
        }
        var inv = s.Bind.ToDictionary(b => b.Key, b => { Matrix4x4.Invert(b.Value, out var r); return (M: r, K: 1f / s.LocalScale(b.Key)); });
        foreach (var (joint, tris) in by)
        {
            var map = new Dictionary<int, int>(); var src = new List<int>(); var mesh = new MeshGeometry3D();
            foreach (int v in tris)
            {
                if (!map.TryGetValue(v, out int nv))
                {
                    map[v] = nv = src.Count; src.Add(v);
                    var p = skin.P[v]; var q = skin.N[v];
                    mesh.Positions.Add(new Point3D(p.X, p.Y, p.Z)); mesh.Normals.Add(new Vector3D(q.X, q.Y, q.Z));
                }
                mesh.TriangleIndices.Add(nv);
            }
            int cnt = src.Count + DummyVertices; // Hilfspunkte (Eigenschatten) wie Punkt 0
            var gj = new string?[cnt * 4]; var gw = new double[cnt * 4]; var gp = new Point3D[cnt * 4]; var gn = new Vector3D[cnt * 4];
            for (int i = 0; i < cnt; i++)
            {
                int v = src[i < src.Count ? i : 0];
                for (int k = 0; k < w[v].Length; k++)
                {
                    var (m, sc) = inv[w[v][k].J];
                    var p = System.Numerics.Vector3.Transform(skin.P[v], m) * sc; var q = System.Numerics.Vector3.TransformNormal(skin.N[v], m);
                    gj[i * 4 + k] = w[v][k].J; gw[i * 4 + k] = w[v][k].W;
                    gp[i * 4 + k] = new Point3D(p.X, p.Y, p.Z); gn[i * 4 + k] = new Vector3D(q.X, q.Y, q.Z);
                }
            }
            result.Add(new BodySculpt.Piece(joint, mesh, gj, gw, gp, gn));
        }
        return result;
    }
}
