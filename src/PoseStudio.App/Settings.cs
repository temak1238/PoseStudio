using System.Text.Json;
using System.Text.Json.Serialization;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;

namespace PoseStudio.App;

public enum Area { Pose, Generate, Results }

/// <summary>Gemerkter Zustand der Oberfläche. Die neue App hat bis zum Umstieg (Stufe 5) einen eigenen Ordner und rührt die Daten der heutigen Apps nicht an.</summary>
public sealed class Settings
{
    /// <summary>true = dunkel, false = hell, null = wie das Gerät.</summary>
    public bool? Dark { get; set; } = true;
    /// <summary>Größe der Bedienung in Prozent.</summary>
    public int Scale { get; set; } = 100;
    public Area Area { get; set; } = Area.Pose;
    public string PoseTab { get; set; } = "Szene";
    public string GenerateTab { get; set; } = "Prompt";
    public bool PanelHidden { get; set; }
    /// <summary>Eingeklappte Abschnitte (Bereich/Name).</summary>
    public HashSet<string> Folded { get; set; } = new();
    public SetSettings Set { get; set; } = new() { Type = SetType.Studio };
    public LightSettings Light { get; set; } = new();
    public CameraData? Camera { get; set; }

    // ---- Szene
    public List<PoseData>? Figures { get; set; }
    public int ActiveFigure { get; set; }
    /// <summary>Name beim Speichern: zuletzt gewählte Vorlage oder geöffnete Szene.</summary>
    public string SceneName { get; set; } = "Pose";
    public string Background { get; set; } = "#EEEEEE";
    public string? BackgroundImage { get; set; }
    public ImageStretch Stretch { get; set; } = ImageStretch.UniformToFill;
    /// <summary>Boden mit Raster und Bodenschatten in der Ansicht (ohne Kulisse).</summary>
    public bool Floor { get; set; }
    public bool Shadow { get; set; } = true;

    // ---- Bedienung der Ansicht
    /// <summary>Bildausschnitt der Ansicht: Schlüssel aus AspectFormat, leer = ganze Fläche.</summary>
    public string Format { get; set; } = "";
    public bool Guides { get; set; }
    /// <summary>Arme und Beine gleiten beim Ziehen am Körper entlang.</summary>
    public bool Collision { get; set; } = true;
    public bool AutoGround { get; set; } = true;
    /// <summary>Antippen einer anderen Figur macht sie zur aktiven.</summary>
    public bool PickFigures { get; set; } = true;
    /// <summary>Haare und Stoff: 0 = immer rechnen, 1 = beim Ziehen einfrieren, 2 = eingefroren.</summary>
    public int Dynamics { get; set; } = 1;
    public bool KeepSize { get; set; } = true;
    public int PhotoOpacity { get; set; } = 50;
    public bool PhotoFingers { get; set; } = true;
    /// <summary>Körper aus RTMW3D statt MediaPipe, wenn eingerichtet.</summary>
    public bool PhotoExact { get; set; } = true;

    // ---- Generieren
    public PoseStudio.Swarm.SwarmSettings? Swarm { get; set; }
    public GenSource Source { get; set; }
    /// <summary>Eigenes Bild als Quelle (Kopie im Datenordner).</summary>
    public string? SourceImage { get; set; }
    /// <summary>Bildformat ohne Szene (Schlüssel aus AspectFormat).</summary>
    public string GenFormat { get; set; } = "3x4";
    /// <summary>Tablet: Ergebnisse im gemeinsamen Ordner ablegen; das Gerät selbst behält nur einen kleinen Zwischenspeicher.</summary>
    public bool CopyResults { get; set; }
    /// <summary>Werte des Bearbeiters.</summary>
    public EditSettings Edit { get; set; } = new();
    /// <summary>Breite des Bedienfelds quer (vor dem Skalieren) und sein Anteil an der Höhe hochkant; 0 = üblich.</summary>
    public double PanelWidth { get; set; }
    public double PanelShare { get; set; }
    /// <summary>Gilt für Bilder, bei denen Schritte, CFG, Sampler oder Scheduler auf „Standard“ stehen; 0 bzw. leer = was im Modell oder in SwarmUI hinterlegt ist.</summary>
    public int DefaultSteps { get; set; }
    public double DefaultCfg { get; set; }
    public string DefaultSampler { get; set; } = "";
    public string DefaultScheduler { get; set; } = "";
    /// <summary>SwarmUI legt Bilder in Unterordner Hoch, Quer und Quadrat.</summary>
    public bool SortByShape { get; set; }
    /// <summary>LoRAs, deren Einstellungen aufgeklappt sind; sonst zeigt die Liste nur Bild und Name.</summary>
    public HashSet<string> OpenLoras { get; set; } = new();

    // ---- Dateien
    /// <summary>Merkzeichen des gewählten Ordners für Bilder und Vorlagen; null = Standard.</summary>
    public string? Folder { get; set; }
    public string? FolderName { get; set; }
    /// <summary>Zielordner je Windows-PC (Rechnername → Pfad): Bei synchronisiertem Datenordner hat jeder seinen eigenen.</summary>
    public Dictionary<string, string>? PcFolders { get; set; }
    /// <summary>Ergebnisse der bisherigen Programme weiterführen: fester Ordner (Tablet) bzw. „SwarmUI“ im Zielordner (PC). Sonst „Ergebnisse“ im Datenordner.</summary>
    public string? ResultsFolder { get; set; }
    public bool OldResults { get; set; }
    /// <summary>Tablet: gemeinsamer Ordner und der eigene Unterordner darin; leer = Speicherordner, „SwarmUI-Tablet“.</summary>
    public string? CopyFolder { get; set; }
    public string? CopyName { get; set; }
    /// <summary>Ergebnisse des anderen Geräts, falls sie nicht neben den eigenen liegen: am Tablet Merkzeichen des Ordners, am PC je Rechner ein Pfad.</summary>
    public string? OtherFolder { get; set; }
    public Dictionary<string, string>? OtherPcFolders { get; set; }
    /// <summary>Beim ersten Start aus den bisherigen Programmen übernommen und noch nicht gemeldet.</summary>
    public bool TakenOver { get; set; }
    public bool CheckUpdates { get; set; } = true;
    public string? SkipUpdate { get; set; }
    public ExportSettings Export { get; set; } = new();

    public const int MinScale = 60, MaxScale = 130;

    /// <summary>Datenordner der App; null = nichts speichern (Tests).</summary>
    [JsonIgnore] public string? DataFolder { get; private set; }

    private string? _file;
    private string _saved = "";

    public static string DefaultFolder => Edition.DataFolder;

    /// <param name="folder">Ablage; null = nichts speichern (Tests).</param>
    public static Settings Load(string? folder, OldData? old = null)
    {
        if (folder == null) return new Settings();
        string file = Path.Combine(folder, "einstellungen.json");
        Settings s = new();
        // Erster Start: Daten der bisherigen Programme übernehmen. Scheitert das, beginnt die App leer, die alten Dateien bleiben
        if (old != null && !File.Exists(file)) try { s = Takeover.Run(old, folder) ?? s; } catch (Exception) { s = new(); }
        try
        {
            if (File.Exists(file)) s = JsonSerializer.Deserialize(File.ReadAllText(file), SettingsJson.Default.Settings) ?? s;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Unlesbare Datei beiseitelegen statt beim nächsten Speichern zu überschreiben
            try { File.Copy(file, file + ".defekt", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
        s._file = file; s.DataFolder = folder;
        s.Set ??= new(); s.Edit ??= new(); s.OpenLoras ??= new(); s.DefaultSampler ??= ""; s.DefaultScheduler ??= ""; s.Light ??= new(); s.Folded ??= new(); s.PoseTab ??= "Szene"; s.GenerateTab ??= "Prompt"; s.Background ??= "#EEEEEE"; if (string.IsNullOrWhiteSpace(s.SceneName)) s.SceneName = "Pose"; s.Format ??= ""; s.Export ??= new(); s.GenFormat ??= "3x4"; if (!Enum.IsDefined(s.Source)) s.Source = GenSource.Scene; s.Export.Clamp();
        s.Set.Clamp(); s.Light.Clamp(); s.Scale = Math.Clamp(s.Scale, MinScale, MaxScale);
        if (!Enum.IsDefined(s.Area)) s.Area = Area.Pose;
        return s;
    }

    /// <summary>Speichert nur bei Änderungen; erst daneben schreiben, dann tauschen – ein Abbruch lässt die alte Datei heil.</summary>
    public bool Save()
    {
        if (_file == null) return false;
        string json = JsonSerializer.Serialize(this, SettingsJson.Default.Settings);
        if (json == _saved) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".neu", json);
            File.Move(_file + ".neu", _file, true);
            _saved = json;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>Einstellungen für „Bild exportieren“.</summary>
public sealed class ExportSettings
{
    public List<string> Formats { get; set; } = new() { "3x4" };
    public int LongSide { get; set; } = 1920;
    public int Width { get; set; } = 1200;
    public int Height { get; set; } = 1600;
    public bool Png { get; set; }
    public int Quality { get; set; } = 95;
    public bool Transparent { get; set; }
    public bool Floor { get; set; }
    public bool Shadow { get; set; }
    public string Name { get; set; } = "pose";
    /// <summary>Normales Bild; dazu ControlNet-Bilder mit gleichem Ausschnitt.</summary>
    public bool Image { get; set; } = true;
    public bool Pose3D { get; set; }
    public bool Regions { get; set; }

    public void Clamp()
    {
        Formats ??= new(); Name = string.IsNullOrWhiteSpace(Name) ? "pose" : Name;
        LongSide = Math.Clamp(LongSide, 64, 8192); Width = Math.Clamp(Width, 16, 8192); Height = Math.Clamp(Height, 16, 8192); Quality = Math.Clamp(Quality, 50, 100);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(PoseStudio.Swarm.SwarmSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
