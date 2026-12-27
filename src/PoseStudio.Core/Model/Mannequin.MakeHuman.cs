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
    /// <summary>Augenfarben: Braun (Standard), Bernstein, Grün, Türkis, Blau, Violett, Rosa, Rot, Grau.</summary>
    public static readonly string[] EyePresets = { "#7C4C30", "#B9801F", "#3F8A4A", "#1F9A95", "#2F6FC4", "#7446B8", "#C9508E", "#B02A2A", "#66707A" };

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
    /// <summary>Kopfoberfläche unter den Haaren (Kopf-System) für die eigenen Strähnen-Frisuren; erst bei Bedarf gerechnet.</summary>
    private Func<HairBase>? _mhHairBase;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(bool, bool), HairBase> MhHairBases = new();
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
        Style.IsReal() && _mhScalp is { } s ? s : Style == FigureStyle.Mannequin ? (new Point3D(0, 0.11, 0.01), new Vector3D(0.085, 0.115, 0.10)) : BodySculpt.Scalp(Style.IsFemale(), Build);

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
        bool anime = Face == FaceKinds.Anime;
        var region = new HashSet<int>(); var covered = new HashSet<int>(); var faceC = new Point3D();
        var animeHead = anime ? BodySculpt.AnimeHeadShape.For(female) : null; var animeAt = new Point3D();
        var realPos = pos; Func<Point3D, double, Point3D>? toAnime = null;
        if (animeHead != null)
        {
            realPos = (Point3D[])pos.Clone();
            (region, covered, faceC, animeAt) = FitAnimeHead(a, pos, HeadW, animeHead);
            toAnime = AnimeWarp(a, realPos, HeadW, animeHead, faceC, female);
        }
        Point3D OnBody(System.Numerics.Vector3 p) => new(animeAt.X + p.X * AnimeHeadScale, animeAt.Y + p.Y * AnimeHeadScale, animeAt.Z + p.Z * AnimeHeadScale);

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
            // Anime-Kopf: nach innen gefaltete Flächen (Mund, Lider, Ohren) liegen doppelt (Eigenschatten-Streifen) – weglassen
            var keep = new List<int>(tris.Count);
            for (int t = 0; t < tris.Count; t += 3)
            {
                var p0 = pos[tris[t]];
                var fn = Vector3D.CrossProduct(pos[tris[t + 1]] - p0, pos[tris[t + 2]] - p0);
                bool inside = region.Contains(tris[t]) && region.Contains(tris[t + 1]) && region.Contains(tris[t + 2])
                              && Vector3D.DotProduct(fn, p0 - faceC) < 0;
                if (inside || covered.Contains(tris[t]) && covered.Contains(tris[t + 1]) && covered.Contains(tris[t + 2])) continue; // innen oder ganz unter dem Anime-Kopf
                keep.AddRange(new[] { tris[t], tris[t + 1], tris[t + 2] });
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
            var hidden = new HashSet<int>(clothes.Where(c => c.Kind != MaterialKind.Shoes).SelectMany(c => c.Cloth.Delete));
            // Schuhe: die Vorgabe reicht bis über den Rand (Spalt an der Ferse) – zwei Reihen stehen lassen, den Rest regelt ClothFit
            var inShoe = new HashSet<int>(clothes.Where(c => c.Kind == MaterialKind.Shoes).SelectMany(c => c.Cloth.Delete));
            for (int ring = 0; ring < 2 && inShoe.Count > 0; ring++)
            {
                var rim = new List<int>();
                for (int t = 0; t < tris.Count; t += 3)
                {
                    int p = tris[t], q = tris[t + 1], r = tris[t + 2];
                    if (!inShoe.Contains(p) || !inShoe.Contains(q) || !inShoe.Contains(r)) { rim.Add(p); rim.Add(q); rim.Add(r); }
                }
                inShoe.ExceptWith(rim);
            }
            hidden.UnionWith(inShoe);
            var keep = new List<int>(tris.Count);
            for (int t = 0; t < tris.Count; t += 3)
                if (!hidden.Contains(tris[t]) && !hidden.Contains(tris[t + 1]) && !hidden.Contains(tris[t + 2])) keep.AddRange(new[] { tris[t], tris[t + 1], tris[t + 2] });
            tris = keep;
        }
        var zs = clothes.Select(c => c.Cloth.ZDepth).Distinct().OrderBy(z => z).ToList();
        var prepared = clothes.Select(c => (Geo: PrepareCloth(c.Cloth, zs.IndexOf(c.Cloth.ZDepth)), c.Kind)).ToList();
        var under = new HashSet<int>();
        if (clothes.Count > 0)
        {
            // Haut unter der Kleidung etwas nach innen legen (sonst sticht sie an engen Stellen durch); am Rand weniger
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
            // das genügt nicht überall (weit oder kantig geschnittene Stücke, Körperform-Regler): übrige Stellen gezielt unter den Stoff legen
            var feet = new Dictionary<int, (Point3D A, Point3D B)>();
            foreach (var id in new[] { "ankle_l", "ankle_r" })
            {
                // Fußachse von der Ferse bis kurz vor die Zehenspitzen
                int j = jIdx[id]; var vs = tris.Distinct().Where(v => weights[v].Any(w => w.J == j && w.W > 0.5)).ToArray(); if (vs.Length == 0) continue;
                double y0 = vs.Min(v => pos[v].Y), z0 = vs.Min(v => pos[v].Z), z1 = vs.Max(v => pos[v].Z);
                double X(double from, double to) => vs.Where(v => pos[v].Z >= from && pos[v].Z <= to).Average(v => pos[v].X);
                var axis = (new Point3D(X(z0, z0 + 0.07), y0 + 0.035, z0 + 0.04), new Point3D(X(z1 - 0.07, z1), y0 + 0.014, z1 - 0.035));
                foreach (int v in vs) feet[v] = axis;
            }
            foreach (var fit in prepared.Where(x => x.Kind is not (MaterialKind.Hair or MaterialKind.ClothHat)).AsParallel().AsOrdered().Select(x => new ClothFit(x.Geo.P, x.Geo.T)).ToList())
                tris = fit.Tuck(pos, nrm, tris, 0.0025, v => feet.TryGetValue(v, out var x) ? x : null);
        }
        var byJoint = AddSkinned(pos, nrm, weights, tris, MaterialKind.Body);
        foreach (var (geo, kind) in prepared) AddSkinned(geo.P, geo.N, geo.Wt, geo.T, kind);

        (Point3D[] P, Vector3D[] N, (int J, double W)[][] Wt, List<int> T) PrepareCloth(MhCloth c, int layer)
        {
            int cn = c.Count;
            var P = new Point3D[cn]; var Wt = new (int J, double W)[cn][];
            bool onHead = toAnime != null && c.Slot is ("hair" or "hat"); var src = onHead ? realPos : pos; // Frisur und Hut: am ursprünglichen Kopf anlegen, dann verformen
            var s3 = new double[3];
            for (int ax = 0; ax < 3; ax++)
            {
                var (ia, ib, d) = c.Scale[ax];
                if (d <= 0) { s3[ax] = 1; continue; }
                var pa = src[ia]; var pb = src[ib];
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
                    acc += (Vector3D)src[r] * w;
                    foreach (var (jj, ww) in weights[r]) wsum[jj] = (wsum.TryGetValue(jj, out var o) ? o : 0) + ww * w;
                }
                acc += new Vector3D(c.Off[i * 3] * 0.1 * s3[0], c.Off[i * 3 + 1] * 0.1 * s3[1], c.Off[i * 3 + 2] * 0.1 * s3[2]);
                P[i] = (Point3D)acc;
                var top = wsum.OrderByDescending(kv => kv.Value).Take(4).ToList(); double sw = top.Sum(kv => kv.Value);
                Wt[i] = top.Select(kv => (kv.Key, kv.Value / sw)).ToArray();
            }
            if (onHead) System.Threading.Tasks.Parallel.For(0, cn, i => P[i] = toAnime!(P[i], c.Slot == "hat" ? 0.0040 : 0.0022));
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
        // Kopf ohne Rücksicht auf Hüte (die blenden Haut aus): alle Flächen mit Kopfgewicht
        var full = new MeshGeometry3D();
        for (int f = 0; f < a.Body.Length; f += 4)
        {
            if (HeadW(a.Body[f]) < 0.2) continue;
            var q = a.Body[f + 3] >= 0 ? new[] { 0, 1, 2, 0, 2, 3 } : new[] { 0, 1, 2 };
            foreach (int k in q) { full.Positions.Add(H(pos[a.Body[f + k]])); full.TriangleIndices.Add(full.Positions.Count - 1); }
        }
        if (anime) headMesh = full;
        else foreach (var v in headTris) { headMesh.Positions.Add(H(pos[v])); headMesh.TriangleIndices.Add(headMesh.Positions.Count - 1); }
        var eyeC = new Dictionary<int, Point3D>();
        foreach (var (side, faces) in new[] { (1, a.EyeL), (-1, a.EyeR) })
        {
            var em = new MeshGeometry3D(); var emap = new Dictionary<int, int>();
            var c = new Vector3D();
            foreach (var v in faces.Where(v => v >= 0).Distinct()) c += (Vector3D)H(pos[v]);
            eyeC[side] = (Point3D)(c / faces.Where(v => v >= 0).Distinct().Count());
            if (anime) { eyeC[side] = H(OnBody(new System.Numerics.Vector3(0, animeHead!.EyeY, animeHead.Nose.Z))); continue; }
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
        // Ohr unter Haaren oder Mütze? Strahl von der Ohrmitte nach außen
        bool EarHidden(int side)
        {
            foreach (var (geo, kind) in prepared)
            {
                if (kind is not (MaterialKind.Hair or MaterialKind.ClothHat)) continue;
                int hits = 0;
                foreach (float dy in new[] { -0.012f, 0f, 0.014f })
                {
                    var e = OnBody(new System.Numerics.Vector3(side * animeHead!.Ear.X, animeHead.Ear.Y + dy, animeHead.Ear.Z)); bool hit = false;
                    for (int t = 0; t < geo.T.Count && !hit; t += 3)
                    {
                        Point3D p = geo.P[geo.T[t]], q = geo.P[geo.T[t + 1]], r = geo.P[geo.T[t + 2]];
                        // Lage in der Y-Z-Ebene (baryzentrisch)
                        double det = (q.Y - p.Y) * (r.Z - p.Z) - (r.Y - p.Y) * (q.Z - p.Z); if (Math.Abs(det) < 1e-12) continue;
                        double u = ((e.Y - p.Y) * (r.Z - p.Z) - (r.Y - p.Y) * (e.Z - p.Z)) / det, v = ((q.Y - p.Y) * (e.Z - p.Z) - (e.Y - p.Y) * (q.Z - p.Z)) / det;
                        if (u >= 0 && v >= 0 && u + v <= 1 && (p.X + u * (q.X - p.X) + v * (r.X - p.X) - e.X) * side > -0.012) hit = true;
                    }
                    if (hit) hits++;
                }
                if (hits >= 2) return true;
            }
            return false;
        }
        if (animeHead != null) AddAnimeHead(animeHead, p => H(OnBody(p)), d => hb.Transform(d), EarHidden, clothes.SelectMany(c => c.Cloth.Delete).Where(covered.Contains).ToHashSet(), under, covered, pos, H);
        _mhNose = animeHead != null ? H(OnBody(animeHead.Nose)) : headMesh.Positions.Count > 0 ? headMesh.Positions.Where(p => Math.Abs(p.X) < 0.01).MaxBy(p => p.Z) : new Point3D(0, 0.08, 0.1);

        // Kopfhaut: Ellipsoid über dem Schädel (oberhalb der Augen)
        double eyeY = (eyeC[1].Y + eyeC[-1].Y) / 2;
        var cran = headMesh.Positions.Where(p => p.Y > eyeY + 0.02).ToList();
        if (cran.Count > 10)
        {
            double top = cran.Max(p => p.Y), rx = cran.Max(p => Math.Abs(p.X)), z0 = cran.Min(p => p.Z), z1 = cran.Max(p => p.Z);
            double rz = (z1 - z0) / 2, ry = rz * 0.95;
            _mhScalp = (new Point3D(0, top - ry, (z0 + z1) / 2), new Vector3D(rx, ry, rz));
            var sc0 = _mhScalp.Value.C;
            _mhHairBase = () => MhHairBases.GetOrAdd((female, anime), _ =>
            {
                var cast = BodyBuilder.Decals.Of(full); var c = new System.Numerics.Vector3((float)sc0.X, (float)sc0.Y, (float)sc0.Z);
                float e = (float)eyeY, eye = animeHead?.EyeY ?? 0;
                var line = anime ? animeHead!.HairLine.Select(l => (l.A, (l.Y - eye) * AnimeHeadScale)).ToArray()
                    : new[] { (0f, 0.064f), (28f, 0.063f), (50f, 0.044f), (66f, -0.004f), (74f, 0.001f), (81f, 0.022f), (106f, 0.022f), (115f, -0.004f), (126f, -0.028f), (150f, -0.044f), (180f, -0.047f) };
                return HairBase.Build(d =>
                {
                    var v = new Vector3D(d.X, d.Y, d.Z);
                    var hit = cast.Cast(sc0 + v * 0.25, -v) ?? sc0 + v * 0.09;
                    return new System.Numerics.Vector3((float)hit.X, (float)hit.Y, (float)hit.Z);
                }, th => e + HairBase.Lerp(line, th), default, c, eyeY + (animeHead != null ? (animeHead.BrowY - eye) * AnimeHeadScale : 0.022));
            });
        }
    }

    /// <summary>Größe des Anime-Kopfs auf dem realistischen Körper (vor der Kopfskalierung).</summary>
    private const float AnimeHeadScale = 0.84f;
    private const double HairLower = 0.24;

    /// <summary>Kopf der Anime-Figur auf den MakeHuman-Körper setzen: Kinnspitze an Kinnspitze. Die MakeHuman-Punkte des Kopfs wandern
    /// knapp unter seine Oberfläche (Frisuren und Hüte richten sich nach ihnen), zum Hals hin läuft das weich aus.
    /// Region = verschobene Punkte, Covered = ganz verdeckte, Center = Mitte der Projektion, At = Nullpunkt des Anime-Kopfs.</summary>
    private static (HashSet<int> Region, HashSet<int> Covered, Point3D Center, Point3D At) FitAnimeHead(MhAsset a, Point3D[] pos, Func<int, double> headW, BodySculpt.AnimeHeadShape shape)
    {
        int n = pos.Length;
        var used = new bool[n];
        foreach (var v in a.Body) if (v >= 0) used[v] = true;
        var idx = Enumerable.Range(0, n).Where(i => used[i] && headW(i) > 0.3).ToArray();
        // Kinn: vorderster Punkt der Mitte im untersten Zentimeter des Gesichts
        var eyes = a.EyeL.Concat(a.EyeR).Where(v => v >= 0).ToArray(); double eyeZ = eyes.Average(v => pos[v].Z);
        var mid = idx.Where(i => Math.Abs(pos[i].X) < 0.006 && pos[i].Z > eyeZ - 0.02 && headW(i) > 0.9).ToArray();
        double low = mid.Min(i => pos[i].Y); var chin = pos[mid.Where(i => pos[i].Y < low + 0.012).MaxBy(i => pos[i].Z)];
        var at = new Point3D(0, chin.Y - 0.006 - shape.Chin.Y * AnimeHeadScale, chin.Z - 0.014 - shape.Chin.Z * AnimeHeadScale); // etwas zurück und tiefer, sonst knickt der Nacken
        var c0 = at + new Vector3D(shape.Center.X, shape.Center.Y, shape.Center.Z) * AnimeHeadScale;
        void Project(bool first)
        {
            System.Threading.Tasks.Parallel.For(0, idx.Length, k =>
            {
                double m = Mask(headW(idx[k])); if (m <= 0) return;
                var d = pos[idx[k]] - c0; double r0 = d.Length; d.Normalize();
                if (first) d = LowerFront(d);
                double r = (shape.Hit(new System.Numerics.Vector3((float)d.X, (float)d.Y, (float)d.Z)) - shape.Center).Length() * AnimeHeadScale - 0.0008;
                pos[idx[k]] = c0 + d * (m * r + (1 - m) * r0);
            });
        }
        Project(true);

        // Falten (zusammengefallene Ohren, Lidkanten) entspannen, danach wieder genau auf die Oberfläche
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
        Project(false);
        return (idx.Where(i => Mask(headW(i)) > 0).ToHashSet(), idx.Where(i => Mask(headW(i)) > 0.999).ToHashSet(), c0, at);

        // weicher Übergang zum Hals: voll erst bei fast reinem Kopfgewicht
        static double Mask(double w) { double t = Math.Clamp((w - 0.3) / 0.65, 0, 1); return t * t * (3 - 2 * t); }
    }

    /// <summary>Die Anime-Stirn ist höher: Richtungen vorne nach unten rücken, damit der Haaransatz der MakeHuman-Frisuren passt.</summary>
    private static Vector3D LowerFront(Vector3D d)
    {
        if (d.Y <= 0) return d;
        double el = Math.Asin(Math.Min(1, d.Y)), front = Math.Clamp((d.Z + 0.3) / 0.9, 0, 1), h = Math.Sqrt(Math.Max(1e-9, d.X * d.X + d.Z * d.Z));
        el -= HairLower * front * Math.Sin(2 * el);
        return new Vector3D(d.X / h * Math.Cos(el), Math.Sin(el), d.Z / h * Math.Cos(el));
    }

    private const int WarpCols = 64, WarpRows = 32;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<bool, double[]> HeadRadii = new();

    /// <summary>Verformung vom MakeHuman-Kopf auf den Anime-Kopf für Frisuren und Hüte: Der Abstand zur Haut bleibt je Richtung gleich, unterhalb des
    /// Kinns läuft sie aus. Der ursprüngliche Kopf geht geglättet ein (ohne Ohren und Nase), sonst werfen die Haare Falten.</summary>
    private static Func<Point3D, double, Point3D> AnimeWarp(MhAsset a, Point3D[] real, Func<int, double> headW, BodySculpt.AnimeHeadShape shape, Point3D c0, bool female)
    {
        var grid = HeadRadii.GetOrAdd(female, _ =>
        {
            // je Hautfläche: Abstand, Richtung, Gewicht = Größe; nach innen gefaltete Haut (Mund, Lider, Nase) zählt nicht
            var pts = new List<(double R, Vector3D D, double A)>();
            for (int f = 0; f < a.Body.Length; f += 4)
            {
                if (headW(a.Body[f]) < 0.3) continue;
                Point3D p0 = real[a.Body[f]], p1 = real[a.Body[f + 1]], p2 = real[a.Body[f + 2]], p3 = a.Body[f + 3] >= 0 ? real[a.Body[f + 3]] : p0;
                var n = Vector3D.CrossProduct(p2 - p0, p3 == p0 ? p2 - p1 : p3 - p1); double area = n.Length; if (area < 1e-12) continue;
                var m = p0 + ((p1 - p0) + (p2 - p0) + (p3 - p0)) / (p3 == p0 ? 3 : 4) - c0; double r = m.Length; m.Normalize();
                double face = Vector3D.DotProduct(n, m) / area; if (face > 0.4) pts.Add((r, m, area * face));
            }
            var g = new double[(WarpRows + 1) * WarpCols];
            System.Threading.Tasks.Parallel.For(0, g.Length, k =>
            {
                double phi = Math.PI * (k / WarpCols) / WarpRows, th = 2 * Math.PI * (k % WarpCols) / WarpCols, sw = 0, sr = 0;
                var d = new Vector3D(Math.Sin(phi) * Math.Sin(th), Math.Cos(phi), Math.Sin(phi) * Math.Cos(th));
                foreach (var (r, q, area) in pts) { double dot = Vector3D.DotProduct(d, q); if (dot < 0.6) continue; double w = area * Math.Exp((dot - 1) * 70); sw += w; sr += w * r; }
                g[k] = sw > 0 ? sr / sw : 0.1;
            });
            return g;
        });
        double Old(Vector3D d)
        {
            double y = Math.Acos(Math.Clamp(d.Y, -1, 1)) / Math.PI * WarpRows, x = Math.Atan2(d.X, d.Z) / (2 * Math.PI) * WarpCols; if (x < 0) x += WarpCols;
            int y0 = Math.Min((int)y, WarpRows - 1), x0 = (int)x % WarpCols, x1 = (x0 + 1) % WarpCols; double fy = y - y0, fx = x - Math.Floor(x);
            double Row(int r) => grid[r * WarpCols + x0] * (1 - fx) + grid[r * WarpCols + x1] * fx;
            return Row(y0) * (1 - fy) + Row(y0 + 1) * fy;
        }
        return (p, gap) =>
        {
            var d = p - c0; double r = d.Length; if (r < 1e-6) return p; d.Normalize();
            double t = Math.Clamp((d.Y * r + 0.115) / 0.085, 0, 1), k = t * t * (3 - 2 * t);
            var to = LowerFront(d); double skin = (shape.Hit(new System.Numerics.Vector3((float)to.X, (float)to.Y, (float)to.Z)) - shape.Center).Length() * AnimeHeadScale;
            var q = p + (c0 + to * (r + skin - Old(d)) - p) * k;
            // nie im Kopf verschwinden
            var e = q - c0; double re = e.Length; e.Normalize();
            double min = (shape.Hit(new System.Numerics.Vector3((float)e.X, (float)e.Y, (float)e.Z)) - shape.Center).Length() * AnimeHeadScale + gap;
            return re < min ? c0 + e * min : q;
        };
    }

    /// <summary>Haut und Gesicht des Anime-Kopfs als Teile am Kopf. Unter Hüten (hidden) fehlt die Haut, verdeckte Ohren entfallen, unter Haaren und Mützen (under) liegt sie etwas tiefer –
    /// maßgeblich ist jeweils der nächste MakeHuman-Punkt.</summary>
    private void AddAnimeHead(BodySculpt.AnimeHeadShape shape, Func<System.Numerics.Vector3, Point3D> at, Func<Vector3D, Vector3D> turn, Func<int, bool> earHidden, HashSet<int> hidden, HashSet<int> under, HashSet<int> covered, Point3D[] pos, Func<Point3D, Point3D> toHead)
    {
        MeshGeometry3D Mesh(BodySculpt.Skin s)
        {
            var m = new MeshGeometry3D();
            foreach (var p in s.P) m.Positions.Add(at(p));
            foreach (var n in s.N) { var v = turn(new Vector3D(n.X, n.Y, n.Z)); v.Normalize(); m.Normals.Add(v); }
            foreach (var t in s.T) m.TriangleIndices.Add(t);
            return m;
        }
        var skin = Mesh(shape.Without(earHidden(1), earHidden(-1)));
        if (hidden.Count > 0 || under.Count > 0)
        {
            var ids = covered.ToArray(); var pts = ids.Select(i => toHead(pos[i])).ToArray(); var near = new int[skin.Positions.Count]; var src = skin.Positions.ToArray();
            System.Threading.Tasks.Parallel.For(0, near.Length, i =>
            {
                double best = double.MaxValue;
                for (int k = 0; k < pts.Length; k++) { double d = (pts[k] - src[i]).LengthSquared; if (d < best) { best = d; near[i] = ids[k]; } }
            });
            for (int i = 0; i < near.Length; i++) if (under.Contains(near[i])) skin.Positions[i] = src[i] - skin.Normals[i] * 0.003;
            var tris = new List<int>();
            for (int t = 0; t < skin.TriangleIndices.Count; t += 3)
            {
                int p = skin.TriangleIndices[t], q = skin.TriangleIndices[t + 1], r = skin.TriangleIndices[t + 2];
                if (!hidden.Contains(near[p]) || !hidden.Contains(near[q]) || !hidden.Contains(near[r])) tris.AddRange(new[] { p, q, r });
            }
            skin.TriangleIndices.Clear(); foreach (int t in tris) skin.TriangleIndices.Add(t);
        }
        AddPart("head", skin, MaterialKind.Body, true);
        foreach (var (kind, mesh) in shape.Face) AddPart("head", Mesh(mesh), kind, true);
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
