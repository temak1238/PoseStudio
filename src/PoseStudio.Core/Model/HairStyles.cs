using PoseStudio.Geometry;

namespace PoseStudio.Model;

/// <summary>Frisur-Einstellungen einer Figur (gespeichert in Einstellungen und Pose-Dateien).</summary>
public sealed class HairSettings
{
    /// <summary>Id der Frisur (siehe <see cref="HairStyleDef.All"/>); "auto" = nach Figur (Frau lang, Mann kurz).</summary>
    public string Style { get; set; } = "auto";
    /// <summary>Id des Ponys (siehe <see cref="BangsDef.All"/>).</summary>
    public string Bangs { get; set; } = "gerade";
    /// <summary>Länge in % der Grundlänge der Frisur.</summary>
    public double Length { get; set; } = 100;
    /// <summary>Fülle in %: Abstand vom Kopf und Breite der Strähnen.</summary>
    public double Volume { get; set; } = 100;
    /// <summary>Windstärke in % (0 = Haare hängen nur mit der Schwerkraft).</summary>
    public double Wind { get; set; } = 25;
    /// <summary>Wehrichtung relativ zur Figur in Grad: 0 = nach hinten, 90 = nach links (aus Sicht der Figur), 180 = nach vorne.</summary>
    public double WindDirection { get; set; } = 30;
    /// <summary>Schwung in % (Haare fliegen nach oben/außen wie bei Sprung oder Drehung).</summary>
    public double Lift { get; set; }
    /// <summary>Unordnung in %: Strähnen unterschiedlich lang und unterschiedlich stark bewegt.</summary>
    public double Messiness { get; set; } = 35;
    /// <summary>Wellen in %: 0 = glatt, 100 = kräftige Locken.</summary>
    public double Wave { get; set; }
    /// <summary>Zufallsvariante der Strähnen.</summary>
    public int Seed { get; set; } = 1;
    /// <summary>Realistische Figur: Frisur aus dem MakeHuman-Pack Hair 01 (Id), "auto" = nach Figur, "none" = eigene
    /// Strähnen-Frisur aus <see cref="Style"/> (mit Pony, Länge, Wind …).</summary>
    public string MhHair { get; set; } = "auto";

    public HairSettings Clone() => (HairSettings)MemberwiseClone();

    public void Clamp()
    {
        Length = Math.Clamp(Length, 40, 180);
        Volume = Math.Clamp(Volume, 50, 200);
        Wind = Math.Clamp(Wind, 0, 100);
        Lift = Math.Clamp(Lift, 0, 100);
        Messiness = Math.Clamp(Messiness, 0, 100);
        Wave = Math.Clamp(Wave, 0, 100);
        if (HairStyleDef.Find(Style) == null && Style != "auto") Style = "auto";
        if (BangsDef.Find(Bangs) == null) Bangs = "gerade";
    }

    /// <summary>Tatsächliche Frisur ("auto" aufgelöst).</summary>
    public HairStyleDef Resolve(bool female) => HairStyleDef.Find(Style) ?? HairStyleDef.Find(female ? "lang" : "kurz")!;
}

/// <summary>Eine Gruppe gleichartiger Strähnen. Winkel auf der Kopfhaut: phi von oben (0 = Scheitel, 90 = Höhe Kopfmitte),
/// theta um die Hochachse (0 = vorne, 90 = links der Figur, 180 = hinten). Längen in Metern bei Kopfgröße 100 %.</summary>
public sealed record StrandGroup
{
    public double PhiFrom { get; init; }
    public double PhiTo { get; init; }
    public double ThetaFrom { get; init; }
    public double ThetaTo { get; init; }
    public int Rows { get; init; } = 1;
    public int Cols { get; init; } = 1;
    /// <summary>Grundlänge; Strähnen weiter oben am Kopf werden automatisch um den Weg über den Kopf verlängert.</summary>
    public double Length { get; init; }
    public double Width { get; init; } = 0.045;
    /// <summary>Steifigkeit am Ansatz (größer = Strähne folgt länger der Kämmrichtung).</summary>
    public double Stiffness { get; init; } = 3;
    /// <summary>Wie stark Wind und Schwung wirken (Pony z. B. weniger).</summary>
    public double WindFactor { get; init; } = 1;
    /// <summary>Kämmrichtung um die Normale gedreht (Grad, + = zur rechten Seite der Figur); 0 = vom Scheitel weg.</summary>
    public double Sweep { get; init; }
    /// <summary>Länge folgt nicht der Ansatzhöhe (Pony: alle enden etwa auf gleicher Höhe über den Augen).</summary>
    public bool FixedLength { get; init; }
    /// <summary>Wächst die Länge mit der Einstellung "Länge"? (Pony nicht.)</summary>
    public bool Scales { get; init; } = true;
    /// <summary>Zusammengefasste Strähnen (Zopf): Ansatz an diesem Punkt der Kopfhaut statt verteilt.</summary>
    public (double Phi, double Theta)? Tie { get; init; }
    /// <summary>Austrittsrichtung am Haargummi (Kopf-System, wird normiert).</summary>
    public Vector3D TieDirection { get; init; } = new(0, -0.3, -1);
    /// <summary>Zusammengebundene Haare als Zopf geflochten statt als offener Schweif.</summary>
    public bool Braid { get; init; }
    /// <summary>Wie weit die Strähne am Ansatz absteht (0 = liegt an).</summary>
    public double Spread { get; init; } = 0.25;
    /// <summary>Zufällige Drehung der Kämmrichtung (± Grad).</summary>
    public double Scatter { get; init; }
    public int Segments { get; init; } = 10;
    /// <summary>Liegt auf ganzer Länge am Kopf an (Kurzhaar).</summary>
    public bool HugAll { get; init; }
}

/// <summary>Frisur = Haarkappe + Strähnen-Gruppen + Extras. Neue Frisuren: einfach einen Eintrag in <see cref="All"/> ergänzen.</summary>
public sealed record HairStyleDef(string Id, string Name, double CapBack, IReadOnlyList<StrandGroup> Groups)
{
    /// <summary>Haarknoten (Dutt) an dieser Stelle der Kopfhaut (phi, theta, Radius).</summary>
    public (double Phi, double Theta, double Radius)? Bun { get; init; }
    /// <summary>Seitensträhnen vor den Ohren (typisch Anime) mit dieser Länge; 0 = keine.</summary>
    public double SideLocks { get; init; }

    // Deckhaar: Seiten und Hinterkopf, Ansätze verteilt; vorne bleibt das Gesicht frei (Pony kommt extra)
    private static StrandGroup Cover(double length, int segments = 10, double stiffness = 3, double width = 0.058) => new()
    {
        PhiFrom = 20, PhiTo = 78, ThetaFrom = 66, ThetaTo = 294, Rows = 4, Cols = 17,
        Length = length, Width = width, Stiffness = stiffness, Segments = segments
    };
    // Oberkopf vorne nach hinten gekämmt (unter dem Pony bzw. bei offener Stirn sichtbar)
    private static StrandGroup Top(double length, int segments = 10) => new()
    {
        PhiFrom = 8, PhiTo = 26, ThetaFrom = -60, ThetaTo = 60, Rows = 2, Cols = 8,
        Length = length, Width = 0.055, Stiffness = 4, Sweep = 180, Segments = segments
    };

    public static readonly IReadOnlyList<HairStyleDef> All = new[]
    {
        new HairStyleDef("kurz", "Kurz", 118, new[]
        {
            Cover(0.125, 7, 5, 0.034) with { PhiFrom = 14, PhiTo = 74, Rows = 4, Cols = 21, HugAll = true, FixedLength = true, Scatter = 9 },
            Top(0.13, 7) with { Stiffness = 5, FixedLength = true, HugAll = true, Width = 0.036, Scatter = 9 },
        }),
        new HairStyleDef("strubbel", "Strubbelig", 118, new[]
        {
            Cover(0.115, 6, 7, 0.030) with { PhiFrom = 10, PhiTo = 80, Rows = 5, Cols = 18, FixedLength = true, Spread = 0.42, Scatter = 32 },
            Top(0.10, 6) with { Stiffness = 7, FixedLength = true, Spread = 0.40, Width = 0.030, Scatter = 45 },
        }),
        new HairStyleDef("bob", "Bob (Kinnlänge)", 125, new[] { Cover(0.10, 8, 3.5), Top(0.12, 8) }) { SideLocks = 0.12 },
        new HairStyleDef("schulter", "Schulterlang", 128, new[] { Cover(0.20), Top(0.22) }) { SideLocks = 0.2 },
        new HairStyleDef("lang", "Lang (Rücken)", 128, new[] { Cover(0.38, 12), Top(0.4, 12) }) { SideLocks = 0.3 },
        new HairStyleDef("sehrlang", "Sehr lang (Hüfte)", 128, new[] { Cover(0.58, 14), Top(0.6, 14) }) { SideLocks = 0.42 },
        new HairStyleDef("zopf", "Pferdeschwanz", 132, new[]
        {
            new StrandGroup { Tie = (58, 180), TieDirection = new Vector3D(0, 0.15, -1), Cols = 15, Length = 0.36, Width = 0.032, Stiffness = 4, Segments = 12 },
        }) { SideLocks = 0.14 },
        new HairStyleDef("zoepfe", "Zwei Zöpfe (Twintails)", 132, new[]
        {
            new StrandGroup { Tie = (58, 112), TieDirection = new Vector3D(1, 0.1, -0.35), Cols = 13, Length = 0.38, Width = 0.028, Stiffness = 4, Segments = 12 },
            new StrandGroup { Tie = (58, -112), TieDirection = new Vector3D(-1, 0.1, -0.35), Cols = 13, Length = 0.38, Width = 0.028, Stiffness = 4, Segments = 12 },
        }) { SideLocks = 0.14 },
        new HairStyleDef("geflochten", "Geflochtener Zopf", 132, new[]
        {
            new StrandGroup { Tie = (92, 180), TieDirection = new Vector3D(0, -0.6, -1), Braid = true, Length = 0.42, Width = 0.034, Stiffness = 2.5, Segments = 14 },
        }) { SideLocks = 0.14 },
        new HairStyleDef("zoepfegefl", "Zwei geflochtene Zöpfe", 132, new[]
        {
            new StrandGroup { Tie = (98, 128), TieDirection = new Vector3D(0.8, -0.8, -0.3), Braid = true, Length = 0.36, Width = 0.028, Stiffness = 2, Segments = 14 },
            new StrandGroup { Tie = (98, -128), TieDirection = new Vector3D(-0.8, -0.8, -0.3), Braid = true, Length = 0.36, Width = 0.028, Stiffness = 2, Segments = 14 },
        }) { SideLocks = 0.12 },
        new HairStyleDef("halboffen", "Halboffen", 128, new[]
        {
            Cover(0.36, 12) with { PhiFrom = 52, Rows = 3 },
            new StrandGroup { Tie = (46, 180), TieDirection = new Vector3D(0, 0.1, -1), Cols = 11, Length = 0.26, Width = 0.030, Stiffness = 3, Segments = 10 },
        }) { SideLocks = 0.28 },
        new HairStyleDef("dutt", "Dutt", 132, Array.Empty<StrandGroup>()) { Bun = (46, 180, 0.050), SideLocks = 0.12 },
    };

    public static HairStyleDef? Find(string id) => All.FirstOrDefault(s => s.Id == id);
}

/// <summary>Pony-Varianten (unabhängig von der Frisur kombinierbar). Länge 1 = bis knapp über die Augenbrauen.</summary>
public sealed record BangsDef(string Id, string Name, double CapFront, IReadOnlyList<StrandGroup> Groups)
{
    private static StrandGroup Fringe(double from, double to, int cols, double length, double sweep) => new()
    {
        PhiFrom = 8, PhiTo = 36, ThetaFrom = from, ThetaTo = to, Rows = 3, Cols = cols,
        Length = length, Width = 0.036, Stiffness = 5, WindFactor = 0.3, Sweep = sweep, Spread = 0.16, Scatter = 5, FixedLength = true, Scales = false, Segments = 6
    };

    public static readonly IReadOnlyList<BangsDef> All = new[]
    {
        new BangsDef("gerade", "Gerader Pony", 40, new[] { Fringe(-60, 60, 11, 1.0, 0) }),
        new BangsDef("seitlich", "Seitlicher Pony", 40, new[] { Fringe(-60, 54, 11, 1.06, 38) }),
        new BangsDef("scheitel", "Mittelscheitel", 40, new[] { Fringe(-60, -5, 6, 1.15, 42), Fringe(5, 60, 6, 1.15, -42) }),
        new BangsDef("offen", "Stirn frei", 58, Array.Empty<StrandGroup>()),
    };

    public static BangsDef? Find(string id) => All.FirstOrDefault(s => s.Id == id);
}
