using PoseStudio.Geometry;
using PoseStudio.Model;

namespace PoseStudio.Rendering;

/// <summary>Tageszeit aus dem Sonnenstand: In Kulissen (außer Studio) ist das Hauptlicht die Sonne. Knapp über dem Horizont wird es Abend,
/// darunter Nacht; dann geht der Mond auf der Gegenseite auf (im Innenraum brennt stattdessen die Lampe). Alle Übergänge sind stufenlos.</summary>
public sealed class DayLight
{
    public const double MinElevation = -60, LampMin = 5;

    /// <summary>Schnellwahl der Tageszeit über die Lichthöhe.</summary>
    public static readonly (string Name, double Elevation)[] Times = { ("Tag", 45), ("Abend", 6), ("Nacht", -28) };

    /// <summary>Index in Times für eine Lichthöhe.</summary>
    public static int TimeIndex(double elevation) => elevation >= 16 ? 0 : elevation >= -4 ? 1 : 2;

    /// <summary>Tageszeit per Schnellwahl setzen. Beim Wechsel zwischen Sonne und Mond dreht die Richtung mit, damit dieselbe Seite der Figur beleuchtet bleibt.</summary>
    public static void SetTime(LightSettings l, int index, SetType type)
    {
        double el = Times[index].Elevation;
        if (type != SetType.Room && el < 0 != l.Elevation < -4) l.Azimuth = l.Azimuth > 0 ? l.Azimuth - 180 : l.Azimuth + 180;
        l.Elevation = el;
    }

    /// <summary>Folgt die Kulisse dem Sonnenstand?</summary>
    public static bool Natural(SetType t) => t is not (SetType.None or SetType.Studio);

    /// <summary>Kleinste Lichthöhe, die in dieser Kulisse sinnvoll ist (Studiolampe bleibt über dem Boden).</summary>
    public static double MinFor(SetType t) => Natural(t) ? MinElevation : LampMin;

    /// <summary>Anteil Abend und Nacht (0..1).</summary>
    public double Evening { get; private init; }
    public double Night { get; private init; }
    /// <summary>Lampen und Fenster an (0..1).</summary>
    public double Lamps { get; private init; }
    /// <summary>Richtung zu Sonne und Mond (auch unter dem Horizont).</summary>
    public Vector3D Sun { get; private init; }
    public Vector3D Moon { get; private init; }
    /// <summary>Richtung zum Licht, das die Figur gerade trifft, seine Farbe und wie stark es da ist (0 in der Dämmerung).</summary>
    public Vector3D Key { get; private init; }
    public Vector3D KeyColor { get; private init; } = new(1, 1, 1);
    public double KeyStrength { get; private init; } = 1;
    /// <summary>Färbung von Umgebungslicht und Aufhellern sowie der flachen Anime-Darstellung.</summary>
    public Vector3D Ambient { get; private init; } = new(1, 1, 1);
    /// <summary>Färbung der Kulisse.</summary>
    public Vector3D SetTint { get; private init; } = new(1, 1, 1);

    public static DayLight For(LightSettings l, SetType type, OrbitCamera cam)
    {
        if (!Natural(type)) { var d = l.FromDirection(cam); return new DayLight { Sun = d, Moon = d, Key = d }; }
        bool inside = type == SetType.Room;
        double el = Math.Clamp(l.Elevation, MinElevation, 90), az = l.Azimuth + (l.FollowCamera ? cam.Yaw : 0);
        double night = Step(2, -12, el), eve = Step(25, 8, el), sunF = Step(-3, 6, el), nightF = Step(-5, -14, el);
        var moon = Dir(az + 180, Math.Clamp(12 - el, 20, 60));
        var night0 = inside ? Dir(az, 55) : moon;
        Vector3D T(Vector3D day, Vector3D evening, Vector3D dark) => Mix(Mix(day, evening, eve), dark, night);
        var white = new Vector3D(1, 1, 1);
        return new DayLight
        {
            Evening = eve, Night = night, Lamps = Step(12, 2, el), Sun = Dir(az, el), Moon = moon,
            Key = sunF > 0 ? Dir(az, Math.Max(el, 4)) : night0,
            KeyStrength = Math.Max(sunF, nightF),
            KeyColor = sunF > 0 ? Mix(white, inside ? new(1.0, 0.84, 0.66) : new(1.10, 0.78, 0.52), eve) : inside ? new(0.92, 0.77, 0.58) : new(0.34, 0.43, 0.66),
            Ambient = T(white, inside ? new(1.0, 0.90, 0.80) : new(1.0, 0.84, 0.78), inside ? new(0.92, 0.80, 0.68) : new(0.58, 0.68, 1.0)),
            SetTint = T(white, inside ? new(1.02, 0.92, 0.82) : new(1.04, 0.84, 0.72),
                inside ? new(0.92, 0.82, 0.70) : type == SetType.Snow ? new(0.30, 0.36, 0.50) : new(0.29, 0.37, 0.62)),
        };
    }

    /// <summary>Himmel der Kulisse zur Tageszeit (oben, Horizont, Silhouetten).</summary>
    public (Color Top, Color Horizon, Color Ridge) Sky(SetSky k) => (Mix3(k.Top, EveTop, NightTop), Mix3(k.Horizon, EveHorizon, NightHorizon), Mix3(k.RidgeColor, EveRidge, NightRidge));

    private static readonly Color EveTop = Color.FromRgb(0x4A, 0x5C, 0x93), EveHorizon = Color.FromRgb(0xF6, 0xB2, 0x7A), EveRidge = Color.FromRgb(0x7A, 0x5E, 0x78);
    private static readonly Color NightTop = Color.FromRgb(0x07, 0x0B, 0x1E), NightHorizon = Color.FromRgb(0x26, 0x34, 0x5A), NightRidge = Color.FromRgb(0x12, 0x1A, 0x33);

    private Color Mix3(Color day, Color eve, Color night)
    {
        byte M(byte a, byte b, byte c) { double x = a + (b - a) * Evening; return (byte)Math.Round(x + (c - x) * Night); }
        return Color.FromRgb(M(day.R, eve.R, night.R), M(day.G, eve.G, night.G), M(day.B, eve.B, night.B));
    }

    /// <summary>Kugeln und Strahl für die Vorschau: Sonne gelb bis orange, nachts zusätzlich der Mond.</summary>
    public IEnumerable<(MeshGeometry3D Mesh, Color Color)> Marker(Point3D center)
    {
        var sunCol = Color.FromRgb(0xFF, (byte)(0xD2 - 0x4A * Evening), 0x30);
        yield return (MeshFactory.Sphere(center + Sun * 1.05, 0.06), sunCol);
        bool sunLights = Vector3D.DotProduct(Sun, Key) > 0.9 && Night < 0.9;
        var col = sunLights ? sunCol : Color.FromRgb(0xC8, 0xD8, 0xFF);
        var at = center + (sunLights ? Sun : Key) * 1.05; var from = sunLights ? Sun : Key;
        if (!sunLights) yield return (MeshFactory.Sphere(at, 0.045), col);
        yield return (MeshFactory.Tube(at - from * 0.08, center + from * 0.45, 0.009, 0.004), col);
    }

    private static double Step(double a, double b, double x) { double t = Math.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
    private static Vector3D Mix(Vector3D a, Vector3D b, double t) => a + (b - a) * t;
    private static Vector3D Dir(double az, double el)
    {
        az *= Math.PI / 180; el *= Math.PI / 180;
        return new Vector3D(Math.Cos(el) * Math.Sin(az), Math.Sin(el), Math.Cos(el) * Math.Cos(az));
    }
}
