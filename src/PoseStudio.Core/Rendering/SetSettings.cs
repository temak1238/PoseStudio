using PoseStudio.Geometry;
namespace PoseStudio.Rendering;

public enum SetType
{
    None,
    Studio,
    Meadow,
    Beach,
    Desert,
    Snow,
    Room,
    Street,
    Forest
}

/// <summary>Einstellungen der 3D-Kulisse.</summary>
public sealed class SetSettings
{
    public SetType Type { get; set; } = SetType.None;
    /// <summary>Studiofarbe bzw. Wandfarbe im Innenraum.</summary>
    public string Color { get; set; } = "#D9D5CE";
    /// <summary>Bodenbelag im Innenraum: Wood, Tiles, Concrete, Carpet.</summary>
    public string Floor { get; set; } = "Wood";
    public double RoomWidth { get; set; } = 6;
    /// <summary>Abstand der Rückwand hinter der Figur (Meter).</summary>
    public double WallDistance { get; set; } = 3;
    /// <summary>Tageszeit: Day, Evening, Night (nicht im Studio).</summary>
    public string Time { get; set; } = "Day";
    /// <summary>Innenraum eingerichtet (Vorhänge, Sideboard, Bild, Pflanze, Teppich).</summary>
    public bool Furnished { get; set; } = true;
    public bool HorizonLine { get; set; } = false;

    public SetSettings Clone() => (SetSettings)MemberwiseClone();

    public void Clamp()
    {
        RoomWidth = Math.Clamp(RoomWidth, 3, 14);
        WallDistance = Math.Clamp(WallDistance, 1.2, 12);
        if (Time is not ("Day" or "Evening" or "Night")) Time = "Day";
    }

    /// <summary>Auswahl für beide Oberflächen.</summary>
    public static readonly (SetType Type, string Name)[] Types =
    {
        (SetType.None, "Keine (einfarbig / Bild)"), (SetType.Studio, "Fotostudio (Hohlkehle)"), (SetType.Meadow, "Draußen – Wiese"), (SetType.Forest, "Draußen – Wald"),
        (SetType.Beach, "Draußen – Strand"), (SetType.Desert, "Draußen – Wüste"), (SetType.Snow, "Draußen – Schnee"), (SetType.Room, "Innenraum"), (SetType.Street, "Straße"),
    };
    public static readonly (string Id, string Name)[] Times = { ("Day", "Tag"), ("Evening", "Abend"), ("Night", "Nacht") };

    public string CacheKey => $"{Type}|{Color}|{Floor}|{RoomWidth:F2}|{WallDistance:F2}|{Time}|{Furnished}";
}
