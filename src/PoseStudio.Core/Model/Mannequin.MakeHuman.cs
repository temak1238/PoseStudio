using PoseStudio.Geometry;

namespace PoseStudio.Model;

/// <summary>Freie Gewichte je Punkt (MakeHuman-Figur): bis zu 4 Gelenke, Punkt und Normale im Ruhe-System jedes Gelenks.</summary>
internal sealed class GenSkin
{
    public required Joint[] J { get; init; }          // je Punkt 4 Einträge (null = unbenutzt)
    public required double[] W { get; init; }
    public required Point3D[] P { get; init; }
    public required Vector3D[] N { get; init; }
}

/// <summary>Gesichtsform der realistischen und der Anime-Figur.</summary>
public static class FaceKinds
{
    public const string Real = "real", Anime = "anime", None = "none";
    public static readonly (string Id, string Name)[] All = { (Real, "Echtes Gesicht"), (Anime, "Anime-Gesicht") };
    private static readonly (string Id, string Name)[] ForAnime = { (Anime, "Anime-Gesicht"), (None, "Ohne Gesicht (glatter Anzug)") };
    /// <summary>Auswahl je Stil; die erste ist der Standard.</summary>
    public static (string Id, string Name)[] For(FigureStyle s) => s.IsAnime() ? ForAnime : All;
}

public sealed partial class Mannequin
{
    /// <summary>Gelenkabstände des aktuellen Stils (MakeHuman), sonst null = Standardskelett.</summary>
    private Dictionary<string, Vector3D>? _styleOffsets;
    private (Point3D C, Vector3D R)? _mhScalp;
    /// <summary>Ruhe-Ausrichtung (Bind) je Gelenk der MakeHuman-Figur, für das Umrechnen von MakeHuman-Posen.</summary>
    private Dictionary<string, Matrix3D>? _mhBind;
    /// <summary>Haarkappe aus der Kopfoberfläche (Kopf-System) für eigene Zöpfe an der realistischen Figur.</summary>
    private MeshGeometry3D? _mhHairCap;
    private Point3D _mhNose;

    /// <summary>Gesicht der realistischen bzw. Anime-Figur (FaceKinds).</summary>
    public string Face { get; private set; } = FaceKinds.Real;

    public void SetFace(string? face)
    {
        face = face is FaceKinds.Anime or FaceKinds.None ? face : FaceKinds.Real;
        if (face == Face) return;
        Face = face;
        if (Style.IsReal() || Style.IsAnime()) { BuildParts(); UpdateScales(); Update(); }
    }

    /// <summary>Bauart des nahtlosen Körpers.</summary>
    internal SculptKind Build => !Style.IsAnime() ? SculptKind.Human : Face == FaceKinds.None ? SculptKind.Suit : SculptKind.Anime;

    /// <summary>Kopfhaut (Ansatz der Haare, Kollision) im Kopf-System vor der Kopfskalierung.</summary>
    internal (Point3D C, Vector3D R) ScalpOf() =>
        Style.IsReal() && _mhScalp is { } s ? s : BodySculpt.Scalp(Style.IsFemale(), Build);

    /// <summary>Knochenrichtung im eigenen Gelenk-System (Ruhehaltung).</summary>
    private static Vector3D BoneDirLocal(string id) => id switch
    {
        "pelvis" or "spine" or "chest" or "neck" or "head" => new Vector3D(0, 1, 0),
        _ when id.StartsWith("ankle") => new Vector3D(0, -0.35, 1),
        _ => new Vector3D(0, -1, 0)
    };

    /// <summary>Kleinste Drehung, die a auf b dreht.</summary>
    private static Matrix3D Align(Vector3D a, Vector3D b)
    {
        a.Normalize(); b.Normalize();
        var axis = Vector3D.CrossProduct(a, b);
        double dot = Math.Clamp(Vector3D.DotProduct(a, b), -1, 1);
        var m = Matrix3D.Identity;
        if (axis.Length < 1e-9) return m;
        m.Rotate(new Quaternion(axis, Math.Acos(dot) * 180 / Math.PI));
        return m;
    }

    private static Matrix3D Inv(Matrix3D m) { m.Invert(); return m; }

    /// <summary>MakeHuman-Grundkörper mit Geschlecht und Brust aus den Targets, Skelett aus den MakeHuman-Gelenkpunkten,
    /// Gewichte auf unsere Gelenke; der Körper wird je Gelenk in Teile zerlegt (Auswahl, Hervorhebung), die Punkte
    /// bleiben über freie Gewichte verbunden.</summary>
    private void BuildMakeHuman()
    {
        var a = MhAsset.Load();
        int n = a.Count;
        bool female = Style.IsFemale();
        var pos = new Point3D[n];
        for (int i = 0; i < n; i++) pos[i] = new Point3D(a.Pos[i * 3], a.Pos[i * 3 + 1], a.Pos[i * 3 + 2]);
        void Target(string name, double w)
        {
            if (w <= 0 || !a.Targets.TryGetValue(name, out var t)) return;
            for (int k = 0; k < t.Idx.Length; k++)
                pos[t.Idx[k]] += new Vector3D(t.D[k * 3], t.D[k * 3 + 1], t.D[k * 3 + 2]) * w;
        }
        Target(female ? "female" : "male", 1);
        // Körperform-Regler (100 = Standard) → MakeHuman-Formvorgaben, am Ende des Reglerbereichs voll
        var sh = Proportions;
        void Slider(string name, double v, double min, double max, double gain = 1)
        {
            if (v > 100) Target(name + "-incr", gain * Math.Min(1, (v - 100) / (max - 100)));
            else if (v < 100) Target(name + "-decr", gain * Math.Min(1, (100 - v) / (100 - min)));
        }
        if (female)
        {
            Target("bust-max", Math.Clamp((sh.Bust - 100) / 120, 0, 1));
            Target("bust-min", Math.Clamp((100 - sh.Bust) / 70, 0, 1));
        }
        else Slider("measure-bust-circ", sh.Bust, 30, 220);
        Slider("measure-waist-circ", sh.Waist, 70, 140);
        Slider("measure-hips-circ", sh.Hips, 75, 150);
        Slider("buttocks-volume", sh.Glutes, 60, 170);
        Slider("stomach-pregnant", sh.Belly, 70, 180, 0.7);
        Slider("measure-thigh-circ", sh.Thighs, 70, 160);
        Slider("measure-calf-circ", sh.Calves, 70, 160);
        Slider("measure-upperarm-circ", sh.UpperArms, 70, 170);
        for (int i = 0; i < n; i++) pos[i] = new Point3D(pos[i].X * 0.1, pos[i].Y * 0.1, pos[i].Z * 0.1);

        // Gelenkpunkte und Richtungen
        Point3D Mean(int[] idx) { var s = new Vector3D(); foreach (var i in idx) s += (Vector3D)pos[i]; return (Point3D)(s / idx.Length); }
        var jIdx = a.Joints.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        var head = new Dictionary<string, Point3D>(); var tail = new Dictionary<string, Point3D>();
        foreach (var (id, i) in jIdx) { head[id] = Mean(a.Head[i]); tail[id] = Mean(a.Tail[i]); }

        // Gesicht vor dem Skinning umformen (Ruhe-Koordinaten)
        var weights = new (int J, double W)[n][];
        for (int i = 0; i < n; i++)
        {
            var list = new (int, double)[a.WStart[i + 1] - a.WStart[i]];
            for (int k = a.WStart[i]; k < a.WStart[i + 1]; k++) list[k - a.WStart[i]] = (a.WJ[k], a.WW[k]);
            weights[i] = list;
        }
        int headJ = jIdx["head"];
        double HeadW(int i) => weights[i].Where(w => w.J == headJ).Sum(w => w.W);
        var region = new HashSet<int>(); var faceC = new Point3D();
        if (Face == FaceKinds.Anime) (region, faceC) = ShapeFace(a, pos, HeadW);

        // Ruhe-Systeme (Bind) top-down: Eltern-Bind × Ruhe-Ausrichtung, dann kleinste Drehung auf die MakeHuman-Knochenrichtung
        var rot = new Dictionary<string, Matrix3D>();
        _styleOffsets = new Dictionary<string, Vector3D>();
        foreach (var j in Joints)
        {
            if (!head.ContainsKey(j.Id)) continue;
            var rp = j.Parent != null ? rot[j.Parent.Id] : Matrix3D.Identity;
            var rb = j.IsFinger ? j.Rest * rp : rp;
            var d0 = rb.Transform(BoneDirLocal(j.Id));
            var r = rb * Align(d0, tail[j.Id] - head[j.Id]);
            r.OffsetX = r.OffsetY = r.OffsetZ = 0;
            rot[j.Id] = r;
            _styleOffsets[j.Id] = j.Parent == null ? (Vector3D)head[j.Id] : Inv(rp).Transform(head[j.Id] - head[j.Parent.Id]);
        }
        _mhBind = rot;
        Matrix3D BindInv(string id) { var m = rot[id]; m.OffsetX = head[id].X; m.OffsetY = head[id].Y; m.OffsetZ = head[id].Z; return Inv(m); }
        var bindInv = rot.Keys.ToDictionary(k => k, BindInv);
        var jointOf = a.Joints.Select(id => this[id]).ToArray();

        // Normalen auf dem ganzen Körper (Teile bekommen später gleiche Normalen an den Schnittkanten)
        var tris = new List<int>();
        for (int f = 0; f < a.Body.Length; f += 4)
        {
            tris.AddRange(new[] { a.Body[f], a.Body[f + 1], a.Body[f + 2] });
            if (a.Body[f + 3] >= 0) tris.AddRange(new[] { a.Body[f], a.Body[f + 2], a.Body[f + 3] });
        }
        if (region.Count > 0)
        {
            // geglättetes Gesicht: nach innen gefaltete Flächen liegen auf der neuen Oberfläche doppelt (Eigenschatten-Streifen) – weglassen
            var keep = new List<int>(tris.Count);
            for (int t = 0; t < tris.Count; t += 3)
            {
                var p0 = pos[tris[t]];
                var fn = Vector3D.CrossProduct(pos[tris[t + 1]] - p0, pos[tris[t + 2]] - p0);
                bool inside = region.Contains(tris[t]) && region.Contains(tris[t + 1]) && region.Contains(tris[t + 2])
                              && Vector3D.DotProduct(fn, p0 - faceC) < 0;
                if (!inside) keep.AddRange(new[] { tris[t], tris[t + 1], tris[t + 2] });
            }
            tris = keep;
        }
        var nrm = new Vector3D[n];
        for (int t = 0; t < tris.Count; t += 3)
        {
            var p0 = pos[tris[t]];
            var fn = Vector3D.CrossProduct(pos[tris[t + 1]] - p0, pos[tris[t + 2]] - p0);
            // geglättetes Gesicht: nach innen gefaltete Flächen (Mund, Lider, Ohren) zählen nicht – keine Falten-Linien
            if (region.Count > 0 && region.Contains(tris[t]) && Vector3D.DotProduct(fn, p0 - faceC) < 0) continue;
            nrm[tris[t]] += fn; nrm[tris[t + 1]] += fn; nrm[tris[t + 2]] += fn;
        }
        for (int i = 0; i < n; i++)
        {
            if (nrm[i].LengthSquared == 0 && region.Contains(i)) nrm[i] = pos[i] - faceC;
            if (nrm[i].LengthSquared > 0) nrm[i].Normalize();
        }

        // Dreiecke nach überwiegendem Gelenk auf Teile verteilen (Körper und Kleidung)
        Dictionary<int, List<int>> AddSkinned(Point3D[] P, Vector3D[] N, (int J, double W)[][] Wt, List<int> T, MaterialKind kind)
        {
            var byJ = new Dictionary<int, List<int>>();
            for (int t = 0; t < T.Count; t += 3)
            {
                var sum = new Dictionary<int, double>();
                for (int k = 0; k < 3; k++) foreach (var (jj, w) in Wt[T[t + k]]) sum[jj] = (sum.TryGetValue(jj, out var o) ? o : 0) + w;
                int best = sum.Count == 0 ? jIdx["pelvis"] : sum.MaxBy(kv => kv.Value).Key;
                if (!byJ.TryGetValue(best, out var l)) byJ[best] = l = new List<int>();
                l.AddRange(new[] { T[t], T[t + 1], T[t + 2] });
            }
            foreach (var (jj, l) in byJ)
            {
                var map = new Dictionary<int, int>(); var mesh = new MeshGeometry3D(); var src = new List<int>();
                foreach (var v in l)
                {
                    if (!map.TryGetValue(v, out var nv)) { map[v] = nv = mesh.Positions.Count; mesh.Positions.Add(P[v]); mesh.Normals.Add(N[v]); src.Add(v); }
                    mesh.TriangleIndices.Add(nv);
                }
                var part = AddPart(a.Joints[jj], mesh, kind);
                if (kind != MaterialKind.Body) part.TwoSided = true; // Kleidung beidseitig (Flächen teils umgekehrt, Innenseiten)
                // + 2 Hilfspunkte (Eigenschatten) – wie Punkt 0
                int cnt = part.LocalPos.Length;
                var gj = new Joint[cnt * 4]; var gw = new double[cnt * 4]; var gp = new Point3D[cnt * 4]; var gn = new Vector3D[cnt * 4];
                for (int i = 0; i < cnt; i++)
                {
                    int v = src[i < src.Count ? i : 0];
                    var ws = Wt[v].Length > 0 ? Wt[v] : new (int J, double W)[] { (jj, 1.0) };
                    for (int k = 0; k < ws.Length && k < 4; k++)
                    {
                        var jt = jointOf[ws[k].J];
                        var bi = bindInv[jt.Id];
                        gj[i * 4 + k] = jt; gw[i * 4 + k] = ws[k].W;
                        gp[i * 4 + k] = bi.Transform(P[v]); gn[i * 4 + k] = bi.Transform(N[v]);
                    }
                }
                part.Gen = new GenSkin { J = gj, W = gw, P = gp, N = gn };
                part.Transform = Matrix3D.Identity;
            }
            return byJ;
        }

        // Kleidung (MakeHuman-Asset-Packs): verdeckte Körperpunkte ausblenden
        var clothes = ClothesOf().ToList();
        if (clothes.Count > 0)
        {
            var hidden = new HashSet<int>(clothes.SelectMany(c => c.Cloth.Delete));
            var keep = new List<int>(tris.Count);
            for (int t = 0; t < tris.Count; t += 3)
                if (!hidden.Contains(tris[t]) && !hidden.Contains(tris[t + 1]) && !hidden.Contains(tris[t + 2])) keep.AddRange(new[] { tris[t], tris[t + 1], tris[t + 2] });
            tris = keep;
        }
        var zs = clothes.Select(c => c.Cloth.ZDepth).Distinct().OrderBy(z => z).ToList();
        var prepared = clothes.Select(c => (Geo: PrepareCloth(c.Cloth, zs.IndexOf(c.Cloth.ZDepth)), c.Kind)).ToList();
        if (clothes.Count > 0)
        {
            // Haut unter der Kleidung etwas nach innen legen (sonst sticht sie an engen Stellen durch); am Rand weniger
            var under = new HashSet<int>();
            foreach (var (c, _) in clothes)
                for (int i = 0; i < c.Ref.Length; i++) if (c.W[i] > 0.05f) under.Add(a.Nearest != null ? a.Nearest[c.Ref[i]] : c.Ref[i]);
            var edge = new HashSet<int>();
            for (int t = 0; t < tris.Count; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    int u = tris[t + k], v = tris[t + (k + 1) % 3];
                    if (under.Contains(u) != under.Contains(v)) { edge.Add(u); edge.Add(v); }
                }
            foreach (var v in under) pos[v] -= nrm[v] * (edge.Contains(v) ? 0.0012 : 0.003);
        }
        var byJoint = AddSkinned(pos, nrm, weights, tris, MaterialKind.Body);
        foreach (var (geo, kind) in prepared) AddSkinned(geo.P, geo.N, geo.Wt, geo.T, kind);

        (Point3D[] P, Vector3D[] N, (int J, double W)[][] Wt, List<int> T) PrepareCloth(MhCloth c, int layer)
        {
            int cn = c.Count;
            var P = new Point3D[cn]; var Wt = new (int J, double W)[cn][];
            var s3 = new double[3];
            for (int ax = 0; ax < 3; ax++)
            {
                var (ia, ib, d) = c.Scale[ax];
                if (d <= 0) { s3[ax] = 1; continue; }
                var pa = pos[ia]; var pb = pos[ib];
                double dist = ax == 0 ? Math.Abs(pa.X - pb.X) : ax == 1 ? Math.Abs(pa.Y - pb.Y) : Math.Abs(pa.Z - pb.Z);
                s3[ax] = dist / (d * 0.1);
            }
            for (int i = 0; i < cn; i++)
            {
                var acc = new Vector3D(); var wsum = new Dictionary<int, double>();
                for (int k = 0; k < 3; k++)
                {
                    int r = c.Ref[i * 3 + k]; double w = c.W[i * 3 + k];
                    if (w == 0) continue;
                    acc += (Vector3D)pos[r] * w;
                    foreach (var (jj, ww) in weights[r]) wsum[jj] = (wsum.TryGetValue(jj, out var o) ? o : 0) + ww * w;
                }
                acc += new Vector3D(c.Off[i * 3] * 0.1 * s3[0], c.Off[i * 3 + 1] * 0.1 * s3[1], c.Off[i * 3 + 2] * 0.1 * s3[2]);
                P[i] = (Point3D)acc;
                var top = wsum.OrderByDescending(kv => kv.Value).Take(4).ToList(); double sw = top.Sum(kv => kv.Value);
                Wt[i] = top.Select(kv => (kv.Key, kv.Value / sw)).ToArray();
            }
            var T = new List<int>();
            for (int f = 0; f < c.Faces.Length; f += 4)
            {
                T.AddRange(new[] { c.Faces[f], c.Faces[f + 1], c.Faces[f + 2] });
                if (c.Faces[f + 3] >= 0) T.AddRange(new[] { c.Faces[f], c.Faces[f + 2], c.Faces[f + 3] });
            }
            var N = new Vector3D[cn];
            for (int t = 0; t < T.Count; t += 3)
            {
                var p0 = P[T[t]];
                var fn = Vector3D.CrossProduct(P[T[t + 1]] - p0, P[T[t + 2]] - p0);
                N[T[t]] += fn; N[T[t + 1]] += fn; N[T[t + 2]] += fn;
            }
            for (int i = 0; i < cn; i++) { if (N[i].LengthSquared > 0) N[i].Normalize(); P[i] += N[i] * (0.0007 * layer); } // Lagen leicht übereinander
            return (P, N, Wt, T);
        }

        // Kopf-System: Augen, Anime-Gesicht, Nase, Kopfhaut
        var hb = bindInv["head"];
        Point3D H(Point3D p) => hb.Transform(p);
        var headTris = byJoint.TryGetValue(headJ, out var ht) ? ht : new List<int>();
        var headMesh = new MeshGeometry3D();
        foreach (var v in headTris) { headMesh.Positions.Add(H(pos[v])); headMesh.TriangleIndices.Add(headMesh.Positions.Count - 1); }
        var eyeC = new Dictionary<int, Point3D>();
        foreach (var (side, faces) in new[] { (1, a.EyeL), (-1, a.EyeR) })
        {
            var em = new MeshGeometry3D(); var emap = new Dictionary<int, int>();
            var c = new Vector3D();
            foreach (var v in faces.Where(v => v >= 0).Distinct()) c += (Vector3D)H(pos[v]);
            eyeC[side] = (Point3D)(c / faces.Where(v => v >= 0).Distinct().Count());
            if (Face == FaceKinds.Anime) continue;
            for (int f = 0; f < faces.Length; f += 4)
                foreach (var v in faces[f + 3] >= 0 ? new[] { faces[f], faces[f + 1], faces[f + 2], faces[f], faces[f + 2], faces[f + 3] } : new[] { faces[f], faces[f + 1], faces[f + 2] })
                {
                    if (!emap.TryGetValue(v, out var nv)) { emap[v] = nv = em.Positions.Count; em.Positions.Add(H(pos[v])); }
                    em.TriangleIndices.Add(nv);
                }
            var eye = MeshFactory.Build(em.Positions.ToList(), em.TriangleIndices.ToList());
            AddPart("head", eye, MaterialKind.EyeWhite, true);
            var ec = eyeC[side];
            double r = eye.Bounds.SizeX / 2;
            var iris = BodyBuilder.Decals.Of(eye);
            AddPart("head", iris.Ellipse(ec.X, ec.Y, r * 0.52, r * 0.52, 0, 0.0004), MaterialKind.Iris, true);
        }
        if (Face == FaceKinds.Anime) BuildAnimeFace(headMesh, eyeC, female);
        _mhHairCap = HairCap(a, headTris, pos, nrm, H, hb, eyeC);
        _mhNose = headMesh.Positions.Count > 0 ? headMesh.Positions.Where(p => Math.Abs(p.X) < 0.01).MaxBy(p => p.Z) : new Point3D(0, 0.08, 0.1);

        // Kopfhaut: Ellipsoid über dem Schädel (oberhalb der Augen)
        double eyeY = (eyeC[1].Y + eyeC[-1].Y) / 2;
        var cran = headMesh.Positions.Where(p => p.Y > eyeY + 0.02).ToList();
        if (cran.Count > 10)
        {
            double top = cran.Max(p => p.Y), ry = top - (eyeY - 0.025), cy = top - ry;
            double rx = cran.Max(p => Math.Abs(p.X)) * 1.04;
            double z0 = cran.Min(p => p.Z), z1 = cran.Max(p => p.Z);
            _mhScalp = (new Point3D(0, cy, (z0 + z1) / 2), new Vector3D(rx * 1.03, ry * 1.09, (z1 - z0) / 2 * 1.07));
        }
    }

    /// <summary>Anime-Gesicht vorbereiten – Gesicht glätten: Die Kopfoberfläche wird um einen Punkt im Kopf als Abstand je Richtung beschrieben und
    /// dieser Abstand über benachbarte Richtungen gemittelt (Gauß, Breite sigma). Schmale Formen wie Nase, Lippen,
    /// Augenhöhlen und Ohren verschwinden, die große Eiform von Schädel, Wangen und Kinn bleibt.
    /// Anime: schmalere Mittelung (weiche Reste von Kinn und Wangen) und etwas schmaleres Kinn.</summary>
    private static (HashSet<int> Region, Point3D Center) ShapeFace(MhAsset a, Point3D[] pos, Func<int, double> headW)
    {
        int n = pos.Length;
        var used = new bool[n];
        foreach (var v in a.Body) if (v >= 0) used[v] = true;
        Point3D EyeMean(int[] f) { var s = new Vector3D(); int c = 0; foreach (var v in f) if (v >= 0) { s += (Vector3D)pos[v]; c++; } return (Point3D)(s / c); }
        var el = EyeMean(a.EyeL); var er = EyeMean(a.EyeR);
        double eyeY = (el.Y + er.Y) / 2, eyeZ = (el.Z + er.Z) / 2;
        var c0 = new Point3D(0, eyeY - 0.012, eyeZ - 0.09);
        var idx = Enumerable.Range(0, n).Where(i => used[i] && headW(i) > 0.3).ToArray();
        var dir = new Vector3D[idx.Length]; var r = new double[idx.Length];
        for (int k = 0; k < idx.Length; k++) { var d = pos[idx[k]] - c0; r[k] = d.Length; d.Normalize(); dir[k] = d; }
        double sigma = 0.22, inv = 1 / (sigma * sigma);
        // geglätteter Abstand je Richtung (Gauß über die ursprünglichen Abstände)
        double Field(Vector3D d)
        {
            double sw = 0, sr = 0;
            for (int q = 0; q < idx.Length; q++)
            {
                double dot = Vector3D.DotProduct(d, dir[q]);
                if (dot < 0.6) continue;
                double g = Math.Exp(-(1 - dot) * inv);
                sw += g; sr += g * r[q];
            }
            double rr = sr / sw;
            // Kinn und Unterkiefer etwas zurück und schmaler, weich nach hinten und oben auslaufend
            {
                double down = Math.Clamp((-d.Y - 0.05) / 0.5, 0, 1), front = Math.Clamp((d.Z + 0.2) / 0.6, 0, 1);
                rr *= 1 - 0.07 * down * down * (3 - 2 * down) * front * front * (3 - 2 * front);
            }
            return rr;
        }
        void Project()
        {
            var res = new Point3D[idx.Length];
            System.Threading.Tasks.Parallel.For(0, idx.Length, k =>
            {
                double m = Mask(headW(idx[k]));
                var d = pos[idx[k]] - c0; double r0 = d.Length; d.Normalize();
                res[k] = m <= 0 ? pos[idx[k]] : c0 + d * (m * Field(d) + (1 - m) * r0);
            });
            for (int k = 0; k < idx.Length; k++) pos[idx[k]] = res[k];
        }
        Project();

        // Falten (zusammengefallene Ohren, Lidkanten) entspannen, danach wieder genau auf die geglättete Oberfläche
        var nb = new HashSet<int>[n];
        for (int f = 0; f < a.Body.Length; f += 4)
        {
            int c = a.Body[f + 3] >= 0 ? 4 : 3;
            for (int q = 0; q < c; q++)
            {
                int u = a.Body[f + q], v = a.Body[f + (q + 1) % c];
                (nb[u] ??= new()).Add(v); (nb[v] ??= new()).Add(u);
            }
        }
        var tmp = new Point3D[idx.Length];
        for (int it = 0; it < 12; it++)
        {
            for (int k = 0; k < idx.Length; k++)
            {
                int i = idx[k]; double m = Mask(headW(i));
                var sum = new Vector3D(); foreach (var q in nb[i]) sum += (Vector3D)pos[q];
                tmp[k] = pos[i] + ((Point3D)(sum / nb[i].Count) - pos[i]) * (0.5 * m);
            }
            for (int k = 0; k < idx.Length; k++) pos[idx[k]] = tmp[k];
        }
        Project();

        return (idx.Where(i => Mask(headW(i)) > 0).ToHashSet(), c0);

        // weicher Übergang zum Hals: voll erst bei fast reinem Kopfgewicht
        static double Mask(double w) { double t = Math.Clamp((w - 0.3) / 0.65, 0, 1); return t * t * (3 - 2 * t); }
    }

    /// <summary>Haarkappe: Kopfflächen oberhalb des Haaransatzes (vorne Stirn, seitlich über den Ohren, hinten Nacken),
    /// 5 mm nach außen versetzt – liegt glatt am Kopf wie zurückgekämmtes Haar.</summary>
    private static MeshGeometry3D? HairCap(MhAsset a, List<int> headTris, Point3D[] pos, Vector3D[] nrm, Func<Point3D, Point3D> H, Matrix3D hb, Dictionary<int, Point3D> eyeC)
    {
        if (headTris.Count == 0) return null;
        double eyeY = (eyeC[1].Y + eyeC[-1].Y) / 2, eyeZ = (eyeC[1].Z + eyeC[-1].Z) / 2, cz = eyeZ - 0.085;
        bool In(Point3D p)
        {
            double th = Math.Abs(Math.Atan2(p.X, p.Z - cz)) * 180 / Math.PI; // 0 vorne, 180 hinten
            double line = th < 90 ? eyeY + 0.036 - 0.022 * Math.Pow(th / 90, 1.5) : eyeY + 0.014 - 0.08 * Math.Pow((th - 90) / 90, 1.3);
            return p.Y > line;
        }
        // ganze Vierecke über ihren Mittelpunkt wählen (glatterer Haaransatz als einzelne Dreiecke)
        var head = new HashSet<int>(headTris);
        var faces = new List<int[]>(); var outside = new HashSet<int>();
        for (int f = 0; f < a.Body.Length; f += 4)
        {
            var q = a.Body[f + 3] >= 0 ? new[] { a.Body[f], a.Body[f + 1], a.Body[f + 2], a.Body[f + 3] } : new[] { a.Body[f], a.Body[f + 1], a.Body[f + 2] };
            if (!q.All(head.Contains)) continue;
            var c = new Vector3D(); foreach (var v in q) c += (Vector3D)H(pos[v]);
            if (In((Point3D)(c / q.Length))) faces.Add(q); else foreach (var v in q) outside.Add(v);
        }
        var map = new Dictionary<int, int>(); var mesh = new MeshGeometry3D();
        int Vtx(int v)
        {
            if (map.TryGetValue(v, out var nv)) return nv;
            var n = hb.Transform(nrm[v]); n.Normalize();
            map[v] = nv = mesh.Positions.Count;
            mesh.Positions.Add(H(pos[v]) + n * (outside.Contains(v) ? 0.0015 : 0.006)); // am Rand flach auslaufen
            mesh.Normals.Add(n);
            return nv;
        }
        foreach (var q in faces)
        {
            int i0 = Vtx(q[0]), i1 = Vtx(q[1]), i2 = Vtx(q[2]);
            mesh.TriangleIndices.Add(i0); mesh.TriangleIndices.Add(i1); mesh.TriangleIndices.Add(i2);
            if (q.Length == 4) { int i3 = Vtx(q[3]); mesh.TriangleIndices.Add(i0); mesh.TriangleIndices.Add(i2); mesh.TriangleIndices.Add(i3); }
        }
        mesh.Freeze();
        return mesh.Positions.Count > 0 ? mesh : null;
    }

    /// <summary>Gezeichnete Anime-Augen, Brauen und Mund auf dem geglätteten Gesicht (Kopf-System).</summary>
    private void BuildAnimeFace(MeshGeometry3D headMesh, Dictionary<int, Point3D> eyeC, bool female)
    {
        var face = BodyBuilder.Decals.Of(headMesh);
        double eh = female ? 1.0 : 0.85;
        foreach (var s in new[] { 1, -1 })
        {
            double ex = eyeC[s].X * 1.05, ey = eyeC[s].Y - 0.003;
            void Add(MeshGeometry3D m, MaterialKind k) => AddPart("head", m, k, true);
            Add(face.Ellipse(ex, ey, 0.0125, 0.0145 * eh, 0, 0.0005), MaterialKind.EyeWhite);
            Add(face.Ellipse(ex - s * 0.0012, ey - 0.0012, 0.0094, 0.0128 * eh, 0, 0.0009), MaterialKind.Iris);
            Add(face.Ellipse(ex + s * 0.0035, ey + 0.0055, 0.0026, 0.0034, 0, 0.0013), MaterialKind.EyeWhite);
            Add(face.Arc(ex, ey - 0.001, 0.0142, 0.0158 * eh, s > 0 ? 8 : 172, s > 0 ? 172 : 8, 0.0032, 0.0014, 0.0012), MaterialKind.Line);
            Add(face.Arc(ex, ey + 0.001, 0.0128, 0.0150 * eh, s > 0 ? -20 : 200, s > 0 ? -60 : 240, 0.0012, 0.0006, 0.0012), MaterialKind.Line);
            Add(face.Arc(ex + s * 0.002, ey + 0.016, 0.017, 0.007, s > 0 ? 25 : 155, s > 0 ? 155 : 25, 0.0018, 0.0009, 0.0008), MaterialKind.Hair);
        }
        double my = (eyeC[1].Y + eyeC[-1].Y) / 2 - 0.047;
        AddPart("head", face.Arc(0, my, 0.0085, 0.0035, 200, 340, 0.0013, 0.0008, 0.0008), MaterialKind.Mouth, true);
    }

    /// <summary>Gewählte MakeHuman-Kleidung mit Material je Bereich.</summary>
    private IEnumerable<(MhCloth Cloth, MaterialKind Kind)> ClothesOf()
    {
        foreach (var (id, kind) in new[] { (Clothing.RealBottom, MaterialKind.ClothBottom), (Clothing.RealLegs, MaterialKind.ClothLegs), (Clothing.RealShoes, MaterialKind.Shoes),
                     (Clothing.RealTop, MaterialKind.ClothTop), (Clothing.RealHat, MaterialKind.ClothHat) })
            if (MhCloth.Find(id) is { } c) yield return (c, kind);
        if (RealMhHair() is { } hair) yield return (hair, MaterialKind.Hair);
    }

    /// <summary>Nur die Drehung einer Matrix (ohne Verschiebung und Skalierung).</summary>
    private static Matrix3D RotOnly(Matrix3D m)
    {
        m.OffsetX = m.OffsetY = m.OffsetZ = 0;
        double sx = new Vector3D(m.M11, m.M12, m.M13).Length, sy = new Vector3D(m.M21, m.M22, m.M23).Length, sz = new Vector3D(m.M31, m.M32, m.M33).Length;
        return new Matrix3D(m.M11 / sx, m.M12 / sx, m.M13 / sx, 0, m.M21 / sy, m.M22 / sy, m.M23 / sy, 0, m.M31 / sz, m.M32 / sz, m.M33 / sz, 0, 0, 0, 0, 1);
    }

    /// <summary>MakeHuman-Pose übernehmen: je Gelenk die Drehung gegenüber der MakeHuman-Ruhelage (Weltsystem, Y oben).
    /// Ziel-Ausrichtung = Bind × Drehung; daraus werden Beugen/Seitlich/Drehen je Gelenk (in Grenzen) gelöst, von der
    /// Wurzel nach außen, jeweils gegen die tatsächlich erreichte Ausrichtung des Elterngelenks. Nur für Stil Realistisch.</summary>
    internal PoseData PoseFromMh(IReadOnlyDictionary<string, Matrix3D> delta)
    {
        if (_mhBind == null) throw new InvalidOperationException("Nur mit der realistischen Figur");
        foreach (var j in Joints) j.BendValue = j.SideValue = j.TwistValue = 0;
        _ikEnabled = false;
        ComputeWorlds();
        foreach (var j in Joints)
        {
            if (!delta.TryGetValue(j.Id, out var d) || !_mhBind.TryGetValue(j.Id, out var b)) continue;
            var target = b * d;
            var wp = j.Parent != null ? RotOnly(j.Parent.World) : Matrix3D.Identity;
            var axes = new[] { j.Bend, j.Side, j.Twist };
            var defs = axes.Where(x => x != null).Select(x => x!).ToArray();
            if (defs.Length == 0) continue;
            double[] Vals(double[] q) { var v = new double[3]; int k = 0; for (int i = 0; i < 3; i++) if (axes[i] != null) v[i] = q[k++]; return v; }
            double[] Res(double[] q)
            {
                var v = Vals(q);
                var m = RotOnly(LocalMatrix(j, v[0], v[1], v[2])) * wp;
                return new[] { m.M11 - target.M11, m.M12 - target.M12, m.M13 - target.M13, m.M21 - target.M21, m.M22 - target.M22, m.M23 - target.M23,
                               m.M31 - target.M31, m.M32 - target.M32, m.M33 - target.M33 };
            }
            // mehrere Startwerte, beste Lösung (Euler-Winkel haben Nebenminima)
            double[]? best = null; double bestE = double.MaxValue;
            foreach (var start in new[] { 0.0, 60, -60 })
            {
                var q = SolveDls(Res, defs.Select(x => Math.Clamp(start, x.Min, x.Max)).ToArray(), defs, 80);
                double e = SqErr(Res(q));
                if (e < bestE) { bestE = e; best = q; }
            }
            var val = Vals(best!);
            j.BendValue = val[0]; j.SideValue = val[1]; j.TwistValue = val[2];
            ComputeWorlds();
        }
        _ikEnabled = true;
        var pose = GetPose();
        Update();
        return pose;
    }

    /// <summary>Skinning mit freien Gewichten: jeder Punkt aus bis zu 4 Gelenken (mit deren Proportionen) gemittelt.</summary>
    private static void ApplyGenSkin(Part p)
    {
        var g = p.Gen!;
        var mesh = p.Mesh;
        int n = g.J.Length / 4;
        var pos = new Point3DCollection(n); var nrm = new Vector3DCollection(n);
        for (int i = 0; i < n; i++)
        {
            var acc = new Vector3D(); var an = new Vector3D();
            for (int k = 0; k < 4; k++)
            {
                var jt = g.J[i * 4 + k];
                if (jt == null) break;
                double w = g.W[i * 4 + k];
                var sc = jt.SegScale;
                var q = g.P[i * 4 + k];
                var nq = g.N[i * 4 + k];
                acc += (Vector3D)jt.World.Transform(new Point3D(q.X * sc.X, q.Y * sc.Y, q.Z * sc.Z)) * w;
                an += jt.World.Transform(new Vector3D(nq.X / sc.X, nq.Y / sc.Y, nq.Z / sc.Z)) * w;
            }
            if (an.LengthSquared > 0) an.Normalize();
            pos.Add((Point3D)acc); nrm.Add(an);
        }
        mesh.Positions = pos;
        mesh.Normals = nrm;
    }
}
