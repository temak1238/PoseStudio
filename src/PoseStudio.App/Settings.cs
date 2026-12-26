using System.Text.Json;
using System.Text.Json.Serialization;
using PoseStudio.Model;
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

    public const int MinScale = 60, MaxScale = 130;

    private string? _file;
    private string _saved = "";

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "PoseStudio-Neu");

    /// <param name="folder">Ablage; null = nichts speichern (Tests).</param>
    public static Settings Load(string? folder)
    {
        if (folder == null) return new Settings();
        string file = Path.Combine(folder, "einstellungen.json");
        Settings s = new();
        try
        {
            if (File.Exists(file)) s = JsonSerializer.Deserialize(File.ReadAllText(file), SettingsJson.Default.Settings) ?? s;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Unlesbare Datei beiseitelegen statt beim nächsten Speichern zu überschreiben
            try { File.Copy(file, file + ".defekt", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
        s._file = file;
        s.Set ??= new(); s.Light ??= new(); s.Folded ??= new(); s.PoseTab ??= "Szene"; s.GenerateTab ??= "Prompt";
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

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
