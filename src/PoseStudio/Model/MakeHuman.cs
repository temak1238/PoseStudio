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
    /// <summary>Je Punkt der nächste Hautpunkt (Hilfsgeometrie wie „helper-tights“ → Körper; Körperpunkte → sich selbst).</summary>
    public int[]? Nearest { get; init; }

    public int Count => Pos.Length / 3;

    private static MhAsset? _cache;
    public static MhAsset Load()
    {
        if (_cache != null) return _cache;
        using var s = typeof(MhAsset).Assembly.GetManifestResourceStream(Resource) ?? throw new InvalidOperationException("MakeHuman-Daten fehlen");
        using var gz = new GZipStream(s, CompressionMode.Decompress);
        using var r = new BinaryReader(gz);
        string magic = r.ReadString();
        if (magic is not ("MHPS1" or "MHPS2")) throw new InvalidDataException("MakeHuman-Daten: falsches Format");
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
        int[]? nearest = magic == "MHPS2" ? I(r.ReadInt32()) : null;
        return _cache = new MhAsset { Pos = pos, Body = body, EyeL = el, EyeR = er, Joints = joints, Head = head, Tail = tail, WStart = ws, WJ = wj.ToArray(), WW = ww.ToArray(), Targets = targets, Nearest = nearest };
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
        }.Concat(new[] { "measure-waist-circ", "measure-hips-circ", "measure-thigh-circ", "measure-calf-circ", "measure-upperarm-circ", "measure-bust-circ", "buttocks-volume", "stomach-pregnant" }
            .SelectMany(n => new[] { "incr", "decr" }.Select(d => (n + "-" + d, ReadTarget(n + "-" + d + ".target"))))).ToArray();

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
        using (var fs = File.Create(outFile))
        using (var gz = new GZipStream(fs, CompressionLevel.SmallestSize))
        using (var bw = new BinaryWriter(gz))
        {
            bw.Write("MHPS2");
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
            // nächster Hautpunkt je Punkt (für Kleidung, die an Hilfsgeometrie hängt)
            var bodySet = groups["body"].Where(v => v >= 0).Distinct().ToArray();
            var isBody = new bool[nv]; foreach (var v in bodySet) isBody[v] = true;
            var near = new int[nv];
            System.Threading.Tasks.Parallel.For(0, nv, i =>
            {
                if (isBody[i]) { near[i] = i; return; }
                double best = double.MaxValue; int bi = i;
                foreach (var v in bodySet)
                {
                    double dx = pos[v * 3] - pos[i * 3], dy = pos[v * 3 + 1] - pos[i * 3 + 1], dz = pos[v * 3 + 2] - pos[i * 3 + 2], d = dx * dx + dy * dy + dz * dz;
                    if (d < best) { best = d; bi = v; }
                }
                near[i] = bi;
            });
            bw.Write(nv); foreach (var v in near) bw.Write(v);
        }
        log.AppendLine($"Gelenke {map.Count}, Punkte ohne Gewicht {noWeight} (Hilfsgeometrie), Datei {new FileInfo(outFile).Length / 1024} KB");
        return log.ToString();
    }
}

/// <summary>Posen aus den MakeHuman-Asset-Packs (poses01–05). Der Konverter liest die BVH-Dateien, rechnet je Gelenk die
/// Drehung gegenüber der MakeHuman-Ruhelage aus und löst daraus an der realistischen Figur unsere Gelenkwinkel.
/// Ergebnis: Data\makehuman-poses.json (Name, Kategorie, Autor, Lizenz, Winkel).</summary>
internal static class MhPoses
{
    public const string Resource = "PoseStudio.Data.makehuman-poses.json";

    public sealed class Entry
    {
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        public string Author { get; set; } = "";
        public string License { get; set; } = "";
        public string Source { get; set; } = "";
        public Dictionary<string, double[]> Joints { get; set; } = new();
    }

    private static List<PosePreset>? _cache;

    /// <summary>Als Vorlagen (leer, wenn die Daten fehlen).</summary>
    public static IReadOnlyList<PosePreset> Presets()
    {
        if (_cache != null) return _cache;
        var list = new List<PosePreset>();
        using var s = typeof(MhPoses).Assembly.GetManifestResourceStream(Resource);
        if (s != null)
            foreach (var e in JsonSerializer.Deserialize<List<Entry>>(s) ?? new())
                list.Add(new PosePreset(e.Category, e.Name, new Dictionary<string, (double, double, double)>())
                {
                    Data = new PoseData { Joints = e.Joints.ToDictionary(kv => kv.Key, kv => kv.Value) }
                });
        return _cache = list;
    }

    /// <summary>Repräsentativer MakeHuman-Knochen je Gelenk (seine Drehung bestimmt die Ausrichtung des Gelenks).</summary>
    private static IEnumerable<(string Joint, string Bone)> BoneMap()
    {
        yield return ("pelvis", "spine05"); yield return ("spine", "spine03"); yield return ("chest", "spine01");
        yield return ("neck", "neck02"); yield return ("head", "head");
        foreach (var (s, m) in new[] { ("_l", ".L"), ("_r", ".R") })
        {
            yield return ("shoulder" + s, "upperarm02" + m); yield return ("elbow" + s, "lowerarm02" + m); yield return ("wrist" + s, "wrist" + m);
            yield return ("hip" + s, "upperleg02" + m); yield return ("knee" + s, "lowerleg02" + m); yield return ("ankle" + s, "foot" + m);
            for (int f = 0; f < 5; f++)
                for (int k = 1; k <= 3; k++) yield return ($"{HandGeometry.Ids[f]}{k}{s}", $"finger{f + 1}-{k}{m}");
        }
    }

    /// <summary>Welt-Drehung jedes Knochens im ersten Bild der BVH-Datei (MakeHuman-BVH: Z oben, Ruhelage = A-Pose).</summary>
    public static Dictionary<string, Matrix3D> ReadBvh(string file)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var lines = File.ReadAllLines(file);
        var names = new List<string>(); var parents = new List<int>(); var channels = new List<string[]>();
        var stack = new Stack<int>(); int i = 0; bool endSite = false; int endDepth = 0;
        for (; i < lines.Length; i++)
        {
            var t = lines[i].Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length == 0) continue;
            if (t[0] == "MOTION") break;
            if (t[0] is "ROOT" or "JOINT") { names.Add(t[1]); parents.Add(stack.Count > 0 ? stack.Peek() : -1); channels.Add(Array.Empty<string>()); }
            else if (t[0] == "End") { endSite = true; endDepth = 0; }
            else if (t[0] == "{") { if (endSite) endDepth++; else stack.Push(names.Count - 1); }
            else if (t[0] == "}") { if (endSite) { endDepth--; if (endDepth == 0) endSite = false; } else stack.Pop(); }
            else if (t[0] == "CHANNELS") channels[^1] = t.Skip(2).ToArray();
        }
        var data = new List<double>();
        for (i++; i < lines.Length; i++)
        {
            var l = lines[i].Trim();
            if (l.StartsWith("Frames") || l.StartsWith("Frame Time") || l == "") continue;
            data.AddRange(l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, inv)));
            break; // erstes Bild
        }
        // Z oben → Y oben: (x, y, z) → (x, z, -y)
        var c = new Matrix3D(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);
        var ci = c; ci.Invert();
        var world = new Matrix3D[names.Count]; var res = new Dictionary<string, Matrix3D>();
        int at = 0;
        for (int j = 0; j < names.Count; j++)
        {
            var m = Matrix3D.Identity;
            foreach (var ch in channels[j])
            {
                double v = data[at++];
                var axis = ch switch { "Xrotation" => new Vector3D(1, 0, 0), "Yrotation" => new Vector3D(0, 1, 0), "Zrotation" => new Vector3D(0, 0, 1), _ => default };
                if (axis.LengthSquared == 0 || v == 0) continue;
                var r = Matrix3D.Identity; r.Rotate(new Quaternion(axis, v));
                m = r * m; // Spalten-Reihenfolge der BVH (R1·R2·R3) als Zeilenvektoren: M3·M2·M1
            }
            world[j] = parents[j] >= 0 ? m * world[parents[j]] : m;
            res[names[j]] = ci * world[j] * c;
        }
        return res;
    }

    private static string Pretty(string dir, string author)
    {
        var n = dir.StartsWith(author + "_") ? dir[(author.Length + 1)..] : dir;
        n = System.Text.RegularExpressions.Regex.Replace(n.Replace('_', ' ').Replace('-', ' '), @"(?<=[a-z])(?=[A-Z])", " ").Trim();
        return char.ToUpper(n[0]) + n[1..] + " (" + author + ")";
    }

    /// <summary>Testmodus --mh-poses packs-ordner ziel: alle poses0x/poses/*/*.bvh umrechnen (an der realistischen Figur, weiblich).</summary>
    public static string Build(string packs, string outFile)
    {
        var log = new System.Text.StringBuilder();
        var cats = new Dictionary<string, string> { ["poses01"] = "MakeHuman: Sitzen", ["poses02"] = "MakeHuman: Sport", ["poses03"] = "MakeHuman: Stehen", ["poses04"] = "MakeHuman: Action", ["poses05"] = "MakeHuman: Action" };
        var authors = new Dictionary<string, string>();
        foreach (var json in Directory.GetFiles(packs, "*.json", SearchOption.AllDirectories))
            using (var doc = JsonDocument.Parse(File.ReadAllText(json)))
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("author", out var a)) authors[p.Name] = a.GetString() ?? "";
        var m = new Mannequin(); m.SetFigure(FigureStyle.RealFemale, false, new Proportions());
        var map = BoneMap().ToList();
        var list = new List<Entry>();
        foreach (var (pack, cat) in cats)
        {
            var dir = Path.Combine(packs, pack, "poses");
            if (!Directory.Exists(dir)) continue;
            foreach (var pd in Directory.GetDirectories(dir).OrderBy(x => x))
            {
                var bvh = Directory.GetFiles(pd, "*.bvh").FirstOrDefault();
                if (bvh == null) continue;
                string id = Path.GetFileName(pd);
                var meta = Directory.GetFiles(pd, "*.meta").FirstOrDefault();
                string lic = meta != null ? File.ReadLines(meta).FirstOrDefault(l => l.StartsWith("license "))?[8..].Trim() ?? "CC0" : "CC0";
                lic = lic.Replace("-", "").ToUpperInvariant() == "CCBY" ? "CC-BY" : "CC0";
                string author = authors.TryGetValue(id, out var au) && au != "" ? au : id.Split('_')[0];
                var rot = ReadBvh(bvh);
                var delta = new Dictionary<string, Matrix3D>();
                foreach (var (j, b) in map) if (rot.TryGetValue(b, out var r)) delta[j] = r;
                var pose = m.PoseFromMh(delta);
                list.Add(new Entry { Name = Pretty(id, id.Split('_')[0]), Category = cat, Author = author, License = lic, Source = $"MakeHuman asset pack {pack}: {id}", Joints = pose.Joints });
            }
        }
        File.WriteAllText(outFile, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = false }));
        log.AppendLine($"Posen {list.Count}, davon CC-BY {list.Count(e => e.License == "CC-BY")}; Datei {new FileInfo(outFile).Length / 1024} KB");
        foreach (var g in list.GroupBy(e => e.Category)) log.AppendLine($"{g.Key}: {g.Count()}");
        return log.ToString();
    }
}

/// <summary>Kleidung aus den MakeHuman-Asset-Packs (.mhclo): jeder Punkt hängt an 1 oder 3 Punkten des Grundkörpers
/// (Gewichte + Versatz, der mit den Körpermaßen skaliert wird). Daraus folgt sie Geschlecht, Brust und Pose automatisch;
/// verdeckte Körperpunkte (delete_verts) werden ausgeblendet. Datei Data\makehuman-clothes.bin.gz (Testmodus --mh-clothes).</summary>
internal sealed class MhCloth
{
    public const string Resource = "PoseStudio.Data.makehuman-clothes.bin.gz";
    public static readonly (string Id, string Name)[] Slots = { ("top", "Oberteil"), ("bottom", "Unterteil"), ("legs", "Beine"), ("shoes", "Schuhe"), ("hat", "Kopf"), ("hair", "Frisur") };

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Slot { get; init; }
    public required string Author { get; init; }
    public int ZDepth { get; init; }
    /// <summary>Je Punkt 3 Körperpunkte (bei nur einem: alle gleich), 3 Gewichte, 3 Versatz (Dezimeter, vor Skalierung).</summary>
    public required int[] Ref { get; init; }
    public required float[] W { get; init; }
    public required float[] Off { get; init; }
    /// <summary>Skalierung je Achse: zwei Körperpunkte und ihr Abstand im Grundkörper.</summary>
    public required (int A, int B, float D)[] Scale { get; init; }
    public required int[] Faces { get; init; }   // je 4, Dreieck mit -1
    public required int[] Delete { get; init; }
    public int Count => Ref.Length / 3;

    private static List<MhCloth>? _all;
    public static IReadOnlyList<MhCloth> All
    {
        get
        {
            if (_all != null) return _all;
            var list = new List<MhCloth>();
            using var s = typeof(MhCloth).Assembly.GetManifestResourceStream(Resource);
            if (s != null)
            {
                using var gz = new GZipStream(s, CompressionMode.Decompress);
                using var r = new BinaryReader(gz);
                if (r.ReadString() != "MHCL1") throw new InvalidDataException("Kleidungsdaten: falsches Format");
                int n = r.ReadInt32();
                for (int k = 0; k < n; k++)
                {
                    string id = r.ReadString(), name = r.ReadString(), slot = r.ReadString(), author = r.ReadString(); int z = r.ReadInt32();
                    int nv = r.ReadInt32();
                    var refs = new int[nv * 3]; var w = new float[nv * 3]; var off = new float[nv * 3];
                    for (int i = 0; i < nv * 3; i++) refs[i] = r.ReadInt32();
                    for (int i = 0; i < nv * 3; i++) w[i] = r.ReadSingle();
                    for (int i = 0; i < nv * 3; i++) off[i] = r.ReadSingle();
                    var sc = new (int, int, float)[3];
                    for (int i = 0; i < 3; i++) sc[i] = (r.ReadInt32(), r.ReadInt32(), r.ReadSingle());
                    var faces = new int[r.ReadInt32()]; for (int i = 0; i < faces.Length; i++) faces[i] = r.ReadInt32();
                    var del = new int[r.ReadInt32()]; for (int i = 0; i < del.Length; i++) del[i] = r.ReadInt32();
                    list.Add(new MhCloth { Id = id, Name = name, Slot = slot, Author = author, ZDepth = z, Ref = refs, W = w, Off = off, Scale = sc, Faces = faces, Delete = del });
                }
            }
            return _all = list;
        }
    }

    public static MhCloth? Find(string? id) => id == null ? null : All.FirstOrDefault(c => c.Id == id);

    // ================================================================= Konverter

    /// <summary>Deutsche Namen (sonst aus der Kennung abgeleitet).</summary>
    private static readonly Dictionary<string, string> Names = new()
    {
        ["aethelraed_flapper_dress"] = "Charleston-Kleid",
        ["mindfront_kimono"] = "Kimono",
        ["toigo_bodice_dress_with_lace_ruffle_skirt"] = "Kleid mit Spitzenrüschen",
        ["toigo_camisole_dress_with_full_skirt"] = "Trägerkleid, weiter Rock",
        ["toigo_cut_out_dress"] = "Cut-out-Kleid",
        ["toigo_dress_with_tiered_skirt"] = "Kleid mit Stufenrock",
        ["toigo_halter_dress_knee_length"] = "Neckholder-Kleid, knielang",
        ["toigo_halter_dress_midi"] = "Neckholder-Kleid, midi",
        ["toigo_halter_dress_with_fluted_skirt"] = "Neckholder-Kleid, Glockenrock",
        ["toigo_keyhole_neck_dress"] = "Kleid mit Schlüssellochausschnitt",
        ["toigo_shift_dress"] = "Etuikleid",
        ["toigo_strapless_ruffle_top_dress"] = "Trägerloses Rüschenkleid",
        ["wdg_mycenaean_tunic"] = "Tunika (antik)",
        ["cortu_jeans_shorts"] = "Jeans-Shorts",
        ["toigo_harem_pants"] = "Haremshose",
        ["toigo_wool_pants"] = "Stoffhose",
        ["frankyaye_mini_skirt_01"] = "Minirock 1",
        ["frankyaye_mini_skirt_02"] = "Minirock 2",
        ["toigo_long_full_skirt"] = "Langer weiter Rock",
        ["toigo_skirt_with_lace_ruffle"] = "Rock mit Spitzenrüsche",
        ["toigo_tiered_mini_skirt"] = "Stufen-Minirock",
        ["toigo_tiered_skirt"] = "Stufenrock",
        ["wolgade_female_panties_01"] = "Slip",
        ["aethelraed_unraed_cloche_hat"] = "Glockenhut",
        ["grinsegold_uncle_joshis_hat"] = "Filzhut",
        ["joepal_xmas_cap"] = "Weihnachtsmütze",
        ["jujube_newsboy_cap"] = "Schiebermütze",
        ["elvs_crude_t-shirt_male"] = "T-Shirt (Mann)",
        ["joepal_crude_t-shirt_female"] = "T-Shirt (Frau)",
        ["namuhekam_male_polo_shirt"] = "Poloshirt",
        ["skalldyrssuppe_tube_top_funky_colors"] = "Bandeau-Top",
        ["toigo_basic_tucked_t-shirt"] = "T-Shirt, eingesteckt",
        ["toigo_bodice-style_top"] = "Mieder-Top",
        ["toigo_camisole_top"] = "Trägertop",
        ["toigo_fisherman_sweater"] = "Strickpullover",
        ["toigo_keyhole_tank_top"] = "Tanktop mit Schlüsselloch",
        ["toigo_turtleneck_halter_top"] = "Rollkragen-Neckholder",
        ["wolgade_female_top_01"] = "Bustier",
        ["cortu_floppy_overknee_shoes"] = "Overknee-Stiefel, weich",
        ["cortu_t-bar"] = "Riemchenschuhe",
        ["culturalibre_hero_boots_1"] = "Heldenstiefel 1",
        ["culturalibre_hero_boots_2"] = "Heldenstiefel 2",
        ["culturalibre_hero_boots_3"] = "Heldenstiefel 3",
        ["culturalibre_hero_boots_4"] = "Heldenstiefel 4",
        ["culturalibre_hero_boots_5"] = "Heldenstiefel 5",
        ["culturalibre_heroine_boots_1"] = "Heldinnenstiefel 1",
        ["culturalibre_heroine_boots_2"] = "Heldinnenstiefel 2",
        ["culturalibre_heroine_boots_3"] = "Heldinnenstiefel 3",
        ["scailman_gogo_platform_boots"] = "Plateau-Gogo-Stiefel",
        ["toigo_ankle_boots_female"] = "Stiefeletten (Frau)",
        ["toigo_ankle_boots_male"] = "Stiefeletten (Mann)",
        ["toigo_ballet_flats_with_bows"] = "Ballerinas mit Schleife",
        ["toigo_ballet_flats_with_flowers"] = "Ballerinas mit Blüte",
        ["toigo_ballet_flats"] = "Ballerinas",
        ["toigo_mj_cloth_shoes"] = "Stoffschuhe (Spangen)",
        ["kwnet_at_pantyhose01"] = "Strumpfhose",
        ["marco_105_stocking01"] = "Halterlose Strümpfe 1",
        ["marco_105_stocking02"] = "Halterlose Strümpfe 2",
        ["joepal_crude_high_socks"] = "Kniestrümpfe",
        ["joepal_crude_low_socks"] = "Socken",
        ["cortu_shaggy_green_hair"] = "Zottelig, lang",
        ["cortu_short_messy_hair"] = "Kurz, zerzaust",
        ["cortu_straight_bangs"] = "Glatt mit Pony",
        ["cortu_strawberry_cloud_hair"] = "Lockig, schulterlang",
        ["culturalibre_hair_01"] = "Lang, glatt",
        ["culturalibre_hair_02"] = "Kurz (Herren)",
        ["culturalibre_hair_05"] = "Kurz, Seitenscheitel",
        ["culturalibre_hair_06"] = "Kurz, gestuft",
        ["elvs_double_mh_braid"] = "Doppelter Flechtzopf",
        ["elvs_french_braid_variation"] = "Französischer Zopf",
        ["elvs_reverse_french_braid_bun"] = "Zopf-Dutt",
        ["elvs_unkempt_french_braid"] = "Flechtzopf, locker",
        ["faydaen_hair_1"] = "Pferdeschwanz, strähnig",
        ["learning_anime_hair"] = "Anime-Frisur",
        ["littleright_bobcut_hair"] = "Bob, gestuft",
        ["rehmanpolanski_hair_bun_brown"] = "Dutt, tief",
        ["sonntag78_blond_with_headband"] = "Mit Haarband",
        ["sonntag78_junglebook_hair"] = "Lang, gestuft",
        ["toigo_blunt_bob"] = "Bob, gerade",
        ["toigo_blunt_bob_with_bangs"] = "Bob, gerade, mit Pony",
        ["toigo_curled_under_bob"] = "Bob, nach innen",
        ["toigo_curled_under_bob_with_bangs"] = "Bob, nach innen, mit Pony",
        ["toigo_inverted_bob"] = "Bob, vorne länger",
        ["toigo_inverted_bob_with_bangs"] = "Bob, vorne länger, mit Pony",
        ["toigo_lace_frill_socks"] = "Rüschensöckchen",
        ["toigo_leg_warmer_socks"] = "Stulpen",
    };

    private static readonly HashSet<string> Skip = new()
    {
        "jujube_bag_on_head", "toigo_maga_hat", "culturalibre_heroine_boots_4",          // unpassend bzw. CC-BY
        "grinsegold_female_pirate_boots", "toigo_flats", "toigo_stiletto_booties", "culturalibre_male_boots", // sehr viele Punkte
        "scailman_semitransparent_water_boots", "cortu_cargo_pants", // durchsichtig bzw. mit Textur-Löchern
    };

    private static string SlotOf(string pack, string id) => pack switch
    {
        "shirts01" => "top",
        "pants01" or "skirts01" or "dress01" => "bottom",
        "shoes01" => "shoes",
        "hats01" => "hat",
        "hair01" => "hair",
        _ when id.Contains("top") => "top",
        _ when id.Contains("panties") || id.Contains("thong") => "bottom",
        _ when id.Contains("stocking") || id.Contains("sock") || id.Contains("pantyhose") || id.Contains("warmer") => "legs",
        _ => ""
    };

    /// <summary>Testmodus --mh-clothes packs-ordner ziel.</summary>
    public static string Build(string packs, string outFile)
    {
        var log = new System.Text.StringBuilder();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var items = new List<(string id, string name, string slot, string author, int z, List<int> refs, List<float> w, List<float> off, (int, int, float)[] sc, List<int> faces, List<int> del)>();
        var packLic = new Dictionary<string, string>();
        foreach (var json in Directory.GetFiles(packs, "*.json", SearchOption.AllDirectories))
            using (var doc = JsonDocument.Parse(File.ReadAllText(json)))
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("license", out var l)) packLic[p.Name] = l.GetString() ?? "";
        foreach (var file in Directory.GetFiles(packs, "*.mhclo", SearchOption.AllDirectories).OrderBy(f => f))
        {
            string id = Path.GetFileNameWithoutExtension(file);
            string pack = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(file)))!)!;
            if (Skip.Contains(id) || id.Contains("fishnet") || id.Contains("armsleeve")) continue;
            string slot = SlotOf(pack, id);
            if (slot == "") { log.AppendLine($"übersprungen (kein Bereich): {id}"); continue; }
            var lines = File.ReadAllLines(file);
            // Lizenz: maßgeblich sind die Pack-Metadaten (Asset-Repository, „shared under CC0“); der Dateikopf enthält oft nur die
            // Vorgabe des Werkzeugs (AGPL3). Stücke, deren Datei ausdrücklich CC BY nennt, bleiben vorsichtshalber draußen.
            string head = lines.FirstOrDefault(l => l.StartsWith("# license"))?[9..].Trim().TrimStart(':').Trim() ?? "";
            string lic = packLic.TryGetValue(id, out var pl) ? pl : head;
            if (lic.Replace("-", "").ToUpperInvariant() != "CC0" || head.ToUpperInvariant().StartsWith("CC BY") || head.ToUpperInvariant().StartsWith("CC-BY"))
            { log.AppendLine($"übersprungen (Lizenz Pack {lic}, Datei {head}): {id}"); continue; }
            string author = lines.FirstOrDefault(l => l.StartsWith("# author"))?[8..].Trim() ?? id.Split('_')[0];
            string obj = lines.First(l => l.StartsWith("obj_file"))[8..].Trim();
            int z = int.TryParse(lines.FirstOrDefault(l => l.StartsWith("z_depth"))?[7..].Trim(), out var zz) ? zz : 50;
            var sc = new (int, int, float)[3];
            foreach (var (key, ax) in new[] { ("x_scale", 0), ("y_scale", 1), ("z_scale", 2) })
            {
                var t = lines.FirstOrDefault(l => l.StartsWith(key))?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                sc[ax] = t != null ? (int.Parse(t[1]), int.Parse(t[2]), float.Parse(t[3], inv)) : (0, 0, 0f);
            }
            var refs = new List<int>(); var w = new List<float>(); var off = new List<float>(); var del = new List<int>();
            string mode = "";
            foreach (var raw in lines)
            {
                var l = raw.Trim();
                if (l.StartsWith("verts")) { mode = "v"; continue; }
                if (l.StartsWith("delete_verts")) { mode = "d"; continue; }
                if (l == "" || l.StartsWith('#')) continue;
                if (char.IsLetter(l[0])) { mode = ""; continue; }
                var t = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (mode == "v")
                {
                    if (t.Length >= 9)
                    {
                        for (int k = 0; k < 3; k++) refs.Add(int.Parse(t[k]));
                        for (int k = 3; k < 6; k++) w.Add(float.Parse(t[k], inv));
                        for (int k = 6; k < 9; k++) off.Add(float.Parse(t[k], inv));
                    }
                    else { int v = int.Parse(t[0]); refs.AddRange(new[] { v, v, v }); w.AddRange(new[] { 1f, 0f, 0f }); off.AddRange(new[] { 0f, 0f, 0f }); }
                }
                else if (mode == "d")
                {
                    for (int k = 0; k < t.Length; k++)
                        if (k + 2 < t.Length && t[k + 1] == "-") { int a = int.Parse(t[k]), b = int.Parse(t[k + 2]); for (int v = a; v <= b; v++) del.Add(v); k += 2; }
                        else if (t[k] != "-") del.Add(int.Parse(t[k]));
                }
            }
            // Flächen aus der OBJ-Datei (Punktreihenfolge = verts der mhclo)
            var faces = new List<int>(); int objVerts = 0;
            foreach (var l in File.ReadLines(Path.Combine(Path.GetDirectoryName(file)!, obj)))
            {
                if (l.StartsWith("v ")) objVerts++;
                else if (l.StartsWith("f "))
                {
                    var idx = l[2..].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => int.Parse(x.Split('/')[0]) - 1).ToList();
                    for (int k = 1; k + 1 < idx.Count; k += 2)   // Vielecke als Fächer aus Vierecken/Dreiecken
                    {
                        if (k + 2 < idx.Count) faces.AddRange(new[] { idx[0], idx[k], idx[k + 1], idx[k + 2] });
                        else faces.AddRange(new[] { idx[0], idx[k], idx[k + 1], -1 });
                    }
                }
            }
            if (objVerts != refs.Count / 3) { log.AppendLine($"übersprungen (OBJ {objVerts} ≠ mhclo {refs.Count / 3}): {id}"); continue; }
            string name = Names.TryGetValue(id, out var de) ? de : char.ToUpper(id[(id.IndexOf('_') + 1)..][0]) + id[(id.IndexOf('_') + 2)..].Replace('_', ' ').Replace('-', ' ');
            items.Add((id, name, slot, author, z, refs, w, off, sc, faces, del));
        }
        using (var fs = File.Create(outFile))
        using (var gz = new GZipStream(fs, CompressionLevel.SmallestSize))
        using (var bw = new BinaryWriter(gz))
        {
            bw.Write("MHCL1"); bw.Write(items.Count);
            foreach (var it in items)
            {
                bw.Write(it.id); bw.Write(it.name); bw.Write(it.slot); bw.Write(it.author); bw.Write(it.z);
                bw.Write(it.refs.Count / 3);
                foreach (var v in it.refs) bw.Write(v);
                foreach (var v in it.w) bw.Write(v);
                foreach (var v in it.off) bw.Write(v);
                foreach (var (a, b, d) in it.sc) { bw.Write(a); bw.Write(b); bw.Write(d); }
                bw.Write(it.faces.Count); foreach (var v in it.faces) bw.Write(v);
                bw.Write(it.del.Count); foreach (var v in it.del) bw.Write(v);
            }
        }
        foreach (var g in items.GroupBy(i => i.slot)) log.AppendLine($"{g.Key}: {g.Count()} – " + string.Join(", ", g.Select(i => i.name)));
        log.AppendLine($"Stücke {items.Count}, Punkte {items.Sum(i => i.refs.Count / 3)}, Datei {new FileInfo(outFile).Length / 1024} KB");
        return log.ToString();
    }
}
