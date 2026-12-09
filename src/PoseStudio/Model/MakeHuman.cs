using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows.Media.Media3D;

namespace PoseStudio.Model;

/// <summary>MakeHuman-Grundkörper (hm08, CC0 seit 2020, makehumancommunity.org) in kompakter Form:
/// Punkte, Flächen, Gelenkpunkte unseres Skeletts, Gewichte je Punkt auf unsere Gelenke und Formvorgaben (Targets).
/// Die Datei Data\makehuman.bin.gz erzeugt der Konverter (Testmodus --mh-build) aus den Original-Dateien.</summary>
internal sealed class MhAsset
{
    public const string Resource = "PoseStudio.Data.makehuman.bin.gz";

    /// <summary>Punkte im MakeHuman-System (Dezimeter, Y oben, Figur schaut nach +Z, links = +X).</summary>
    public required float[] Pos { get; init; }
    /// <summary>Körperflächen: je 4 Indizes, Dreiecke mit -1 als viertem.</summary>
    public required int[] Body { get; init; }
    public required int[] EyeL { get; init; }
    public required int[] EyeR { get; init; }
    /// <summary>Unsere Gelenke (Reihenfolge = Index in den Gewichten).</summary>
    public required string[] Joints { get; init; }
    /// <summary>Punkte, deren Mittel die Gelenkposition ergibt, und Punkte für die Knochenrichtung (Ende).</summary>
    public required int[][] Head { get; init; }
    public required int[][] Tail { get; init; }
    /// <summary>Gewichte je Punkt: Start in WJ/WW (WStart[i]..WStart[i+1]).</summary>
    public required int[] WStart { get; init; }
    public required byte[] WJ { get; init; }
    public required float[] WW { get; init; }
    public required Dictionary<string, (int[] Idx, float[] D)> Targets { get; init; }

    public int Count => Pos.Length / 3;

    private static MhAsset? _cache;
    public static MhAsset Load()
    {
        if (_cache != null) return _cache;
        using var s = typeof(MhAsset).Assembly.GetManifestResourceStream(Resource) ?? throw new InvalidOperationException("MakeHuman-Daten fehlen");
        using var gz = new GZipStream(s, CompressionMode.Decompress);
        using var r = new BinaryReader(gz);
        if (r.ReadString() != "MHPS1") throw new InvalidDataException("MakeHuman-Daten: falsches Format");
        float[] F(int n) { var a = new float[n]; for (int i = 0; i < n; i++) a[i] = r.ReadSingle(); return a; }
        int[] I(int n) { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = r.ReadInt32(); return a; }
        int nv = r.ReadInt32(); var pos = F(nv * 3);
        var body = I(r.ReadInt32()); var el = I(r.ReadInt32()); var er = I(r.ReadInt32());
        int nj = r.ReadInt32();
        var joints = new string[nj]; var head = new int[nj][]; var tail = new int[nj][];
        for (int j = 0; j < nj; j++) { joints[j] = r.ReadString(); head[j] = I(r.ReadInt32()); tail[j] = I(r.ReadInt32()); }
        var ws = new int[nv + 1]; var wj = new List<byte>(); var ww = new List<float>();
        for (int i = 0; i < nv; i++)
        {
            ws[i] = wj.Count;
            int c = r.ReadByte();
            for (int k = 0; k < c; k++) { wj.Add(r.ReadByte()); ww.Add(r.ReadSingle()); }
        }
        ws[nv] = wj.Count;
        var targets = new Dictionary<string, (int[], float[])>();
        int nt = r.ReadInt32();
        for (int t = 0; t < nt; t++)
        {
            string name = r.ReadString(); int n = r.ReadInt32();
            var idx = new int[n]; var d = new float[n * 3];
            for (int i = 0; i < n; i++) { idx[i] = r.ReadInt32(); d[i * 3] = r.ReadSingle(); d[i * 3 + 1] = r.ReadSingle(); d[i * 3 + 2] = r.ReadSingle(); }
            targets[name] = (idx, d);
        }
        return _cache = new MhAsset { Pos = pos, Body = body, EyeL = el, EyeR = er, Joints = joints, Head = head, Tail = tail, WStart = ws, WJ = wj.ToArray(), WW = ww.ToArray(), Targets = targets };
    }

    // ================================================================= Konverter

    /// <summary>Unsere Gelenke: MakeHuman-Gelenkpunkt (Knochenanfang) und Richtungspunkt.</summary>
    private static IEnumerable<(string Id, string Head, string Tail)> JointMap()
    {
        yield return ("pelvis", "spine05>h", "spine03>h");
        yield return ("spine", "spine03>h", "spine02>h");
        yield return ("chest", "spine02>h", "neck01>h");
        yield return ("neck", "neck01>h", "head>h");
        yield return ("head", "head>h", "head>t");
        foreach (var (s, m) in new[] { ("_l", ".L"), ("_r", ".R") })
        {
            yield return ("shoulder" + s, $"upperarm01{m}>h", $"lowerarm01{m}>h");
            yield return ("elbow" + s, $"lowerarm01{m}>h", $"wrist{m}>h");
            yield return ("wrist" + s, $"wrist{m}>h", $"finger3-1{m}>h");
            yield return ("hip" + s, $"upperleg01{m}>h", $"lowerleg01{m}>h");
            yield return ("knee" + s, $"lowerleg01{m}>h", $"foot{m}>h");
            yield return ("ankle" + s, $"foot{m}>h", $"toe3-1{m}>h");
            for (int f = 0; f < 5; f++)
                for (int k = 1; k <= 3; k++)
                    yield return ($"{HandGeometry.Ids[f]}{k}{s}", $"finger{f + 1}-{k}{m}>h", $"finger{f + 1}-{k}{m}>t");
        }
    }

    /// <summary>MakeHuman-Knochen → unsere Gelenke (mit Anteil). Gesichtsknochen gehören zum Kopf.</summary>
    private static (string Joint, double F)[] MapBone(string bone)
    {
        string s = bone.EndsWith(".L") ? "_l" : bone.EndsWith(".R") ? "_r" : "";
        string b = s == "" ? bone : bone[..^2];
        if (b is "root" or "spine05" or "spine04" or "pelvis") return new[] { ("pelvis", 1.0) };
        if (b == "spine03") return new[] { ("spine", 1.0) };
        if (b is "spine02" or "spine01" or "breast" or "clavicle") return new[] { ("chest", 1.0) };
        if (b == "shoulder01") return new[] { ("chest", 0.5), ("shoulder" + s, 0.5) };
        if (b is "neck01" or "neck02") return new[] { ("neck", 1.0) };
        if (b == "neck03") return new[] { ("neck", 0.5), ("head", 0.5) };
        if (b.StartsWith("upperarm")) return new[] { ("shoulder" + s, 1.0) };
        if (b.StartsWith("lowerarm")) return new[] { ("elbow" + s, 1.0) };
        if (b is "wrist" || b.StartsWith("metacarpal")) return new[] { ("wrist" + s, 1.0) };
        if (b.StartsWith("finger"))
        {
            int f = b[6] - '1', k = b[8] - '0';
            return new[] { ($"{HandGeometry.Ids[f]}{k}{s}", 1.0) };
        }
        if (b.StartsWith("upperleg")) return new[] { ("hip" + s, 1.0) };
        if (b.StartsWith("lowerleg")) return new[] { ("knee" + s, 1.0) };
        if (b == "foot" || b.StartsWith("toe")) return new[] { ("ankle" + s, 1.0) };
        return new[] { ("head", 1.0) };
    }

    /// <summary>Testmodus --mh-build quelle ziel: liest base.obj, default.mhskel, default_weights.mhw und die Targets.</summary>
    public static string Build(string src, string outFile)
    {
        var log = new System.Text.StringBuilder();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var pos = new List<float>(); var groups = new Dictionary<string, List<int>>(); List<int>? cur = null;
        foreach (var line in File.ReadLines(Path.Combine(src, "base.obj")))
        {
            var t = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (t.Length == 0) continue;
            if (t[0] == "v") { pos.Add(float.Parse(t[1], inv)); pos.Add(float.Parse(t[2], inv)); pos.Add(float.Parse(t[3], inv)); }
            else if (t[0] == "g") { var g = t.Length > 1 ? t[1] : ""; cur = g is "body" or "helper-l-eye" or "helper-r-eye" ? (groups.TryGetValue(g, out var l) ? l : groups[g] = new List<int>()) : null; }
            else if (t[0] == "f" && cur != null)
            {
                var idx = t.Skip(1).Select(x => int.Parse(x.Split('/')[0]) - 1).ToList();
                if (idx.Count == 3) idx.Add(-1);
                if (idx.Count == 4) cur.AddRange(idx);
            }
        }
        int nv = pos.Count / 3;
        log.AppendLine($"Punkte {nv}, Körperflächen {groups["body"].Count / 4}, Augen {groups["helper-l-eye"].Count / 4}/{groups["helper-r-eye"].Count / 4}");

        using var skel = JsonDocument.Parse(File.ReadAllText(Path.Combine(src, "default.mhskel")));
        var bones = skel.RootElement.GetProperty("bones"); var mjoints = skel.RootElement.GetProperty("joints");
        int[] Cube(string spec)
        {
            var parts = spec.Split('>');
            var bone = bones.GetProperty(parts[0]);
            string jn = bone.GetProperty(parts[1] == "h" ? "head" : "tail").GetString()!;
            return mjoints.GetProperty(jn).EnumerateArray().Select(e => e.GetInt32()).ToArray();
        }
        var map = JointMap().ToList();
        var jIndex = map.Select((m, i) => (m.Id, i)).ToDictionary(x => x.Id, x => x.i);

        // Gewichte zusammenfassen
        var w = new Dictionary<int, double>[nv];
        for (int i = 0; i < nv; i++) w[i] = new();
        using var wdoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(src, "default_weights.mhw")));
        foreach (var bw in wdoc.RootElement.GetProperty("weights").EnumerateObject())
        {
            var targets = MapBone(bw.Name);
            foreach (var pair in bw.Value.EnumerateArray())
            {
                int v = pair[0].GetInt32(); double wt = pair[1].GetDouble();
                foreach (var (jid, f) in targets)
                {
                    int ji = jIndex[jid];
                    w[v][ji] = (w[v].TryGetValue(ji, out var o) ? o : 0) + wt * f;
                }
            }
        }
        int noWeight = 0;

        // Targets: Mittel der drei Herkunftsvarianten (wie MakeHuman bei Standardeinstellung)
        Dictionary<int, (float, float, float)> ReadTarget(params string[] files)
        {
            var acc = new Dictionary<int, (float, float, float)>();
            foreach (var f in files)
                foreach (var line in File.ReadLines(Path.Combine(src, f)))
                {
                    if (line.StartsWith('#') || line.Trim() == "") continue;
                    var t = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    int i = int.Parse(t[0]); float k = 1f / files.Length;
                    var d = (float.Parse(t[1], inv) * k, float.Parse(t[2], inv) * k, float.Parse(t[3], inv) * k);
                    acc[i] = acc.TryGetValue(i, out var o) ? (o.Item1 + d.Item1, o.Item2 + d.Item2, o.Item3 + d.Item3) : d;
                }
            return acc;
        }
        var tlist = new (string, Dictionary<int, (float, float, float)>)[]
        {
            ("female", ReadTarget("caucasian-female-young.target", "african-female-young.target", "asian-female-young.target")),
            ("male", ReadTarget("caucasian-male-young.target", "african-male-young.target", "asian-male-young.target")),
            ("bust-max", ReadTarget("female-young-averagemuscle-averageweight-maxcup-averagefirmness.target")),
            ("bust-min", ReadTarget("female-young-averagemuscle-averageweight-mincup-averagefirmness.target")),
        };

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
        using (var fs = File.Create(outFile))
        using (var gz = new GZipStream(fs, CompressionLevel.SmallestSize))
        using (var bw = new BinaryWriter(gz))
        {
            bw.Write("MHPS1");
            bw.Write(nv); foreach (var p in pos) bw.Write(p);
            foreach (var g in new[] { "body", "helper-l-eye", "helper-r-eye" }) { bw.Write(groups[g].Count); foreach (var i in groups[g]) bw.Write(i); }
            bw.Write(map.Count);
            foreach (var m in map)
            {
                bw.Write(m.Id);
                var h = Cube(m.Head); bw.Write(h.Length); foreach (var i in h) bw.Write(i);
                var t = Cube(m.Tail); bw.Write(t.Length); foreach (var i in t) bw.Write(i);
            }
            for (int i = 0; i < nv; i++)
            {
                // höchstens 4 Gewichte, normiert
                var top = w[i].OrderByDescending(kv => kv.Value).Take(4).Where(kv => kv.Value > 1e-4).ToList();
                double sum = top.Sum(kv => kv.Value);
                if (top.Count == 0) noWeight++;
                bw.Write((byte)top.Count);
                foreach (var kv in top) { bw.Write((byte)kv.Key); bw.Write((float)(kv.Value / sum)); }
            }
            bw.Write(tlist.Length);
            foreach (var (name, t) in tlist)
            {
                bw.Write(name); bw.Write(t.Count);
                foreach (var (i, d) in t) { bw.Write(i); bw.Write(d.Item1); bw.Write(d.Item2); bw.Write(d.Item3); }
                log.AppendLine($"Target {name}: {t.Count} Punkte");
            }
        }
        log.AppendLine($"Gelenke {map.Count}, Punkte ohne Gewicht {noWeight} (Hilfsgeometrie), Datei {new FileInfo(outFile).Length / 1024} KB");
        return log.ToString();
    }
}
