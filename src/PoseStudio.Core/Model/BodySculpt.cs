using System.Numerics;
using PoseStudio.Geometry;

namespace PoseStudio.Model;

/// <summary>Bauart: Mensch, Anime oder gesichtslose Figur im glatten Anzug.</summary>
internal enum SculptKind { Human, Anime, Suit }

/// <summary>Nahtloser Körper der Stile „Mensch“ und „Anime“: Rumpf, Muskeln, Arme, Beine, Hände, Füße und Kopf sind
/// Abstandsfelder, die weich ineinander übergehen; daraus entsteht eine durchgehende Haut (Surface Nets, danach genau auf
/// die Oberfläche geschoben, Normalen aus dem Feld). Gebaut wird in einer A-Haltung, damit Achseln und Schritt frei liegen;
/// die Punkte hängen mit Gewichten an den vorhandenen Gelenken.
/// Koordinaten: Becken-System in Metern (Y oben, Blick nach +Z, links = +X). Ergebnis je Körperform wird aufgehoben.</summary>
internal sealed class BodySculpt
{
    /// <summary>Hautstück: Punkte, Normalen, Dreiecke.</summary>
    public sealed class Skin
    {
        public List<Vector3> P = new(), N = new();
        public List<int> T = new();
        /// <summary>Aufteilung nach Gelenken mit Gewichten (füllt die Figur beim ersten Gebrauch).</summary>
        public List<Piece>? Prepared;
    }

    /// <summary>Teil eines Hautstücks an einem Gelenk: je Punkt 4 Gelenke, Gewichte, Lage und Normale im Gelenk-System.</summary>
    public sealed record Piece(string Joint, MeshGeometry3D Mesh, string?[] J, double[] W, Point3D[] P, Vector3D[] N);

    private const float Deg = MathF.PI / 180;
    private const float ArmSpread = 36, LegSpread = 9;
    // Schnitte zwischen den unterschiedlich feinen Netzen (Becken-Höhe am Hals, Strecke entlang Arm/Bein); die Stücke überlappen etwas
    private float NeckCut => _female ? 0.566f : 0.594f;
    private const float ArmCut = 0.535f, LegCut = 0.852f, Overlap = 0.004f;

    private readonly bool _female, _smooth, _anime, _suit;
    private readonly Proportions _s;
    private readonly float _bust, _glute, _w;
    private readonly Tube _torso, _arm, _leg, _palm, _jaw;
    /// <summary>Hand ist im Netz um diesen Faktor kleiner als das Fingerskelett.</summary>
    public readonly float HandK;
    private readonly float _footK;
    private readonly float _shoulderX, _hipX;

    public readonly Dictionary<string, Matrix4x4> Bind = new();
    private readonly Matrix4x4[] _armInv = new Matrix4x4[2], _legInv = new Matrix4x4[2], _wristInv = new Matrix4x4[2], _ankleInv = new Matrix4x4[2];
    private readonly Bone[][] _fingers = new Bone[2][];

    private readonly record struct Bone(string Joint, int Finger, int Seg, Vector3 A, Vector3 B, float Ra, float Rb);

    public Skin Body { get; private set; } = new();
    /// <summary>Oberkörper mit Schultern und Achseln: feineres Netz als der übrige Körper.</summary>
    public Skin Chest { get; private set; } = new();
    public Skin Head { get; private set; } = new();
    public Skin[] Hands { get; } = new Skin[2];
    public Skin[] Feet { get; } = new Skin[2];
    private readonly Skin?[] _socks = new Skin?[2];
    /// <summary>Gesicht bzw. Nähte: Teile im Kopf-System und Nähte im Becken-System.</summary>
    public List<(MaterialKind Kind, Skin Mesh)> Face { get; } = new();
    public List<Skin> Seams { get; } = new();

    // ------------------------------------------------------------------ Zwischenspeicher

    private static readonly List<(string Key, BodySculpt S)> Cache = new();

    public static BodySculpt For(bool female, SculptKind kind, Proportions p)
    {
        string key = $"{female}|{kind}|{FormattableString.Invariant($"{p.Bust:F1}|{p.Waist:F1}|{p.Hips:F1}|{p.Glutes:F1}|{p.Belly:F1}|{p.Thighs:F1}|{p.Calves:F1}|{p.UpperArms:F1}")}";
        lock (Cache)
        {
            int i = Cache.FindIndex(c => c.Key == key);
            if (i >= 0) { var hit = Cache[i]; Cache.RemoveAt(i); Cache.Add(hit); return hit.S; }
        }
        var s = new BodySculpt(female, kind, p.Clone());
        lock (Cache) { Cache.Add((key, s)); if (Cache.Count > 6) Cache.RemoveAt(0); }
        return s;
    }

    /// <summary>Abweichende Gelenkabstände: Schultern und Hüften passend zum Körperbau.</summary>
    public static Dictionary<string, Vector3D> Offsets(bool female) => new()
    {
        ["shoulder_l"] = new Vector3D(ShoulderX(female), 0.245, -0.008), ["shoulder_r"] = new Vector3D(-ShoulderX(female), 0.245, -0.008),
        ["hip_l"] = new Vector3D(HipX(female), -0.05, 0), ["hip_r"] = new Vector3D(-HipX(female), -0.05, 0),
    };
    private static float ShoulderX(bool female) => female ? 0.164f : 0.188f;
    private static float HipX(bool female) => female ? 0.088f : 0.086f;

    // ------------------------------------------------------------------ Aufbau

    private BodySculpt(bool female, SculptKind kind, Proportions p, bool headOnly = false)
    {
        _female = female; _s = p; _anime = kind == SculptKind.Anime; _suit = kind == SculptKind.Suit;
        _smooth = kind != SculptKind.Human; // ruhigere Oberfläche
        _bust = (float)p.Bust / 100; _glute = (float)p.Glutes / 100;
        _w = female ? 0.9f : 1f;
        HandK = (float)BodyBuilder.HandK(female);
        _footK = female ? 0.95f : 1.04f;
        _shoulderX = ShoulderX(female); _hipX = HipX(female);
        _torso = TorsoTube(); _arm = ArmTube(); _leg = LegTube(); _palm = PalmTube(); _jaw = JawTube();
        BuildBind();
        if (!headOnly) BuildMeshes();
    }

    private void BuildBind()
    {
        Bind["pelvis"] = Matrix4x4.Identity;
        Bind["spine"] = Matrix4x4.CreateTranslation(0, 0.08f, 0);
        Bind["chest"] = Matrix4x4.CreateTranslation(0, 0.25f, 0);
        Bind["neck"] = Matrix4x4.CreateTranslation(0, 0.54f, 0);
        Bind["head"] = Matrix4x4.CreateTranslation(0, 0.63f, 0);
        for (int i = 0; i < 2; i++)
        {
            int s = i == 0 ? 1 : -1; string sfx = s > 0 ? "_l" : "_r";
            var sh = Matrix4x4.CreateRotationZ(s * ArmSpread * Deg) * Matrix4x4.CreateTranslation(s * _shoulderX, 0.495f, -0.008f);
            var el = Matrix4x4.CreateTranslation(0, -0.29f, 0) * sh;
            var wr = Matrix4x4.CreateTranslation(0, -0.27f, 0) * el;
            var hip = Matrix4x4.CreateRotationZ(s * LegSpread * Deg) * Matrix4x4.CreateTranslation(s * _hipX, -0.05f, 0);
            var knee = Matrix4x4.CreateTranslation(0, -0.44f, 0) * hip;
            var ank = Matrix4x4.CreateTranslation(0, -0.43f, 0) * knee;
            Bind["shoulder" + sfx] = sh; Bind["elbow" + sfx] = el; Bind["wrist" + sfx] = wr;
            Bind["hip" + sfx] = hip; Bind["knee" + sfx] = knee; Bind["ankle" + sfx] = ank;
            _armInv[i] = Inv(sh); _legInv[i] = Inv(hip); _wristInv[i] = Inv(wr); _ankleInv[i] = Inv(ank);

            // Finger: Ruhehaltung des Skeletts, zusätzlich gespreizt (sonst verschmelzen sie)
            var bones = new List<Bone>();
            Vector3 L(Matrix4x4 m, Vector3 v) => Vector3.Transform(v, m * _wristInv[i]) / HandK;
            float thin = _female ? 0.9f : 1f;
            double[] curl = { 12, 18, 10 }; float[] extra = { 7, 1.5f, -4, -10 };
            for (int f = 1; f <= 4; f++)
            {
                var par = wr;
                for (int k = 0; k < 3; k++)
                {
                    var off = k == 0 ? new Vector3(0, (float)HandGeometry.BaseY[f - 1], (float)HandGeometry.BaseZ[f - 1])
                                     : new Vector3(0, -(float)(HandGeometry.Length[f - 1] * HandGeometry.SegFrac[k - 1]), 0);
                    var rest = Matrix4x4.CreateRotationZ(-s * (float)curl[k] * Deg);
                    if (k == 0) rest = Matrix4x4.CreateRotationX(-extra[f - 1] * Deg) * rest * Matrix4x4.CreateRotationX(-(float)HandGeometry.Fan[f - 1] * Deg);
                    par = rest * Matrix4x4.CreateTranslation(off * HandK) * par;
                    string id = $"{HandGeometry.Ids[f]}{k + 1}{sfx}";
                    Bind[id] = par;
                    float len = (float)(HandGeometry.Length[f - 1] * HandGeometry.SegFrac[k]), r = (float)HandGeometry.Radius[f - 1] * thin;
                    float[] rr = { 1f, 0.93f, 0.86f, 0.74f };
                    bones.Add(new Bone(id, f, k, L(par, default), L(par, new Vector3(0, -(k == 2 ? len - r * 0.6f : len) * HandK, 0)), r * rr[k], r * rr[k + 1]));
                }
            }
            var tp = wr;
            for (int k = 0; k < 3; k++)
            {
                var o = k == 0 ? HandGeometry.ThumbBase(s) : new Vector3D(0, -HandGeometry.ThumbLen[k - 1], 0);
                var rest = k == 0 ? ToM4(HandGeometry.ThumbRest(s)) : Matrix4x4.CreateRotationZ(-s * (k == 1 ? 8 : 10) * Deg);
                tp = rest * Matrix4x4.CreateTranslation(V(o) * HandK) * tp;
                string id = $"thumb{k + 1}{sfx}";
                Bind[id] = tp;
                float r = (float)HandGeometry.ThumbRad[k] * thin, r1 = k < 2 ? (float)HandGeometry.ThumbRad[k + 1] * thin : r * 0.8f;
                bones.Add(new Bone(id, 0, k, L(tp, default), L(tp, new Vector3(0, -(float)(HandGeometry.ThumbLen[k] - (k == 2 ? r * 0.6 : 0)) * HandK, 0)), r, r1));
            }
            _fingers[i] = bones.ToArray();
        }
    }

    private static Matrix4x4 Inv(Matrix4x4 m) { Matrix4x4.Invert(m, out var r); return r; }
    private static Vector3 V(Vector3D v) => new((float)v.X, (float)v.Y, (float)v.Z);
    private static Matrix4x4 ToM4(Matrix3D m) => new((float)m.M11, (float)m.M12, (float)m.M13, 0, (float)m.M21, (float)m.M22, (float)m.M23, 0,
        (float)m.M31, (float)m.M32, (float)m.M33, 0, (float)m.OffsetX, (float)m.OffsetY, (float)m.OffsetZ, 1);

    /// <summary>Netzgröße eines Gelenks im Bind (Hand und Finger sind kleiner gebaut, die Figur skaliert sie wieder).</summary>
    public float LocalScale(string joint) => joint.StartsWith("wrist") || HandGeometry.Ids.Any(joint.StartsWith) ? HandK : 1f;

    // ------------------------------------------------------------------ Querschnitte

    /// <summary>Schlauch entlang Y mit elliptischem Querschnitt, vorne und hinten verschieden tief; weich interpoliert.</summary>
    private sealed class Tube
    {
        public readonly float Y0, Y1; private readonly float _inv; private readonly Vector4[] _t; private readonly float _cap0, _cap1; private readonly Vector4 _e0, _e1;

        /// <summary>rows: Höhe, halbe Breite, Mitte Z, Tiefe vorne, Tiefe hinten (aufsteigend).</summary>
        public Tube((float y, float rx, float c, float rf, float rb)[] rows, float cap0, float cap1, Func<float, Vector4, Vector4>? shape = null, float blur = 0.014f)
        {
            rows = rows.OrderBy(r => r.y).ToArray();
            Y0 = rows[0].y; Y1 = rows[^1].y; _cap0 = cap0; _cap1 = cap1;
            int n = Math.Max(24, (int)((Y1 - Y0) / 0.003f)) + 1;
            float h = (Y1 - Y0) / (n - 1); _inv = 1 / h;
            var v = rows.Select(r => new Vector4(r.rx, r.c, r.rf, r.rb)).ToArray();
            var tan = new Vector4[rows.Length];
            for (int i = 0; i < rows.Length; i++)
            {
                int a = Math.Max(0, i - 1), b = Math.Min(rows.Length - 1, i + 1);
                tan[i] = (v[b] - v[a]) / (rows[b].y - rows[a].y);
            }
            var t = new Vector4[n]; int k = 0;
            for (int i = 0; i < n; i++)
            {
                float y = Y0 + i * h;
                while (k < rows.Length - 2 && y > rows[k + 1].y) k++;
                float d = rows[k + 1].y - rows[k].y, u = Math.Clamp((y - rows[k].y) / d, 0, 1), u2 = u * u, u3 = u2 * u;
                t[i] = v[k] * (2 * u3 - 3 * u2 + 1) + tan[k] * d * (u3 - 2 * u2 + u) + v[k + 1] * (3 * u2 - 2 * u3) + tan[k + 1] * d * (u3 - u2);
                if (shape != null) t[i] = shape(y, t[i]);
            }
            // Krümmungssprünge der Stützstellen glätten (sonst Streifen im Licht)
            int rad = Math.Max(1, (int)(blur / h / 2));
            for (int pass = 0; pass < 3; pass++)
            {
                var q = new Vector4[n];
                for (int i = 0; i < n; i++)
                {
                    int r = Math.Min(rad, Math.Min(i, n - 1 - i)); var sum = Vector4.Zero;
                    for (int j = -r; j <= r; j++) sum += t[i + j];
                    q[i] = sum / (2 * r + 1);
                }
                t = q;
            }
            _t = t; _e0 = (t[3] - t[0]) / (3 * h); _e1 = (t[^1] - t[^4]) / (3 * h);
        }

        public Vector4 At(float y)
        {
            float f = Math.Clamp((y - Y0) * _inv, 0, _t.Length - 1.001f); int i = (int)f;
            return Vector4.Lerp(_t[i], _t[i + 1], f - i);
        }

        private static float Soft(float v, float min) => min + (v - min + MathF.Sqrt((v - min) * (v - min) + min * min * 0.02f)) / 2;

        public float D(Vector3 p, float cx = 0)
        {
            var s = At(p.Y);
            float dy = p.Y < Y0 ? p.Y - Y0 : p.Y > Y1 ? p.Y - Y1 : 0;
            // Enden: halbes Ellipsoid (runde Kuppe), das mit der Neigung der Wand beginnt – sonst Kante beim Übergang
            if (dy != 0)
            {
                var e = dy < 0 ? _e0 : _e1; float g = dy / (1 + Math.Abs(dy) / 0.03f);
                var q = s + e * g; var lo = s * 0.35f;
                s = new Vector4(Soft(q.X, lo.X), q.Y, Soft(q.Z, lo.Z), Soft(q.W, lo.W));
            }
            float z = p.Z - s.Y;
            return Ell(new Vector3(p.X - cx, dy, z), new Vector3(s.X, dy < 0 ? _cap0 : _cap1, z > 0 ? s.Z : s.W));
        }
    }

    private static float Tri(float y, float c, float r) { float t = Math.Max(0, 1 - Math.Abs(y - c) / r); return t * t * (3 - 2 * t); }

    private Tube TorsoTube()
    {
        float waist = (float)_s.Waist / 100 - 1, hips = (float)_s.Hips / 100 - 1, belly = (float)_s.Belly / 100 - 1, chest = _female ? 0 : _bust - 1, gl = _glute - 1;
        Vector4 Shape(float y, Vector4 v)
        {
            float w = Tri(y, 0.18f, 0.13f), h = Tri(y, -0.04f, 0.15f), b = Tri(y, 0.12f, 0.16f), c = Tri(y, 0.40f, 0.14f), g = Tri(y, -0.06f, 0.1f);
            v.X *= 1 + waist * w + hips * h + belly * b * 0.25f;
            v.Z *= 1 + waist * w * 0.8f + hips * h * 0.3f + belly * b * 1.15f + chest * c * 0.3f;
            v.W *= 1 + waist * w * 0.6f + hips * h * 0.3f + chest * c * 0.1f + gl * g * 0.2f;
            return v;
        }
        return _female
            ? new Tube(new[]
            {
                (-0.100f, 0.104f, -0.009f, 0.074f, 0.082f), (-0.070f, 0.142f, -0.008f, 0.088f, 0.096f),
                (-0.020f, 0.160f, -0.008f, 0.094f, 0.100f), (0.030f, 0.153f, -0.006f, 0.092f, 0.090f), (0.080f, 0.136f, -0.002f, 0.087f, 0.078f),
                (0.130f, 0.121f, 0.001f, 0.082f, 0.070f), (0.180f, 0.114f, 0.001f, 0.080f, 0.070f), (0.230f, 0.118f, -0.003f, 0.084f, 0.077f),
                (0.290f, 0.130f, -0.008f, 0.090f, 0.086f), (0.350f, 0.139f, -0.014f, 0.092f, 0.090f), (0.410f, 0.140f, -0.020f, 0.086f, 0.088f),
                (0.460f, 0.128f, -0.024f, 0.073f, 0.078f), (0.495f, 0.106f, -0.026f, 0.057f, 0.066f), (0.530f, 0.070f, -0.026f, 0.043f, 0.050f),
            }, 0.045f, 0.045f, Shape, 0.03f)
            : new Tube(new[]
            {
                (-0.100f, 0.098f, -0.007f, 0.076f, 0.082f), (-0.070f, 0.134f, -0.008f, 0.090f, 0.096f),
                (-0.020f, 0.150f, -0.008f, 0.096f, 0.098f), (0.030f, 0.147f, -0.004f, 0.096f, 0.092f), (0.080f, 0.140f, 0.000f, 0.094f, 0.086f),
                (0.130f, 0.135f, 0.001f, 0.093f, 0.082f), (0.180f, 0.135f, 0.000f, 0.095f, 0.084f), (0.230f, 0.141f, -0.004f, 0.100f, 0.090f),
                (0.290f, 0.150f, -0.010f, 0.102f, 0.096f), (0.350f, 0.157f, -0.016f, 0.104f, 0.100f), (0.410f, 0.158f, -0.022f, 0.100f, 0.100f),
                (0.460f, 0.154f, -0.026f, 0.090f, 0.093f), (0.500f, 0.128f, -0.028f, 0.069f, 0.078f), (0.535f, 0.085f, -0.028f, 0.050f, 0.060f),
            }, 0.045f, 0.045f, Shape, 0.03f);
    }

    private Tube ArmTube()
    {
        float up = (float)_s.UpperArms / 100 - 1;
        Vector4 Shape(float y, Vector4 v) { float g = 1 + up * Tri(y, -0.11f, 0.17f); return new Vector4(v.X * g, v.Y, v.Z * g, v.W * g); }
        // x = seitlich, z = vorne/hinten; das Handgelenk ist in der Ebene der Handfläche (z) breiter
        return _female
            ? new Tube(new[]
            {
                (0.000f, 0.037f, 0.000f, 0.041f, 0.041f), (-0.040f, 0.042f, 0.001f, 0.045f, 0.045f), (-0.090f, 0.041f, 0.002f, 0.043f, 0.043f), (-0.150f, 0.037f, 0.003f, 0.041f, 0.040f),
                (-0.220f, 0.033f, 0.002f, 0.036f, 0.036f), (-0.285f, 0.032f, -0.001f, 0.032f, 0.034f), (-0.335f, 0.034f, 0.002f, 0.036f, 0.034f), (-0.390f, 0.031f, 0.002f, 0.033f, 0.031f),
                (-0.460f, 0.024f, 0.001f, 0.026f, 0.026f), (-0.520f, 0.018f, 0.000f, 0.023f, 0.023f), (-0.560f, 0.0165f, 0.000f, 0.0235f, 0.0235f), (-0.580f, 0.0165f, 0.000f, 0.025f, 0.025f),
            }, 0.02f, 0.038f, Shape)
            : new Tube(new[]
            {
                (0.000f, 0.047f, 0.000f, 0.053f, 0.053f), (-0.040f, 0.055f, 0.002f, 0.058f, 0.057f), (-0.090f, 0.054f, 0.003f, 0.056f, 0.055f), (-0.150f, 0.047f, 0.005f, 0.052f, 0.050f),
                (-0.220f, 0.041f, 0.003f, 0.046f, 0.044f), (-0.285f, 0.039f, -0.001f, 0.039f, 0.041f), (-0.335f, 0.044f, 0.003f, 0.045f, 0.041f), (-0.390f, 0.040f, 0.003f, 0.042f, 0.039f),
                (-0.460f, 0.031f, 0.001f, 0.034f, 0.033f), (-0.520f, 0.022f, 0.000f, 0.029f, 0.029f), (-0.560f, 0.020f, 0.000f, 0.029f, 0.029f), (-0.580f, 0.020f, 0.000f, 0.030f, 0.030f),
            }, 0.02f, 0.048f, Shape);
    }

    private Tube LegTube()
    {
        float th = (float)_s.Thighs / 100 - 1, ca = (float)_s.Calves / 100 - 1, hi = (float)_s.Hips / 100 - 1;
        Vector4 Shape(float y, Vector4 v)
        {
            float g = 1 + th * Tri(y, -0.13f, 0.28f) + hi * 0.45f * Tri(y, -0.02f, 0.16f) + ca * Tri(y, -0.6f, 0.19f);
            return new Vector4(v.X * g, v.Y, v.Z * g, v.W * g);
        }
        return _female
            ? new Tube(new[]
            {
                (0.000f, 0.075f, -0.004f, 0.078f, 0.081f), (-0.060f, 0.086f, -0.002f, 0.086f, 0.092f), (-0.120f, 0.086f, 0.001f, 0.085f, 0.088f), (-0.200f, 0.078f, 0.004f, 0.079f, 0.080f),
                (-0.300f, 0.063f, 0.004f, 0.066f, 0.066f), (-0.380f, 0.052f, 0.003f, 0.056f, 0.055f), (-0.440f, 0.047f, 0.002f, 0.053f, 0.050f), (-0.490f, 0.045f, -0.004f, 0.050f, 0.050f),
                (-0.550f, 0.048f, -0.011f, 0.049f, 0.056f), (-0.610f, 0.047f, -0.014f, 0.046f, 0.055f), (-0.690f, 0.038f, -0.012f, 0.040f, 0.043f), (-0.770f, 0.029f, -0.008f, 0.034f, 0.033f),
                (-0.830f, 0.025f, -0.006f, 0.032f, 0.030f), (-0.870f, 0.026f, -0.005f, 0.035f, 0.032f), (-0.890f, 0.027f, -0.004f, 0.037f, 0.034f),
            }, 0.03f, 0.080f, Shape)
            : new Tube(new[]
            {
                (0.000f, 0.073f, -0.002f, 0.081f, 0.081f), (-0.060f, 0.086f, 0.000f, 0.090f, 0.092f), (-0.120f, 0.087f, 0.003f, 0.091f, 0.089f), (-0.200f, 0.081f, 0.006f, 0.086f, 0.083f),
                (-0.300f, 0.069f, 0.006f, 0.073f, 0.071f), (-0.380f, 0.058f, 0.004f, 0.062f, 0.060f), (-0.440f, 0.053f, 0.003f, 0.058f, 0.055f), (-0.490f, 0.051f, -0.004f, 0.055f, 0.056f),
                (-0.550f, 0.056f, -0.012f, 0.054f, 0.063f), (-0.610f, 0.055f, -0.015f, 0.050f, 0.061f), (-0.690f, 0.044f, -0.012f, 0.045f, 0.048f), (-0.770f, 0.034f, -0.008f, 0.039f, 0.038f),
                (-0.830f, 0.030f, -0.006f, 0.037f, 0.034f), (-0.870f, 0.031f, -0.005f, 0.040f, 0.037f), (-0.890f, 0.032f, -0.004f, 0.042f, 0.038f),
            }, 0.03f, 0.080f, Shape);
    }

    private Tube PalmTube() => new(new[]
    {
        (-0.008f, 0.0160f, 0.000f, 0.0245f, 0.0245f), (-0.025f, 0.0175f, 0.001f, 0.031f, 0.030f), (-0.055f, 0.0155f, 0.001f, 0.037f, 0.036f),
        (-0.080f, 0.0125f, 0.001f, 0.036f, 0.035f), (-0.090f, 0.0110f, 0.001f, 0.033f, 0.032f),
    }, 0.008f, 0.014f, null, 0.008f);

    /// <summary>Gesicht vom Kinn bis zur Stirn (Kopf-System).</summary>
    private Tube JawTube() => _anime ? new Tube(_female
            ? new[]
            {
                (0.026f, 0.0280f, 0.037f, 0.0310f, 0.0340f), (0.038f, 0.0425f, 0.030f, 0.0425f, 0.0430f), (0.054f, 0.0545f, 0.021f, 0.0540f, 0.0530f), (0.074f, 0.0640f, 0.013f, 0.0630f, 0.0620f),
                (0.098f, 0.0705f, 0.007f, 0.0680f, 0.0710f), (0.130f, 0.0710f, 0.001f, 0.0750f, 0.0760f),
            }
            : new[]
            {
                (0.022f, 0.0290f, 0.038f, 0.0325f, 0.0340f), (0.036f, 0.0465f, 0.030f, 0.0440f, 0.0440f), (0.054f, 0.0590f, 0.021f, 0.0545f, 0.0540f), (0.074f, 0.0670f, 0.013f, 0.0630f, 0.0620f),
                (0.098f, 0.0705f, 0.007f, 0.0685f, 0.0710f), (0.130f, 0.0710f, 0.001f, 0.0755f, 0.0760f),
            }, 0.013f, 0.055f, null, 0.010f) : _female
        ? new Tube(new[]
        {
            (0.024f, 0.037f, 0.035f, 0.045f, 0.044f), (0.042f, 0.0505f, 0.025f, 0.058f, 0.053f),
            (0.062f, 0.0590f, 0.017f, 0.066f, 0.060f), (0.085f, 0.0635f, 0.011f, 0.072f, 0.067f), (0.112f, 0.0655f, 0.006f, 0.077f, 0.075f), (0.140f, 0.062f, 0.000f, 0.077f, 0.072f),
        }, 0.020f, 0.055f, null, 0.010f)
        : new Tube(new[]
        {
            (0.020f, 0.043f, 0.034f, 0.049f, 0.047f), (0.040f, 0.056f, 0.022f, 0.062f, 0.055f),
            (0.062f, 0.063f, 0.014f, 0.069f, 0.061f), (0.085f, 0.067f, 0.009f, 0.075f, 0.068f), (0.112f, 0.0695f, 0.005f, 0.080f, 0.077f), (0.140f, 0.066f, 0.000f, 0.081f, 0.076f),
        }, 0.022f, 0.058f, null, 0.010f);

    /// <summary>Querschnitt des Rumpfs (Taillenring für Röcke).</summary>
    public BodyBuilder.Sec TorsoAt(double y)
    {
        var v = _torso.At((float)y);
        return new BodyBuilder.Sec(y, v.X, (v.Z + v.W) / 2, v.Y + (v.Z - v.W) / 2);
    }

    // ------------------------------------------------------------------ Abstandsfelder

    private static float Ell(Vector3 p, Vector3 r)
    {
        var a = p / r; float k0 = a.Length();
        if (k0 < 1e-4f) return -Math.Min(r.X, Math.Min(r.Y, r.Z));
        return k0 * (k0 - 1) / (a / r).Length();
    }

    private static float Cap(Vector3 p, Vector3 a, Vector3 b, float ra, float rb)
    {
        var ab = b - a; float t = Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
        return (p - a - ab * t).Length() - (ra + (rb - ra) * t);
    }

    /// <summary>Weiche Vereinigung (kubisch).</summary>
    private static float Uni(float a, float b, float k)
    {
        float h = Math.Max(k - Math.Abs(a - b), 0) / k;
        return Math.Min(a, b) - h * h * h * k / 6;
    }
    private static float Sub(float a, float b, float k) => -Uni(-a, b, k);
    private static float Gauss(float x, float w) => MathF.Exp(-x * x / (w * w));
    private static float SStep(float a, float b, float x) { float t = Math.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }

    private Vector3 ArmL(int i, Vector3 p) => Vector3.Transform(p, _armInv[i]);
    private Vector3 LegL(int i, Vector3 p) => Vector3.Transform(p, _legInv[i]);

    /// <summary>Rumpf mit Hals, Schultergürtel, Brust und Gesäß (ohne Arme und Beine).</summary>
    private float TorsoD(Vector3 p)
    {
        float d = _torso.D(p);
        d = Uni(d, NeckD(p), 0.045f);
        for (int s = 1; s >= -1; s -= 2)
        {
            var q = new Vector3(p.X * s, p.Y, p.Z);
            if (_female)
            {
                // Trapez, Schultergürtel
                d = Uni(d, Cap(q, new(0.010f, 0.575f, -0.028f), new(0.130f, 0.506f, -0.018f), 0.021f, 0.024f), 0.05f);
            }
            else
            {
                d = Uni(d, Cap(q, new(0.012f, 0.592f, -0.028f), new(0.145f, 0.512f, -0.022f), 0.032f, 0.032f), 0.055f);
                // Brustmuskel und breiter Rückenmuskel, flach
                d = Uni(d, Ell(q - new Vector3(0.070f, 0.416f, 0.030f), new Vector3(0.082f, 0.075f, 0.048f * (0.6f + 0.4f * _bust))), 0.06f);
                d = Uni(d, Ell(q - new Vector3(0.098f, 0.360f, -0.050f), new Vector3(0.060f, 0.130f, 0.050f)), 0.06f);
            }
            if (q.Y < 0.12f)
            {
                float g = _glute, gx = _female ? 1f : 0.9f;
                d = Uni(d, Ell(q - new Vector3(0.070f, -0.070f, -0.050f - (g - 1) * 0.03f), new Vector3(0.078f * gx, 0.082f, 0.068f) * (0.75f + 0.25f * g)), 0.05f);
            }
        }
        return d;
    }

    /// <summary>Weibliche Brust als Wölbung der Rumpfoberfläche (Höhe in Metern): oben langer flacher Auslauf Richtung
    /// Schlüsselbein, unten kürzer und voller mit weicher Falte, Spitze leicht nach außen. Wächst ohne Kante aus dem Rumpf.</summary>
    private float BreastH(Vector3 p)
    {
        if (!_female || p.Z < -0.03f || p.Y < 0.22f || p.Y > 0.54f) return 0;
        float b = Math.Max(_bust, 0.2f), size = 0.74f + 0.26f * MathF.Pow(b, 0.8f), H = 0.0400f * MathF.Pow(b, 0.85f);
        float cy = 0.350f - 0.008f * (b - 1), front = SStep(-0.03f, 0.03f, p.Z), sum = 0;
        for (int s = 1; s >= -1; s -= 2)
        {
            float x = p.X * s - 0.069f, y = p.Y - cy;
            // Schwerkraft: je höher die Wölbung, desto weiter sitzt sie nach unten versetzt
            y += 0.20f * H * Bump(x, y, size);
            sum += H * Bump(x, y, size);
        }
        return sum * front;
    }

    private static float Bump(float x, float y, float size)
    {
        float up = SStep(-0.055f, 0.075f, y);                                   // 0 = unten, 1 = oben, weich gemischt
        float u = x / ((0.067f + 0.007f * SStep(-0.04f, 0.04f, x)) * size), v = y / ((0.074f + 0.052f * up) * size);
        float r2 = u * u + v * v;
        if (r2 >= 1) return 0;
        // Rand läuft ohne Knick aus (Exponent ≥ 2), Mitte rund statt kegelförmig
        float g = MathF.Pow(1 - r2, 2f + 0.4f * up);
        return 1 - MathF.Pow(1 - g, 1.45f);
    }

    private float NeckD(Vector3 p)
    {
        float r = _anime ? (_female ? 0.0385f : 0.050f) : _female ? 0.0435f : 0.058f;
        float d = Cap(p, new(0, 0.49f, -0.030f), new(0, 0.70f, 0.002f), r * 1.1f, r * 0.98f);
        return d;
    }

    /// <summary>Feine Anatomie als kleine Verschiebung der Oberfläche (Wirbelrinne, Schlüsselbein, Kniescheibe, Ellbogen).</summary>
    private float Relief(Vector3 p)
    {
        float k = _smooth ? 0.6f : 1f, m = _female ? 1f : 1.3f, ax = Math.Abs(p.X), r = 0;
        if (p.Y > -0.03f && p.Y < 0.60f)
        {
            if (p.Z < 0) r -= 0.0065f * m * Gauss(ax, 0.020f) * SStep(-0.02f, 0.06f, p.Y) * (1 - SStep(0.40f, 0.52f, p.Y));
            else
            {
                r -= 0.0030f * m * Gauss(ax, 0.013f) * SStep(0.10f, 0.2f, p.Y) * (1 - SStep(0.44f, 0.50f, p.Y));
            }
            float cl = Cap(new Vector3(ax, p.Y, p.Z), new(0.018f, 0.515f, 0.026f), new(_shoulderX - 0.02f, 0.532f, 0.0f), 0, 0);
            r += 0.0028f * Gauss(cl, 0.013f);
        }
        return r * k;
    }

    private float LegD(int i, Vector3 p)
    {
        var q = LegL(i, p);
        float d = _leg.D(q);
        float k = _smooth ? 0.6f : 1f;
        if (q.Y < -0.36f && q.Y > -0.55f && q.Z > 0) d -= k * (0.0045f * Gauss((q - new Vector3(0, -0.432f, 0.05f)).Length(), 0.026f) - 0.0028f * Gauss((q - new Vector3(0, -0.480f, 0.045f)).Length(), 0.022f));
        return d;
    }

    private float ArmD(int i, Vector3 p)
    {
        var q = ArmL(i, p);
        float d = _arm.D(q);
        if (q.Z < 0) d -= 0.003f * Gauss((q - new Vector3(0, -0.288f, -0.034f)).Length(), 0.018f);
        return d;
    }

    /// <summary>&gt; 0: Punkt gehört eher zum Arm als zu Rumpf oder Bein.</summary>
    private float ArmSide(Vector3 p)
    {
        int i = p.X >= 0 ? 0 : 1; float t = TorsoD(p);
        if (p.Y < 0.12f) t = Math.Min(t, LegD(i, p));
        return t - ArmD(i, p);
    }

    /// <summary>Unterarm in Bau-Haltung: seitlich weit weg von Rumpf und Beinen.</summary>
    private static bool FarArm(Vector3 p) => Math.Abs(p.X) > 0.38f && p.Y > -0.15f;

    private float BodyD(Vector3 p)
    {
        // Teile, die weiter weg sind als jede Übergangsbreite, ändern das Ergebnis nicht – weglassen (Tempo)
        int i = p.X >= 0 ? 0 : 1; float ax = Math.Abs(p.X);
        if (FarArm(p)) return ArmD(i, p);
        bool low = p.Y < -0.32f;
        float d = low ? 1 : TorsoD(p);
        if (p.Y < 0.18f)
        {
            float l = LegD(i, p);
            if (ax < 0.09f) l = Uni(l, LegD(1 - i, p), 0.022f);
            d = low ? l : Uni(d, l, 0.05f);
        }
        if (!low && ax > 0.03f) d = Uni(d, ArmD(i, p), 0.055f);
        if (p.Y > 0.54f) d = Uni(d, HeadShape(p), HeadBlend); // gleicher Übergang zum Kinn wie im Kopfnetz
        return d - Relief(p) - BreastH(p);
    }

    private float HandD(int i, Vector3 p)
    {
        var q = Vector3.Transform(p, _wristInv[i]) / HandK;
        int s = i == 0 ? 1 : -1;
        float d = _palm.D(q);
        d = Uni(d, Ell(q - new Vector3(-s * 0.008f, -0.042f, 0.021f), new Vector3(0.0145f, 0.030f, 0.0155f)), 0.014f);  // Daumenballen
        d = Uni(d, Ell(q - new Vector3(-s * 0.006f, -0.045f, -0.022f), new Vector3(0.0125f, 0.032f, 0.0125f)), 0.012f); // Kleinfingerballen
        float f1 = 1, th = 1; int bi = -1;
        var b = _fingers[i];
        // zwischen den Fingern keine Verschmelzung, innerhalb eines Fingers leichte Rundung an den Gelenken
        for (int f = 1; f <= 4; f++)
        {
            float df = 1;
            for (int k = 0; k < 3; k++) { var c = b[(f - 1) * 3 + k]; df = Uni(df, Cap(q, c.A, c.B, c.Ra, c.Rb), 0.003f); }
            // Mittelhandknochen
            var root = b[(f - 1) * 3];
            df = Uni(df, Cap(q, new Vector3(0, -0.035f, root.A.Z * 0.75f), root.A, 0.009f, root.Ra * 1.04f), 0.004f);
            if (df < f1) { bi = f; }
            f1 = Uni(f1, df, 0.0025f);
        }
        for (int k = 0; k < 3; k++) { var c = b[12 + k]; th = Uni(th, Cap(q, c.A, c.B, c.Ra, c.Rb), 0.004f); }
        _ = bi;
        d = Uni(d, f1, 0.009f);
        d = Uni(d, th, 0.016f);
        return Uni(d * HandK, ArmD(i, p), 0.012f);
    }

    private float FootD(int i, Vector3 p, bool sock)
    {
        int s = i == 0 ? 1 : -1;
        var q = Vector3.Transform(p, _ankleInv[i]) / _footK; q.X *= s; // außen = +X
        float d = Ell(q - new Vector3(0, -0.046f, -0.026f), new Vector3(0.029f, 0.036f, 0.033f));                       // Ferse
        d = Uni(d, Cap(q, new(0, -0.026f, 0.014f), new(-0.004f, -0.050f, 0.098f), 0.028f, 0.021f), 0.03f);             // Spann
        d = Uni(d, Cap(q, new(0.012f, -0.062f, -0.02f), new(0.024f, -0.063f, 0.098f), 0.016f, 0.015f), 0.02f);         // Außenkante
        d = Uni(d, Ell(q - new Vector3(0.001f, -0.060f, 0.112f), new Vector3(0.042f, 0.018f, 0.036f)), 0.022f);        // Ballen
        if (sock) d = Uni(d, Ell(q - new Vector3(-0.002f, -0.063f, 0.145f), new Vector3(0.037f, 0.0145f, 0.048f)), 0.02f);
        else
        {
            float t = Cap(q, new(-0.022f, -0.063f, 0.128f), new(-0.020f, -0.066f, 0.178f), 0.0135f, 0.0115f);
            t = Uni(t, Cap(q, new(-0.004f, -0.061f, 0.130f), new(-0.001f, -0.068f, 0.178f), 0.0095f, 0.0085f), 0.002f);
            t = Uni(t, Cap(q, new(0.009f, -0.062f, 0.126f), new(0.013f, -0.069f, 0.168f), 0.009f, 0.0080f), 0.002f);
            t = Uni(t, Cap(q, new(0.021f, -0.063f, 0.120f), new(0.025f, -0.070f, 0.155f), 0.0085f, 0.0075f), 0.002f);
            t = Uni(t, Cap(q, new(0.031f, -0.064f, 0.110f), new(0.035f, -0.070f, 0.139f), 0.0085f, 0.0075f), 0.002f);
            d = Uni(d, t, 0.012f);
        }
        foreach (float mx in new[] { -0.026f, 0.027f }) d = Uni(d, Ell(q - new Vector3(mx, -0.002f - (mx > 0 ? 0.006f : 0), -0.004f), new Vector3(0.007f, 0.012f, 0.011f)), 0.014f); // Knöchel
        d = -Uni(-d, q.Y + 0.079f, 0.007f); // Sohle flach
        d *= _footK;
        return Uni(d, LegD(i, p), 0.025f);
    }

    /// <summary>Höhe des Kopf-Nullpunkts; der Kopf sitzt etwas unter dem Drehpunkt (0,63), damit der Hals nicht zu lang wirkt.</summary>
    private float HeadY => 0.63f - Drop(_anime);
    private static float Drop(bool anime) => anime ? 0.030f : 0.022f;
    /// <summary>Größe des Anime-Kopfs gegenüber seinen Maßen im Code.</summary>
    private static float AnimeK(bool female) => female ? 1.20f : 1.17f;
    private const float EyeX = 0.0312f, EyeY = 0.108f;

    /// <summary>Kopf mit Hals und Schulteransatz.</summary>
    private float HeadD(Vector3 p) => p.Y > 0.76f ? HeadShape(p) : Uni(HeadShape(p), TorsoD(p), HeadBlend);
    private float HeadBlend => _smooth ? 0.032f : 0.026f;

    /// <summary>Ohr: flache, leicht gekippte Muschel mit Vertiefung.</summary>
    private static float Ear(Vector3 e)
    {
        e = new Vector3(e.X * 0.93f + e.Z * 0.36f, e.Y, e.Z * 0.93f - e.X * 0.36f);
        float ear = Ell(e, new Vector3(0.0074f, 0.0270f - 0.004f * SStep(0, -0.02f, e.Y), 0.0155f));
        ear = Sub(ear, Ell(e - new Vector3(0.0065f, 0.003f, 0.0015f), new Vector3(0.0055f, 0.0155f, 0.0085f)), 0.004f);
        return ear;
    }

    /// <summary>Anime-Kopf (Maße vor AnimeK): runder Schädel, flächiges Gesicht, weiche Wangen, schmales Kinn, kleine Stupsnase.</summary>
    private float AnimeHead(Vector3 q, bool ears)
    {
        var a = new Vector3(Math.Abs(q.X), q.Y, q.Z);
        var (c, r) = AnimeSkull(_female);
        float d = Uni(Ell(q - c, r), _jaw.D(q), 0.035f);
        d = Uni(d, Ell(a - new Vector3(0.027f, 0.088f, 0.033f), new Vector3(0.039f, 0.052f, 0.0410f)), 0.035f); // Gesichtsfläche, trägt die Augen
        d += 0.0022f * Gauss((a - new Vector3(0.034f, 0.096f, 0.074f)).Length(), 0.017f);                       // Augenpartie leicht zurück
        d = Uni(d, Cap(q, new(0, 0.089f, 0.0730f), new(0, 0.0725f, 0.0800f), 0.0022f, 0.0032f), 0.016f);         // Nase
        d = Uni(d, Ell(q - new Vector3(0, 0.0235f, 0.0520f), new Vector3(0.0120f, 0.0100f, 0.0130f) * (_female ? 1f : 1.25f)), 0.030f); // Kinn
        return !ears ? d : Uni(d, Ear(a - new Vector3(0.0765f, 0.088f, -0.008f)), 0.010f);
    }

    private float HeadShape(Vector3 p) => HeadShape(p, true);

    private float HeadShape(Vector3 p, bool ears)
    {
        var q = p - new Vector3(0, HeadY, 0); // Kopf-System
        var a = new Vector3(Math.Abs(q.X), q.Y, q.Z);
        if (_anime) return AnimeHead(q / AnimeK(_female), ears) * AnimeK(_female);
        var (c, r) = SkullOf(_female);
        float d = Ell(q - c, r);
        d = Uni(d, _jaw.D(q), 0.035f);
        if (_suit)
        {
            // ohne Gesicht: nur die großen Formen wie unter einer Stoffhaube – Augenpartie, Nasenrücken, Wangen
            d += 0.0030f * Gauss((a - new Vector3(0.031f, 0.108f, 0.080f)).Length(), 0.021f);
            d = Uni(d, Cap(q, new(0, 0.116f, 0.064f), new(0, 0.078f, 0.0765f), 0.009f, 0.0110f), 0.042f);
            d = Uni(d, Ell(q - new Vector3(0, 0.047f, 0.066f), new Vector3(0.024f, 0.022f, 0.0165f)), 0.035f);
            d = Uni(d, Ell(q - new Vector3(0, 0.018f, 0.060f), new Vector3(0.017f, 0.013f, 0.014f)), 0.03f);
        }
        else if (!_female)
        {
            d = Uni(d, Ell(a - new Vector3(0.038f, 0.070f, 0.043f), new Vector3(0.0245f, 0.026f, 0.0255f)), 0.050f);     // Wangenknochen
            d = Uni(d, Cap(a, new(0.005f, 0.1265f, 0.0805f), new(0.046f, 0.1270f, 0.0610f), 0.0080f, 0.0070f), 0.018f);  // Brauenbogen
            d = Sub(d, Ell(a - new Vector3(EyeX, EyeY, 0.0985f), new Vector3(0.0190f, 0.0100f, 0.0155f)), 0.016f);     // Augenhöhle
            d = Uni(d, Ell(a - new Vector3(EyeX, EyeY, 0.0640f), new Vector3(0.0160f, 0.0140f, 0.0165f)), 0.005f);      // Augapfel mit Lid
            float n = Cap(q, new(0, 0.115f, 0.0800f), new(0, 0.0745f, 0.0985f), 0.0062f, 0.0088f);                     // Nase
            n = Uni(n, Ell(a - new Vector3(0.0100f, 0.0720f, 0.0890f), new Vector3(0.0066f, 0.0058f, 0.0090f)), 0.008f);
            d = Uni(d, n, 0.013f);
            d = Uni(d, Ell(q - new Vector3(0, 0.0480f, 0.0755f), new Vector3(0.0210f, 0.0055f, 0.0080f)), 0.014f);     // Oberlippe
            d = Uni(d, Ell(q - new Vector3(0, 0.0400f, 0.0745f), new Vector3(0.0180f, 0.0058f, 0.0080f)), 0.012f);     // Unterlippe
            d = Uni(d, Ell(q - new Vector3(0, 0.0130f, 0.0660f), new Vector3(0.0210f, 0.0130f, 0.0140f)), 0.018f);     // Kinn
            if (ears) d = Uni(d, Ear(a - new Vector3(0.0790f, 0.098f, -0.010f)), 0.009f);
        }
        else
        {
            d = Uni(d, Ell(a - new Vector3(0.034f, 0.068f, 0.044f), new Vector3(0.0235f, 0.026f, 0.0255f)), 0.045f);     // Wangenknochen
            d = Uni(d, Cap(a, new(0.006f, 0.128f, 0.074f), new(0.044f, 0.127f, 0.056f), 0.007f, 0.007f), 0.024f);      // Brauenbogen
            d = Sub(d, Ell(a - new Vector3(EyeX, EyeY, 0.0945f), new Vector3(0.0185f, 0.0105f, 0.0150f)), 0.016f); // Augenhöhle
            d = Uni(d, Ell(a - new Vector3(EyeX, EyeY, 0.0615f), new Vector3(0.0165f, 0.0145f, 0.0165f)), 0.005f);      // Augapfel mit Lid
            float n = Cap(q, new(0, 0.114f, 0.0765f), new(0, 0.0765f, 0.0935f), 0.0052f, 0.0074f);                       // Nase
            n = Uni(n, Ell(a - new Vector3(0.0082f, 0.0735f, 0.0850f), new Vector3(0.0056f, 0.0050f, 0.0080f)), 0.008f);
            d = Uni(d, n, 0.013f);
            d = Uni(d, Ell(q - new Vector3(0, 0.0495f, 0.0775f), new Vector3(0.0210f, 0.0062f, 0.0085f)), 0.010f);     // Oberlippe
            d = Uni(d, Ell(q - new Vector3(0, 0.0400f, 0.0760f), new Vector3(0.0180f, 0.0064f, 0.0085f)), 0.008f);     // Unterlippe
            d = Uni(d, Ell(q - new Vector3(0, 0.0165f, 0.0635f), new Vector3(0.0150f, 0.0110f, 0.0130f)), 0.020f);     // Kinn
            if (ears) d = Uni(d, Ear(a - new Vector3(0.0755f, 0.098f, -0.010f)), 0.009f);
        }
        return d;
    }

    /// <summary>Schädel-Ellipsoid im Kopf-System; daran setzen auch die Haare an.</summary>
    private static (Vector3 C, Vector3 R) SkullOf(bool female) => female
        ? (new Vector3(0, 0.139f, -0.010f), new Vector3(0.0755f, 0.090f, 0.0950f)) : (new Vector3(0, 0.141f, -0.010f), new Vector3(0.0785f, 0.094f, 0.0990f));

    private static (Vector3 C, Vector3 R) AnimeSkull(bool female) => (new Vector3(0, 0.140f, -0.006f), female ? new Vector3(0.0800f, 0.0890f, 0.0900f) : new Vector3(0.0800f, 0.0890f, 0.0910f));

    public static (Point3D C, Vector3D R) Scalp(bool female, SculptKind kind)
    {
        bool an = kind == SculptKind.Anime; float k = an ? AnimeK(female) : 1;
        var (c, r) = an ? AnimeSkull(female) : SkullOf(female);
        return (new Point3D(0, c.Y * k - Drop(an), c.Z * k), new Vector3D(r.X * k, r.Y * k, r.Z * k));
    }

    /// <summary>Kopf der Anime-Figur für den realistischen Körper: geschlossen, ohne Hals, Nullpunkt = Kopf-Nullpunkt.</summary>
    public sealed class AnimeHeadShape
    {
        private readonly BodySculpt _s;
        public Skin Mesh { get; }
        public List<(MaterialKind Kind, Skin Mesh)> Face { get; }
        /// <summary>Kinnspitze, Augenhöhe, Nasenspitze und Kopfmitte.</summary>
        public Vector3 Chin { get; }
        public float EyeY { get; }
        public Vector3 Nose { get; }
        public Vector3 Center { get; }
        /// <summary>Mitte des linken Ohrs.</summary>
        public Vector3 Ear { get; }
        private readonly Skin?[] _bare = new Skin?[4];
        /// <summary>Haaransatz (Winkel, Höhe) und Höhe, bis zu der der Pony reicht.</summary>
        public (float A, float Y)[] HairLine { get; }
        public float BrowY { get; }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<bool, Lazy<AnimeHeadShape>> Heads = new();
        public static AnimeHeadShape For(bool female) => Heads.GetOrAdd(female, f => new(() => new AnimeHeadShape(f))).Value;

        private AnimeHeadShape(bool female)
        {
            _s = new BodySculpt(female, SculptKind.Anime, new Proportions(), headOnly: true);
            float up = _s.HeadY, k = AnimeK(female);
            Mesh = Build(_s.HeadShape);
            Face = _s.SharedFace().Select(x => (x.Item1, Move(x.Item2, 0.63f - up))).ToList();
            EyeY = (female ? 0.0930f : 0.0945f) * k; Nose = new Vector3(0, 0.0725f, 0.0855f) * k; Center = new Vector3(0, 0.090f, 0.004f) * k; Ear = new Vector3(0.0765f, 0.088f, -0.008f) * k;
            Chin = Hit(Vector3.Normalize(new Vector3(0, 0.0135f, 0.060f) * k - Center));
            HairLine = AnimeHairLine.Select(l => (l.A, l.Y * k)).ToArray(); BrowY = AnimeBrowY * k;
        }

        private static Skin Move(Skin s, float dy) => new() { P = s.P.Select(p => p + new Vector3(0, dy, 0)).ToList(), N = s.N, T = s.T };
        private Skin Build(Func<Vector3, float> f) => Move(Net(f, new(-0.12f, 0.553f, -0.14f), new(0.12f, 0.90f, 0.14f), 0.0058f, Matrix4x4.Identity, null), -_s.HeadY);

        /// <summary>Kopfnetz, auf Wunsch ohne linkes bzw. rechtes Ohr (liegt sonst durch die Haare).</summary>
        public Skin Without(bool left, bool right)
        {
            if (!left && !right) return Mesh;
            return _bare[(left ? 1 : 0) + (right ? 2 : 0)] ??= Build(p => _s.HeadShape(p, p.X > 0 ? !left : !right));
        }

        /// <summary>Oberfläche ohne Ohren von der Kopfmitte aus in Richtung dir.</summary>
        public Vector3 Hit(Vector3 dir)
        {
            float t = 0.2f; var c = Center + new Vector3(0, _s.HeadY, 0);
            for (int i = 0; i < 50; i++) { float d = _s.HeadShape(c + dir * t, false); if (Math.Abs(d) < 0.00005f) break; t -= d * 0.85f; }
            return Center + dir * t;
        }
    }

    private static readonly (float A, float Y)[] AnimeHairLine = { (0f, 0.171f), (28f, 0.168f), (50f, 0.150f), (66f, 0.104f), (74f, 0.106f), (80f, 0.120f), (100f, 0.120f), (108f, 0.100f), (120f, 0.078f), (150f, 0.064f), (180f, 0.062f) };
    private const float AnimeBrowY = 0.121f;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(bool, bool), HairBase> HairBases = new();

    /// <summary>Kopfoberfläche unter den Haaren (ohne Ohren) bis zum Haaransatz, im Gelenk-System des Kopfs.</summary>
    public HairBase HairSurface()
    {
        float k = _anime ? AnimeK(_female) : 1, drop = Drop(_anime);
        return HairBases.GetOrAdd((_female, _anime), _ =>
        {
            var (c0, _) = _anime ? AnimeSkull(_female) : SkullOf(_female); var c = c0 * k;
            float m = _female ? 0 : 0.003f;
            var line = _anime
                ? AnimeHairLine
                : new[] { (0f, 0.177f + m), (28f, 0.176f + m), (50f, 0.156f + m), (66f, 0.106f), (74f, 0.110f), (80f, 0.129f), (100f, 0.129f), (109f, 0.106f), (121f, 0.082f), (150f, 0.067f), (180f, 0.064f) };
            float up = 0.63f - drop;
            Vector3 Hit(Vector3 dir)
            {
                float t = 0.17f * k;
                for (int i = 0; i < 40; i++) { float d = HeadShape(c + dir * t + new Vector3(0, up, 0), false); if (Math.Abs(d) < 0.00005f) break; t -= d * 0.85f; }
                return c + dir * t;
            }
            return HairBase.Build(Hit, th => HairBase.Lerp(line, th) * k, new Vector3(0, -drop, 0), c - new Vector3(0, drop, 0), (_anime ? AnimeBrowY : 0.1285f) * k - drop);
        });
    }

    /// <summary>Nasenspitze im Gelenk-System des Kopfs.</summary>
    public static Point3D Nose(bool female, SculptKind kind) => kind == SculptKind.Anime
        ? new Point3D(0, 0.0725 * AnimeK(female) - Drop(true), 0.0855 * AnimeK(female)) : new Point3D(0, 0.0755 - Drop(false), kind == SculptKind.Suit ? 0.09 : 0.103);

    // ------------------------------------------------------------------ Netze

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(bool, bool), List<(MaterialKind, Skin)>> FaceShared = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Skin> Shared = new();
    private Skin Once(string part, Func<Skin> build) => Shared.GetOrAdd($"{part}|{_female}", _ => build());

    private void BuildMeshes()
    {
        var jobs = new List<Action>
        {
            () => Body = Net(BodyD, new(-0.60f, -0.97f, -0.17f), new(0.60f, 0.62f, 0.17f), 0.0125f, Matrix4x4.Identity, p => Math.Min(BodyCut(p), Overlap - ChestCut(p))),
            () => Chest = Net(BodyD, new(-0.25f, 0.205f, -0.17f), new(0.25f, 0.62f, 0.17f), 0.0072f, Matrix4x4.Identity, p => Math.Min(BodyCut(p), ChestCut(p) + Overlap), _female ? 1.6f + 0.6f * _bust : 1),
            () => Head = Once($"Kopf{_anime}{_suit}", () => Net(HeadD, new(-0.12f, 0.553f, -0.14f), new(0.12f, _anime ? 0.90f : 0.865f, 0.14f), _suit ? 0.0065f : _anime ? 0.0058f : 0.0050f, Matrix4x4.Identity, p => p.Y - NeckCut + Overlap)),
        };
        for (int n = 0; n < 2; n++)
        {
            int i = n;
            string sfx = i == 0 ? "_l" : "_r";
            jobs.Add(() => Hands[i] = Once("Hand" + i, () => Net(p => HandD(i, p), new(-0.075f, -0.20f, -0.08f), new(0.075f, 0.04f, 0.09f), 0.0047f, Bind["wrist" + sfx], p => -ArmL(i, p).Y - ArmCut + Overlap)));
            jobs.Add(() => Feet[i] = FootNet(i, _suit));
        }
        System.Threading.Tasks.Parallel.ForEach(jobs, j => j());
        if (_suit) BuildSeams();
        else Face.AddRange(SharedFace());
    }

    private List<(MaterialKind, Skin)> SharedFace() => FaceShared.GetOrAdd((_female, _anime), _ => { if (_anime) BuildAnimeFace(); else BuildFace(); var l = Face.ToList(); Face.Clear(); return l; });

    private Skin FootNet(int i, bool sock) => Once($"Fuß{i}{sock}", () => Net(p => FootD(i, p, sock), new(-0.07f, -0.10f, -0.08f), new(0.07f, 0.05f, 0.21f), sock ? 0.0085f : 0.0062f,
        Bind[i == 0 ? "ankle_l" : "ankle_r"], p => -LegL(i, p).Y - LegCut + Overlap));

    /// <summary>&gt; 0: gehört zum fein aufgelösten Oberkörper.</summary>
    private static float ChestCut(Vector3 p) => Math.Min(p.Y - 0.22f, 0.235f - Math.Abs(p.X));

    private float BodyCut(Vector3 p)
    {
        int i = p.X >= 0 ? 0 : 1;
        float c = NeckCut + Overlap - p.Y;
        var a = ArmL(i, p);
        if (a.Y < -0.42f && a.X * a.X + a.Z * a.Z < 0.02f) c = Math.Min(c, ArmCut + a.Y);
        var l = LegL(i, p);
        if (l.Y < -0.6f) c = Math.Min(c, LegCut + l.Y);
        return c;
    }

    /// <summary>Oberfläche f = 0 im Kasten (Koordinaten von frame) als Netz mit Maschenweite h; keep &lt; 0 wird abgeschnitten.</summary>
    private static Skin Net(Func<Vector3, float> f, Vector3 min, Vector3 max, float h, Matrix4x4 frame, Func<Vector3, float>? keep, float steep = 1)
    {
        const int B = 4;
        int nx = ((int)((max.X - min.X) / h) / B + 1) * B, ny = ((int)((max.Y - min.Y) / h) / B + 1) * B, nz = ((int)((max.Z - min.Z) / h) / B + 1) * B;
        int sx = nx + 1, sy = ny + 1, sz = nz + 1;
        var val = new float[sx * sy * sz]; Array.Fill(val, float.NaN);
        int Id(int x, int y, int z) => (z * sy + y) * sx + x;
        Vector3 At(float x, float y, float z) => Vector3.Transform(min + new Vector3(x, y, z) * h, frame);
        // nur Blöcke nahe der Oberfläche auswerten
        int bx = nx / B, by = ny / B, bz = nz / B;
        var active = new bool[bx * by * bz];
        float reach = h * B * 0.87f * 1.5f * steep + 0.01f; // steep: Feld ändert sich schneller als der Abstand
        System.Threading.Tasks.Parallel.For(0, by, y =>
        {
            for (int z = 0; z < bz; z++) for (int x = 0; x < bx; x++)
                active[(z * by + y) * bx + x] = Math.Abs(f(At((x + 0.5f) * B, (y + 0.5f) * B, (z + 0.5f) * B))) < reach;
        });
        // Knoten einmal je Block-Reihe rechnen (jeder Knoten gehört genau einer y-Ebene, daher ohne Überschneidung)
        System.Threading.Tasks.Parallel.For(0, sy, y =>
        {
            int b1 = Math.Min(y / B, by - 1), b0 = y % B == 0 && y > 0 ? y / B - 1 : b1;
            for (int b = b0; b <= b1; b++)
                for (int z = 0; z < bz; z++) for (int x = 0; x < bx; x++)
                {
                    if (!active[(z * by + b) * bx + x]) continue;
                    for (int k = 0; k <= B; k++) for (int j = 0; j <= B; j++)
                    {
                        int id = Id(x * B + j, y, z * B + k);
                        if (float.IsNaN(val[id])) val[id] = f(At(x * B + j, y, z * B + k));
                    }
                }
        });
        var cell = new Dictionary<int, int>(); var raw = new List<Vector3>();
        Span<float> v = stackalloc float[8];
        for (int z = 0; z < nz; z++) for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++)
        {
            if (!active[(z / B * by + y / B) * bx + x / B]) continue;
            int neg = 0;
            for (int k = 0; k < 8; k++) { v[k] = val[Id(x + (k & 1), y + (k >> 1 & 1), z + (k >> 2))]; if (v[k] < 0) neg++; }
            if (neg is 0 or 8) continue;
            var sum = Vector3.Zero; int cnt = 0;
            for (int a = 0; a < 8; a++)
                for (int ax = 0; ax < 3; ax++)
                {
                    int b = a | 1 << ax; if (b == a || v[a] < 0 == v[b] < 0) continue;
                    float t = v[a] / (v[a] - v[b]);
                    var pa = new Vector3(a & 1, a >> 1 & 1, a >> 2); var pb = new Vector3(b & 1, b >> 1 & 1, b >> 2);
                    sum += Vector3.Lerp(pa, pb, t); cnt++;
                }
            sum /= cnt;
            cell[Id(x, y, z)] = raw.Count;
            raw.Add(At(x + sum.X, y + sum.Y, z + sum.Z));
        }
        // genau auf die Oberfläche schieben, Normale = Steigung des Feldes
        var P = raw.ToArray(); var N = new Vector3[P.Length];
        System.Threading.Tasks.Parallel.For(0, P.Length, i =>
        {
            var p = P[i];
            for (int it = 0; it < 3; it++)
            {
                var g = Grad(f, p, 0.001f); float g2 = g.LengthSquared(); if (g2 < 1e-6f) break;
                var step = g * (f(p) / g2); float l = step.Length(); if (l > h * 0.5f) step *= h * 0.5f / l;
                p -= step;
            }
            P[i] = p; var n = Grad(f, p, 0.0012f); N[i] = n.LengthSquared() > 1e-9f ? Vector3.Normalize(n) : Vector3.UnitY;
        });
        var T = new List<int>();
        int[] step3 = { 1, sx, sx * sy };
        foreach (var (id, _) in cell)
        {
            int x = id % sx, y = id / sx % sy, z = id / (sx * sy);
            for (int ax = 0; ax < 3; ax++)
            {
                int u = (ax + 1) % 3, w = (ax + 2) % 3;
                int cu = u == 0 ? x : u == 1 ? y : z, cw = w == 0 ? x : w == 1 ? y : z;
                if (cu == 0 || cw == 0) continue;
                bool n0 = val[id] < 0, n1 = val[id + step3[ax]] < 0;
                if (n0 == n1) continue;
                if (!cell.TryGetValue(id - step3[u], out int b) || !cell.TryGetValue(id - step3[u] - step3[w], out int c) || !cell.TryGetValue(id - step3[w], out int d)) continue;
                int a = cell[id];
                if (!n0) (b, d) = (d, b);
                // Viereck über die kürzere Diagonale teilen
                if ((P[a] - P[c]).LengthSquared() < (P[b] - P[d]).LengthSquared()) T.AddRange(new[] { a, b, c, a, c, d });
                else T.AddRange(new[] { a, b, d, b, c, d });
            }
        }
        // Umlaufsinn an der Normalen ausrichten
        for (int t = 0; t < T.Count; t += 3)
        {
            var fn = Vector3.Cross(P[T[t + 1]] - P[T[t]], P[T[t + 2]] - P[T[t]]);
            if (Vector3.Dot(fn, N[T[t]] + N[T[t + 1]] + N[T[t + 2]]) < 0) (T[t + 1], T[t + 2]) = (T[t + 2], T[t + 1]);
        }
        var skin = new Skin { P = P.ToList(), N = N.ToList(), T = T };
        return keep == null ? skin : Clip(skin, keep, 0);
    }

    private static Vector3 Grad(Func<Vector3, float> f, Vector3 p, float e)
    {
        // Tetraeder-Differenzen (4 statt 6 Auswertungen)
        float a = f(p + new Vector3(e, -e, -e)), b = f(p + new Vector3(-e, -e, e)), c = f(p + new Vector3(-e, e, -e)), d = f(p + new Vector3(e, e, e));
        return new Vector3(a - b - c + d, -a - b + c + d, -a + b - c + d) / (4 * e);
    }

    /// <summary>Teil der Haut mit keep ≥ 0, sauber entlang der Grenze geschnitten; Punkte um off nach außen versetzt.</summary>
    public static Skin Clip(Skin s, Func<Vector3, float> keep, float off, Func<Vector3, Vector3, Vector3>? move = null)
    {
        var val = new float[s.P.Count]; for (int i = 0; i < val.Length; i++) val[i] = keep(s.P[i]);
        var r = new Skin(); var map = new Dictionary<int, int>(); var cut = new Dictionary<(int, int), int>();
        int Add(Vector3 p, Vector3 n) { n = Vector3.Normalize(n); p += n * off; if (move != null) p = move(p, n); r.P.Add(p); r.N.Add(n); return r.P.Count - 1; }
        int Vx(int i) => map.TryGetValue(i, out int m) ? m : map[i] = Add(s.P[i], s.N[i]);
        int Edge(int a, int b)
        {
            if (a > b) (a, b) = (b, a);
            if (cut.TryGetValue((a, b), out int m)) return m;
            float t = val[a] / (val[a] - val[b]);
            return cut[(a, b)] = Add(Vector3.Lerp(s.P[a], s.P[b], t), Vector3.Lerp(s.N[a], s.N[b], t));
        }
        Span<int> poly = stackalloc int[4];
        for (int t = 0; t < s.T.Count; t += 3)
        {
            int n = 0;
            for (int k = 0; k < 3; k++)
            {
                int a = s.T[t + k], b = s.T[t + (k + 1) % 3];
                bool ia = val[a] >= 0, ib = val[b] >= 0;
                if (ia) poly[n++] = Vx(a);
                if (ia != ib) poly[n++] = Edge(a, b);
            }
            for (int k = 2; k < n; k++) { r.T.Add(poly[0]); r.T.Add(poly[k - 1]); r.T.Add(poly[k]); }
        }
        return r;
    }

    // ------------------------------------------------------------------ Gewichte

    /// <summary>Gelenkgewichte eines Punktes in Bau-Haltung (höchstens 4, Summe 1).</summary>
    public void Weights(Vector3 p, List<(string J, float W)> list)
    {
        list.Clear();
        int i = p.X >= 0 ? 0 : 1; string sfx = i == 0 ? "_l" : "_r";
        var a = ArmL(i, p); float along = -a.Y;
        float arm = 0;
        if (along > -0.08f && p.Y is < 0.62f and > -0.30f)
        {
            // Arm oder Rumpf: welche Form liegt näher? (unter der Achsel bleibt die Flanke beim Brustkorb)
            float side = FarArm(p) ? 1 : SStep(-0.045f, 0.045f, ArmSide(p));
            arm = side * SStep(-0.070f, 0.070f, along);
        }
        float leg = 0; var l = LegL(i, p); float down = -l.Y;
        if (arm < 1 && p.Y < 0.04f)
        {
            // vorne knickt die Leiste früh, hinten bleibt das Gesäß länger am Becken
            float back = SStep(0.02f, -0.06f, p.Z);
            leg = SStep(-0.035f + 0.035f * back, 0.065f + 0.075f * back, down) * SStep(-0.004f, 0.022f, Math.Abs(p.X) + Math.Max(0, down - 0.10f) * 0.6f);
        }
        float rest = 1 - arm;
        if (arm > 0)
        {
            if (along > 0.45f) HandWeights(i, p, sfx, arm, list, along);
            else { float e = SStep(0.29f - 0.042f, 0.29f + 0.042f, along); Put(list, "shoulder" + sfx, arm * (1 - e)); Put(list, "elbow" + sfx, arm * e); }
        }
        if (rest > 0 && leg > 0)
        {
            float k = SStep(0.44f - 0.055f, 0.44f + 0.055f, down), an = SStep(0.87f - 0.035f, 0.87f + 0.03f, down + Math.Max(0, l.Z - 0.02f) * 0.6f);
            Put(list, "hip" + sfx, rest * leg * (1 - k)); Put(list, "knee" + sfx, rest * leg * k * (1 - an)); Put(list, "ankle" + sfx, rest * leg * k * an);
            rest *= 1 - leg;
        }
        if (rest > 0)
        {
            // Rumpfkette; der Kopf beginnt vorne (Kinn) tiefer als im Nacken
            float y = p.Y, yh = y + Math.Clamp(p.Z, -0.05f, 0.08f) * 0.55f;
            float w1 = SStep(0.02f, 0.14f, y), w2 = SStep(0.17f, 0.33f, y), w3 = SStep(0.505f, 0.575f, y), w4 = SStep(0.59f, 0.655f, yh);
            Put(list, "pelvis", rest * (1 - w1)); Put(list, "spine", rest * w1 * (1 - w2)); Put(list, "chest", rest * w2 * (1 - w3));
            Put(list, "neck", rest * w3 * (1 - w4)); Put(list, "head", rest * w3 * w4);
        }
        if (list.Count > 4) { list.Sort((x, y) => y.W.CompareTo(x.W)); list.RemoveRange(4, list.Count - 4); }
        float sum = 0; foreach (var e in list) sum += e.W;
        for (int k = 0; k < list.Count; k++) list[k] = (list[k].J, list[k].W / sum);
    }

    private static void Put(List<(string J, float W)> l, string j, float w) { if (w > 0.002f) l.Add((j, w)); }

    private void HandWeights(int i, Vector3 p, string sfx, float all, List<(string J, float W)> list, float along)
    {
        float hand = SStep(0.56f - 0.035f, 0.56f + 0.022f, along);
        Put(list, "elbow" + sfx, all * (1 - hand));
        if (hand <= 0) return;
        all *= hand;
        var q = Vector3.Transform(p, _wristInv[i]) / HandK;
        var b = _fingers[i]; int best = 0; float bd = 1;
        for (int f = 0; f < 5; f++)
            for (int k = 0; k < 3; k++) { var c = b[f * 3 + k]; float d = Cap(q, c.A, c.B, c.Ra, c.Rb); if (d < bd) { bd = d; best = f; } }
        float rest = 1; bool thumb = best == 4;
        Span<float> w = stackalloc float[3];
        for (int k = 0; k < 3; k++)
        {
            var c = b[best * 3 + k]; var dir = Vector3.Normalize(c.B - c.A);
            float t = Vector3.Dot(q - c.A, dir), z = k > 0 ? 0.006f : thumb ? 0.016f : 0.010f;
            w[k] = SStep(-z, z, t);
            if (k == 0) w[k] *= SStep(0.016f, 0.004f, bd);
        }
        float acc = rest;
        Put(list, "wrist" + sfx, all * (1 - w[0])); acc = all * w[0];
        Put(list, b[best * 3].Joint, acc * (1 - w[1])); acc *= w[1];
        Put(list, b[best * 3 + 1].Joint, acc * (1 - w[2])); Put(list, b[best * 3 + 2].Joint, acc * w[2]);
    }

    // ------------------------------------------------------------------ Gesicht und Nähte

    /// <summary>Feine Fläche auf dem Gesicht: Raster um (cx, cy) von vorne auf die Haut projiziert, außerhalb von shape abgeschnitten.</summary>
    private void Patch(MaterialKind kind, float cx, float cy, float w, float h, float step, Func<float, float, float> shape, float lift)
    {
        int nx = (int)(w / step) + 1, ny = (int)(h / step) + 1;
        var s = new Skin();
        for (int j = 0; j <= ny; j++) for (int i = 0; i <= nx; i++)
        {
            var p = new Vector3(cx - w / 2 + w * i / nx, cy - h / 2 + h * j / ny + HeadY, 0.16f);
            for (int it = 0; it < 60; it++) { float d = HeadShape(p); if (d < 0.00005f) break; p.Z -= d * 0.8f; }
            s.P.Add(p); s.N.Add(Vector3.Normalize(Grad(HeadShape, p, 0.0012f)));
            if (i < nx && j < ny) { int a = j * (nx + 1) + i, b = a + 1, c = a + nx + 1, d = c + 1; s.T.AddRange(new[] { a, b, d, a, d, c }); }
        }
        var r = Clip(s, p => shape(p.X, p.Y - HeadY), lift);
        for (int i = 0; i < r.P.Count; i++) r.P[i] -= new Vector3(0, 0.63f, 0);
        if (r.T.Count > 0) lock (Face) Face.Add((kind, r));
    }

    private void BuildFace()
    {
        bool f = _female; float A = f ? 0.0152f : 0.0146f, Up = f ? 0.0076f : 0.0058f, Lo = f ? 0.0046f : 0.0040f, iris = f ? 0.0066f : 0.0060f;
        var jobs = new List<Action>();
        foreach (int s in new[] { 1, -1 })
        {
            // u nach außen, v nach oben, äußerer Augenwinkel leicht angehoben
            (float u, float v) L(float x, float y) { float u = s * x - EyeX; return (u, y - EyeY + 0.0004f - u * 0.10f); }
            float Top(float u) => Up * MathF.Pow(Math.Max(0, 1 - (u - 0.001f) * (u - 0.001f) / (A * A)), 0.75f);
            float Open(float x, float y) { var (u, v) = L(x, y); return Math.Abs(u) > A ? A - Math.Abs(u) : Math.Min(Top(u) - v, v + Lo * (1 - u * u / (A * A))); }
            float Disc(float x, float y, float cu, float cv, float r) { var (u, v) = L(x, y); return r - MathF.Sqrt((u - cu) * (u - cu) + (v - cv) * (v - cv)); }
            float cx = s * EyeX;
            jobs.Add(() => Patch(MaterialKind.EyeWhite, cx, EyeY, 0.032f, 0.018f, 0.0010f, Open, 0.00025f));
            jobs.Add(() => Patch(MaterialKind.Iris, cx, EyeY, 0.016f, 0.016f, 0.0007f, (x, y) => Math.Min(Open(x, y), Disc(x, y, 0, f ? 0.0013f : 0.0007f, iris)), 0.0005f));
            jobs.Add(() => Patch(MaterialKind.Line, cx, EyeY, 0.008f, 0.008f, 0.0006f, (x, y) => Math.Min(Open(x, y), Disc(x, y, 0, f ? 0.0013f : 0.0007f, 0.0029f)), 0.0007f));
            jobs.Add(() => Patch(MaterialKind.EyeWhite, cx, EyeY + 0.003f, 0.008f, 0.006f, 0.0004f, (x, y) => Disc(x, y, 0.0018f * s, 0.0032f, 0.0012f), 0.0010f));
            // Wimpernlinie: außen kräftiger, läuft über den Augenwinkel hinaus; darüber die Lidfalte
            jobs.Add(() => Patch(MaterialKind.Line, cx, EyeY + 0.002f, 0.038f, 0.018f, 0.0007f, (x, y) =>
            {
                var (u, v) = L(x, y); float o = u / A, th = (f ? 1f : 0.6f) * (0.0009f + 0.0008f * SStep(-0.9f, 0.9f, o)) * SStep(-1.02f, -0.7f, o) * SStep(f ? 1.17f : 1.04f, 0.9f, o);
                float c = o > 0.98f ? (u - 0.98f * A) * 0.35f + 0.0002f : Top(u) + 0.0002f;
                return th - Math.Abs(v - c);
            }, 0.0008f));
            jobs.Add(() => Patch(f ? MaterialKind.Lips : MaterialKind.LipsSoft, cx, EyeY + 0.006f, 0.032f, 0.014f, 0.0006f, (x, y) =>
            {
                var (u, v) = L(x, y); float o = u / A;
                return 0.00035f * SStep(-0.9f, -0.4f, o) * SStep(1.05f, 0.6f, o) - Math.Abs(v - Top(u * 0.93f) - 0.0032f);
            }, 0.0003f));
            // Augenbraue: innen breiter, Bogen, außen spitz
            jobs.Add(() => Patch(MaterialKind.Hair, s * 0.033f, 0.1305f, 0.046f, 0.018f, 0.0010f, (x, y) =>
            {
                float t = (s * x - 0.0125f) / 0.040f; if (t < 0 || t > 1) return -Math.Min(Math.Abs(t), Math.Abs(t - 1)) * 0.04f;
                float c = (f ? 0.1282f : 0.1255f) + (f ? 0.0058f : 0.0046f) * MathF.Sin(MathF.PI * MathF.Pow(t, 1.35f) * 0.95f) - 0.0014f * t;
                return (f ? 0.0021f : 0.0033f) * SStep(-0.02f, 0.12f, t) * (1 - 0.85f * SStep(0.45f, 1f, t)) - Math.Abs(y - c);
            }, 0.0006f));
        }
        // Mund: Oberlippe mit Amorbogen, vollere Unterlippe, dazwischen die Lippenlinie
        float M = f ? 0.0205f : 0.0220f, My = f ? 0.0450f : 0.0445f, lip = f ? 1f : 0.72f; var lips = f ? MaterialKind.Lips : MaterialKind.LipsSoft;
        float Mid(float x) => My + 0.0006f * MathF.Cos(x / M * MathF.PI * 1.5f) + 0.0008f * (x * x) / (M * M);
        float Taper(float x) => MathF.Pow(Math.Max(0, 1 - x * x / (M * M)), 0.62f);
        jobs.Add(() => Patch(lips, 0, My + 0.003f, 0.044f, 0.014f, 0.0010f, (x, y) => Math.Abs(x) > M ? M - Math.Abs(x)
            : Math.Min(y - Mid(x), Mid(x) + Taper(x) * lip * (0.0066f - 0.0014f * Gauss(x, 0.0035f)) * (1 - 0.25f * Math.Abs(x) / M) - y), 0.0002f));
        jobs.Add(() => Patch(lips, 0, My - 0.004f, 0.044f, 0.014f, 0.0010f, (x, y) => Math.Abs(x) > M * 0.95f ? M * 0.95f - Math.Abs(x)
            : Math.Min(Mid(x) - y, y - Mid(x) + Taper(x / 0.95f) * lip * 0.0078f), 0.0002f));
        jobs.Add(() => Patch(MaterialKind.Mouth, 0, My, 0.046f, 0.006f, 0.0006f, (x, y) => 0.0005f * SStep(1.04f, 0.7f, Math.Abs(x) / M) - Math.Abs(y - Mid(x)), 0.0004f));
        System.Threading.Tasks.Parallel.ForEach(jobs, j => j());
    }

    /// <summary>Gezeichnetes Anime-Gesicht: große Augen in Schichten (Weiß, Iris mit dunklem Rand und hellem unteren Teil, Pupille,
    /// Glanzpunkte), kräftiger Lidstrich, Lidfalte, Brauen und kleiner Mund. Maße wie in AnimeHead (vor AnimeK).</summary>
    private void BuildAnimeFace()
    {
        bool f = _female; float K = AnimeK(f);
        float X = 0.0335f, Y = f ? 0.0930f : 0.0945f, A = f ? 0.0165f : 0.0160f, Up = f ? 0.0165f : 0.0105f, Lo = f ? 0.0125f : 0.0090f;
        float ix = f ? 0.0108f : 0.0088f, iy = f ? 0.0146f : 0.0104f;
        var jobs = new List<Action>();
        void Add(MaterialKind k, float cx, float cy, float w, float h, float step, Func<float, float, float> shape, float lift) =>
            jobs.Add(() => Patch(k, cx * K, cy * K, w * K, h * K, step * K, (x, y) => shape(x / K, y / K) * K, lift * K));
        foreach (int s in new[] { 1, -1 })
        {
            (float u, float v) L(float x, float y) { float u = s * x - X; return (u, y - Y - u * 0.07f); }        // außen leicht angehoben
            float Top(float u) => Up * MathF.Pow(Math.Max(0, 1 - (u - 0.001f) * (u - 0.001f) / (A * A * 1.02f)), 0.46f);
            float Bot(float u) => Lo * MathF.Pow(Math.Max(0, 1 - u * u / (A * A)), 0.55f);
            float Open(float x, float y) { var (u, v) = L(x, y); return Math.Abs(u) > A ? A - Math.Abs(u) : Math.Min(Top(u) - v, v + Bot(u)); }
            // Ellipse um (cu, cv) als ungefährer Abstand; Iris-Mitte leicht nach innen
            float El(float x, float y, float cu, float cv, float rx, float ry)
            {
                var (u, v) = L(x, y); u += 0.0010f - cu; v -= 0.0008f + cv;
                return (1 - MathF.Sqrt(u * u / (rx * rx) + v * v / (ry * ry))) * Math.Min(rx, ry);
            }
            float V(float x, float y) => L(x, y).v;
            float cx = s * X, h = Up + Lo + 0.006f;
            Add(MaterialKind.EyeWhite, cx, Y + 0.002f, 0.036f, h, 0.0011f, Open, 0.0003f);
            Add(MaterialKind.Iris, cx, Y + 0.001f, 0.026f, h, 0.0008f, (x, y) => Math.Min(Open(x, y), El(x, y, 0, 0, ix, iy)), 0.0006f);
            Add(MaterialKind.EyeColor, cx, Y + 0.001f, 0.026f, h, 0.0008f, (x, y) => Math.Min(Math.Min(Open(x, y), El(x, y, 0, 0, ix * 0.86f, iy * 0.88f)), iy * 0.34f - V(x, y)), 0.0009f);
            Add(MaterialKind.EyeLight, cx, Y - 0.002f, 0.026f, h, 0.0008f, (x, y) => Math.Min(Math.Min(Open(x, y), El(x, y, 0, 0, ix * 0.76f, iy * 0.80f)), -El(x, y, 0, iy * 0.42f, ix * 1.05f, iy * 0.92f)), 0.0012f);
            Add(MaterialKind.Line, cx, Y + 0.001f, 0.014f, 0.020f, 0.0007f, (x, y) => Math.Min(Open(x, y), El(x, y, 0, 0.0006f, ix * 0.40f, iy * 0.46f)), 0.0015f);
            Add(MaterialKind.EyeWhite, cx, Y + iy * 0.45f, 0.020f, 0.016f, 0.0005f, (x, y) => Math.Min(Open(x, y), El(x, y, -s * ix * 0.38f, iy * 0.46f, ix * 0.30f, iy * 0.26f)), 0.0019f);
            Add(MaterialKind.EyeWhite, cx, Y - iy * 0.4f, 0.020f, 0.012f, 0.0004f, (x, y) => El(x, y, s * ix * 0.36f, -iy * 0.46f, ix * 0.13f, iy * 0.11f), 0.0019f);
            // Lidstrich: innen fein, außen kräftig, läuft mit kleiner Spitze über den Augenwinkel
            Add(MaterialKind.Line, cx + s * 0.001f, Y + 0.004f, 0.044f, Up + 0.024f, 0.0007f, (x, y) =>
            {
                var (u, v) = L(x, y); float o = u / A;
                float th = (f ? 1f : 0.85f) * (0.0009f + 0.0013f * SStep(-0.8f, 0.7f, o)) * SStep(-1.0f, -0.82f, o) * SStep(1.22f, 0.98f, o);
                float c = o > 0.93f ? Top(0.93f * A) + (u - 0.93f * A) * (f ? 0.25f : -0.1f) - 0.0006f : Top(u) + 0.0004f;
                // am äußeren Rand steht die Linie steil: Abstand in beiden Richtungen
                float edge = o > 0.80f && v < Top(0.80f * A) + 0.0008f && v > Top(0.80f * A) * 0.25f ? 0.0014f * SStep(0.25f, 0.75f, v / Top(0.80f * A)) - Math.Abs(u - A * 0.955f) : -1;
                return Math.Max(th - Math.Abs(v - c) * 0.9f, edge);
            }, 0.0022f);
            Add(MaterialKind.Line, cx, Y - Lo * 0.7f, 0.036f, 0.014f, 0.0006f, (x, y) =>
            {
                var (u, v) = L(x, y); float o = u / A;
                return 0.00055f * SStep(-0.25f, 0.35f, o) * SStep(0.92f, 0.72f, o) - Math.Abs(v + Bot(u)) * 0.8f;
            }, 0.0010f);
            Add(MaterialKind.LipsSoft, cx, Y + Up + 0.0035f, 0.036f, 0.012f, 0.0006f, (x, y) =>
            {
                var (u, v) = L(x, y); float o = u / A;
                return 0.00045f * SStep(-0.75f, -0.3f, o) * SStep(0.95f, 0.5f, o) - Math.Abs(v - Top(u * 0.8f) - 0.0040f) * 0.9f;
            }, 0.0004f);
            float by = f ? 0.1225f : 0.1165f, bw = f ? 0.0011f : 0.0021f;
            Add(MaterialKind.Hair, s * 0.034f, by + 0.002f, 0.040f, 0.016f, 0.0008f, (x, y) =>
            {
                float t = (s * x - 0.0165f) / 0.034f; if (t < 0 || t > 1) return -Math.Min(Math.Abs(t), Math.Abs(t - 1)) * 0.03f;
                float c = by + (f ? 0.0045f : 0.0035f) * MathF.Sin(MathF.PI * MathF.Pow(t, 1.2f) * 0.9f);
                return bw * SStep(-0.02f, 0.2f, t) * (1 - 0.75f * SStep(0.5f, 1f, t)) - Math.Abs(y - c) * 0.95f;
            }, 0.0007f);
        }
        // Mund: feiner, leicht lächelnder Strich, darunter ein Hauch Lippe
        float M = f ? 0.0085f : 0.0105f, My = 0.0475f;
        Add(MaterialKind.Mouth, 0, My, 0.026f, 0.010f, 0.0005f, (x, y) =>
            0.00062f * SStep(1.02f, 0.6f, Math.Abs(x) / M) - Math.Abs(y - My - 0.0017f * x * x / (M * M) + 0.0003f * Gauss(x, 0.0020f)) * 0.9f, 0.0005f);
        Add(MaterialKind.LipsSoft, 0, My - 0.0050f, 0.016f, 0.006f, 0.0005f, (x, y) => 0.0005f * SStep(1f, 0.3f, Math.Abs(x) / 0.0042f) - Math.Abs(y - My + 0.0048f - 0.0008f * x * x / (0.0042f * 0.0042f)), 0.0004f);
        System.Threading.Tasks.Parallel.ForEach(jobs, j => j());
    }

    /// <summary>Nähte des Anzugs: Punkte einer Linie auf die Haut schieben und als schmales Band auflegen.</summary>
    private void Seam(IEnumerable<Vector3> line, Func<Vector3, float> f, float width = 0.0022f)
    {
        var pts = new List<(Vector3 P, Vector3 N)>();
        foreach (var p0 in line)
        {
            var p = p0;
            for (int it = 0; it < 12; it++) { var g = Grad(f, p, 0.001f); float d = f(p); p -= g * (d / Math.Max(0.25f, g.LengthSquared())); if (Math.Abs(d) < 0.00005f) break; }
            if (Math.Abs(f(p)) < 0.001f) pts.Add((p, Vector3.Normalize(Grad(f, p, 0.0012f))));
        }
        if (pts.Count < 2) return;
        var s = new Skin();
        for (int i = 0; i < pts.Count; i++)
        {
            var dir = pts[Math.Min(i + 1, pts.Count - 1)].P - pts[Math.Max(i - 1, 0)].P;
            var side = Vector3.Normalize(Vector3.Cross(dir, pts[i].N)) * (width / 2);
            var q = pts[i].P + pts[i].N * 0.0011f;
            s.P.Add(q - side); s.P.Add(q + side); s.N.Add(pts[i].N); s.N.Add(pts[i].N);
            if (i > 0) { int a = 2 * i - 2; s.T.AddRange(new[] { a, a + 1, a + 2, a + 2, a + 1, a + 3 }); }
        }
        for (int t = 0; t < s.T.Count; t += 3)
            if (Vector3.Dot(Vector3.Cross(s.P[s.T[t + 1]] - s.P[s.T[t]], s.P[s.T[t + 2]] - s.P[s.T[t]]), s.N[s.T[t]]) < 0) (s.T[t + 1], s.T[t + 2]) = (s.T[t + 2], s.T[t + 1]);
        Seams.Add(s);
    }

    private static IEnumerable<Vector3> Line(int n, Func<float, Vector3> f) => Enumerable.Range(0, n + 1).Select(i => f((float)i / n));

    private void BuildSeams()
    {
        // Mitte: über den Kopf (Kinn → Scheitel → Nacken) sowie vorne und hinten am Rumpf
        Seam(Line(90, t => { float a = (-58 + 260 * t) * Deg; return new Vector3(0, HeadY + 0.11f + 0.105f * MathF.Sin(a), 0.105f * MathF.Cos(a)); }), HeadD);
        Seam(Line(80, t => { float y = -0.075f + (NeckCut + 0.075f) * t; return new Vector3(0, y, 0.10f - 0.055f * SStep(0.42f, 0.56f, y)); }), BodyD);
        Seam(Line(12, t => new Vector3(0, NeckCut + (HeadY - 0.026f - NeckCut) * t, 0.03f)), HeadD);
        Seam(Line(80, t => { float y = -0.02f + (NeckCut + 0.02f) * t; return new Vector3(0, y, -0.10f + 0.02f * SStep(0.42f, 0.56f, y)); }), BodyD);
        Seam(Line(12, t => new Vector3(0, NeckCut + (HeadY + 0.02f - NeckCut) * t, -0.06f)), HeadD);
        for (int i = 0; i < 2; i++)
        {
            int s = i == 0 ? 1 : -1; int ii = i;
            // Beinnaht außen, Armnaht außen
            Seam(Line(100, t => Vector3.Transform(new Vector3(s * 0.08f, -0.03f - 0.81f * t, -0.004f), Bind[s > 0 ? "hip_l" : "hip_r"])), BodyD);
            Seam(Line(60, t => Vector3.Transform(new Vector3(s * 0.045f, -0.05f - 0.475f * t, 0), Bind[s > 0 ? "shoulder_l" : "shoulder_r"])), p => BodyD(p));
            _ = ii;
        }
    }

    // ------------------------------------------------------------------ Kleidung (Hüllen aus der Haut)

    /// <summary>Anliegende Kleidung als versetzte Ausschnitte der Haut – gleiche Gewichte, daher sticht nichts durch.</summary>
    public IEnumerable<(MaterialKind Kind, Skin Mesh)> Clothes(ClothingSettings c)
    {
        var top = TopDef.Find(c.Top) ?? TopDef.All[0];
        var bottom = BottomDef.Find(c.Bottom) ?? BottomDef.All[0];
        var shoes = ShoeDef.Find(c.Shoes) ?? ShoeDef.All[0];
        bool dress = bottom.Kind == BottomKind.Dress;
        var bodice = dress && top.Id == "none" ? TopDef.Find("tanktop")! : top;

        if (bodice.Id != "none")
        {
            float lower = dress ? 0.08f : 0f, upper = (float)bodice.Upper, sleeve = -(float)bodice.Sleeve;
            var kind = dress ? MaterialKind.ClothBottom : MaterialKind.ClothTop;
            float Keep(Vector3 p)
            {
                int i = p.X >= 0 ? 0 : 1; float along = -ArmL(i, p).Y, arm = ArmSide(p);
                float neck = bodice.Id == "bandeau" ? upper - p.Y : 0.553f - p.Y - 0.22f * p.Z;
                float edge = sleeve > 0 ? sleeve - along : bodice.Id == "bandeau" ? -arm - 0.004f : -0.045f - along;
                float side = Math.Max(edge, -arm + (sleeve > 0 ? 0.010f : -0.012f));
                float low = Math.Max(p.Y - lower, sleeve > 0 && along > 0.1f ? arm : -1);
                return Math.Min(neck, Math.Min(side, low));
            }
            foreach (var skin in new[] { Body, Chest }) yield return (kind, Clip(skin, Keep, 0.0065f));
        }
        if (bottom.Kind == BottomKind.Pants)
        {
            float hem = -(float)bottom.Hem;
            yield return (MaterialKind.ClothBottom, Clip(Body, p =>
            {
                int i = p.X >= 0 ? 0 : 1;
                return Math.Min(Math.Min(0.11f - p.Y, hem + LegL(i, p).Y), -ArmSide(p));
            }, 0.005f));
        }
        if (shoes.Id != "none")
        {
            float o = (float)shoes.Offset, shaft = -(float)shoes.Shaft;
            if (shaft > 0)
                yield return (MaterialKind.Shoes, Clip(Body, p => { int i = p.X >= 0 ? 0 : 1; float a = -LegL(i, p).Y; return p.Y > 0 ? -1 : Math.Min(a - shaft, -ArmSide(p)); }, o));
            for (int i = 0; i < 2; i++)
            {
                int k = i; var down = Vector3.TransformNormal(-Vector3.UnitY, Bind[i == 0 ? "ankle_l" : "ankle_r"]);
                float from = shaft > 0 ? 0 : 0.862f;
                yield return (MaterialKind.Shoes, Clip(Sock(i), p => -LegL(k, p).Y - from, o,
                    shoes.Sole ? (p, n) => p + down * (0.007f * SStep(0.3f, 0.9f, Vector3.Dot(n, down))) : null));
            }
        }
    }

    /// <summary>Fuß ohne Zehen (unter Schuhen und Strümpfen).</summary>
    public Skin Sock(int i) => _socks[i] ??= FootNet(i, true);
}
