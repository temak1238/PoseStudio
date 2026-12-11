using PoseStudio.Geometry;
using System.IO;
using System.Text.Json;

namespace PoseStudio.Model;

public sealed class CameraData
{
    public double Yaw { get; set; }
    public double Pitch { get; set; }
    public double Distance { get; set; }
    public double FocalLength { get; set; }
    public double[] Target { get; set; } = new double[3];
}

public sealed class PoseData
{
    public string App { get; set; } = "PoseStudio";
    public int Version { get; set; } = 1;
    public Dictionary<string, double[]> Joints { get; set; } = new();
    public double[] RootPosition { get; set; } = new double[3];
    public CameraData? Camera { get; set; }
    public FigureData? Figure { get; set; }
    public PropSettings? Prop { get; set; }
    public string? BodyColor { get; set; }
    public string? HairColor { get; set; }
    /// <summary>Referenzfoto dieser Figur (nur Vorschau).</summary>
    public string? ReferenceImage { get; set; }
    /// <summary>Alle Figuren der Szene (ab Version 0.8); fehlt bei älteren Dateien mit nur einer Figur.</summary>
    public List<PoseData>? Figures { get; set; }
    public int ActiveFigure { get; set; }
    public PoseStudio.Rendering.LightSettings? Light { get; set; }
    public PoseStudio.Rendering.SetSettings? Set { get; set; }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Tiefe Kopie (über JSON).</summary>
    public static PoseData Clone(PoseData p) => JsonSerializer.Deserialize<PoseData>(JsonSerializer.Serialize(p))!;

    public void Save(string path) => File.WriteAllText(path, ToJson());

    /// <summary>Als JSON (gleiches Format wie die .pose.json-Dateien der Bibliothek).</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static PoseData FromJson(string json) =>
        JsonSerializer.Deserialize<PoseData>(json, Options) ?? throw new InvalidDataException("Die Pose-Datei ist leer oder ungültig.");

    public static PoseData Load(string path) =>
        JsonSerializer.Deserialize<PoseData>(File.ReadAllText(path), Options)
        ?? throw new InvalidDataException("Die Pose-Datei ist leer oder ungültig.");
}
