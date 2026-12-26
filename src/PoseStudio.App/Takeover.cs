using System.Text.Json;
using System.Text.Json.Nodes;
using PoseStudio.Rendering;

namespace PoseStudio.App;

/// <summary>Wo die bisherigen Programme ihre Daten haben.</summary>
/// <param name="Folder">Ordner mit settings.json.</param>
/// <param name="Tablet">Swarm-App vom Tablet, sonst das Windows-Programm.</param>
/// <param name="Results">Ordner der Ergebnisse (Tablet); am PC steht er in den Einstellungen.</param>
/// <param name="Program">Programmordner (PC), für Bilder im SwarmCache.</param>
public sealed record OldData(string Folder, bool Tablet, string? Results, string? Program);

/// <summary>Übernimmt beim ersten Start der endgültigen Ausgabe Einstellungen, Server, Profile, Ordner, Warteschlange und Ergebnisse. Die alten Dateien
/// werden vorher gesichert und nie verändert; die Ergebnisse bleiben, wo sie sind.</summary>
internal static class Takeover
{
    public const string BackupName = "Sicherung-vor-Umstieg", TabletResults = "SwarmUI-Tablet";

    /// <summary>Liefert die übernommenen Einstellungen; null = es gibt nichts Altes. Was unlesbar ist, bleibt auf dem Standard.</summary>
    public static Settings? Run(OldData old, string dataFolder)
    {
        string file = Path.Combine(old.Folder, "settings.json"); if (!File.Exists(file)) return null;
        Backup(old, dataFolder);
        JsonObject? o; string text; try { text = File.ReadAllText(file); o = JsonNode.Parse(text) as JsonObject; } catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
        if (o == null) return null;
        var s = Read(old.Tablet ? FromTablet(o, old) : FromWindows(o));
        try { s.Swarm = SwarmHub.Parse(text); } catch (Exception e) when (e is JsonException or NotSupportedException) { }
        if (old.Tablet) { if (s.Swarm != null && (bool?)Plain(o, "HistoryPromptsOnly") == true) s.Swarm.HistoryPromptsOnly = true; Queue(old, dataFolder); }
        else if (s.Swarm is { InitFile: { Length: > 0 } init } w && !Path.IsPathRooted(init)) w.InitFile = Path.Combine(old.Program ?? "", "SwarmCache", init);
        s.TakenOver = true; return s;
    }

    private static void Backup(OldData old, string dataFolder)
    {
        string to = Path.Combine(dataFolder, BackupName); if (Directory.Exists(to)) return;
        Directory.CreateDirectory(to);
        foreach (var name in new[] { "settings.json", "queue.json", "llm-keys.dat" }) if (File.Exists(Path.Combine(old.Folder, name))) File.Copy(Path.Combine(old.Folder, name), Path.Combine(to, name));
        string poses = Path.Combine(old.Folder, "Vorlagen"); if (!Directory.Exists(poses)) return;
        foreach (var f in Directory.EnumerateFiles(poses, "*", SearchOption.AllDirectories)) { string d = Path.Combine(to, "Vorlagen", Path.GetRelativePath(poses, f)); Directory.CreateDirectory(Path.GetDirectoryName(d)!); File.Copy(f, d); }
    }

    /// <summary>Offene Aufträge; das Format ist gleich geblieben.</summary>
    private static void Queue(OldData old, string dataFolder) { string from = Path.Combine(old.Folder, "queue.json"), to = Path.Combine(dataFolder, "warteschlange.json"); if (File.Exists(from) && !File.Exists(to)) File.Copy(from, to); }

    private static JsonNode? Plain(JsonObject o, string name) => o[name]?.DeepClone();
    private static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue(out string? t) && !string.IsNullOrWhiteSpace(t) ? t : null;
    private static bool? Flag(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue(out bool b) ? b : null;

    private static JsonObject FromWindows(JsonObject o)
    {
        var n = new JsonObject();
        foreach (var (from, to) in new[] { ("Background", "Background"), ("BackgroundImage", "BackgroundImage"), ("BackgroundStretch", "Stretch"), ("FloorPreview", "Floor"), ("ShadowPreview", "Shadow"), ("PreviewFormat", "Format"), ("Guides", "Guides"), ("Light", "Light"), ("Set", "Set"),
            ("Figures", "Figures"), ("ActiveFigure", "ActiveFigure"), ("Collision", "Collision"), ("DynamicsMode", "Dynamics"), ("PhotoFingers", "PhotoFingers"), ("PhotoBodyRtmw3d", "PhotoExact"), ("ClickSelectsFigure", "PickFigures"), ("CheckUpdates", "CheckUpdates"), ("SkipUpdateVersion", "SkipUpdate") })
            if (o[from] != null) n[to] = Plain(o, from);
        if (o["ReferenceOpacity"] is JsonValue r && r.TryGetValue(out double opacity)) n["PhotoOpacity"] = (int)Math.Round(opacity);
        n["Dark"] = Text(o, "UiTheme") switch { "Hell" => false, "Dunkel" => true, _ => null };
        var e = new JsonObject();
        foreach (var (from, to) in new[] { ("ExportFormats", "Formats"), ("LongSide", "LongSide"), ("CustomWidth", "Width"), ("CustomHeight", "Height"), ("OutputPng", "Png"), ("JpegQuality", "Quality"), ("Transparent", "Transparent"), ("FloorExport", "Floor"), ("ShadowExport", "Shadow"), ("FilePrefix", "Name"), ("ControlNet3D", "Pose3D"), ("ControlNetRegions", "Regions") })
            if (o[from] != null) e[to] = Plain(o, from);
        if (Flag(o, "ControlNetOnly") == true) e["Image"] = false;
        n["Export"] = e;
        // Je PC ein eigener Zielordner: bei synchronisiertem Programmordner gelten die der anderen weiter
        var folders = new JsonObject(); if (o["OutputFolders"] is JsonObject many) foreach (var (pc, path) in many) if (path != null) folders[pc] = path.DeepClone();
        string? own = (many2(o)?.FirstOrDefault(p => p.Key.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)).Value)?.ToString() ?? (Text(o, "OutputFolder") is { } f && Directory.Exists(f) ? f : null);
        if (own != null) folders[Environment.MachineName] = own;
        n["PcFolders"] = folders; n["OldResults"] = true;
        return n;
        static JsonObject? many2(JsonObject o) => o["OutputFolders"] as JsonObject;
    }

    private static readonly (string Tall, string Wide)[] Formats = [("1x1", "1x1"), ("4x5", "5x4"), ("3x4", "4x3"), ("2x3", "3x2"), ("9x16", "16x9"), ("9x16", "21x9")];

    private static JsonObject FromTablet(JsonObject o, OldData old)
    {
        var n = new JsonObject { ["Source"] = (int?)Plain(o, "Source") switch { 1 => nameof(GenSource.Scene), 2 => nameof(GenSource.Image), _ => nameof(GenSource.PromptOnly) }, ["Area"] = nameof(Area.Generate) };
        if (Text(o, "ImagePath") is { } image && File.Exists(image)) n["SourceImage"] = image;
        if ((int?)Plain(o, "Format") is >= 0 and var f && f < Formats.Length) n["GenFormat"] = Flag(o, "Portrait") == false ? Formats[f].Wide : Formats[f].Tall;
        if (Text(o, "TemplateFolder") is { } folder) { n["Folder"] = folder; n["FolderName"] = Text(o, "TemplateName"); }
        if (Text(o, "ResultFolder") is { } results) { n["CopyResults"] = true; n["CopyFolder"] = results; n["CopyName"] = TabletResults; }
        if (Text(o, "SkipUpdateVersion") is { } skip) n["SkipUpdate"] = skip;
        if (old.Results is { } r && Directory.Exists(r)) n["ResultsFolder"] = r;
        return n;
    }

    /// <summary>Felder einzeln prüfen: Ein unlesbares darf die übrigen nicht mitreißen.</summary>
    private static Settings Read(JsonObject all)
    {
        var good = new JsonObject();
        foreach (var (name, value) in all)
        {
            var one = new JsonObject { [name] = value?.DeepClone() };
            try { if (JsonSerializer.Deserialize(one, SettingsJson.Default.Settings) != null) good[name] = value?.DeepClone(); } catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException) { }
        }
        return JsonSerializer.Deserialize(good, SettingsJson.Default.Settings) ?? new Settings();
    }
}
