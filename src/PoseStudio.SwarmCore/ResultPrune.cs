using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PoseStudio.Swarm;

/// <summary>„Liste leeren“ mit Auswahl, was bleibt: Bilder der letzten N Kalendertage und/oder Bilder mit Stern. Betrifft Liste und
/// die lokalen Kopien in den Pose-Studio-Ordnern – nie die Bilder auf dem SwarmUI-Server.</summary>
public static class ResultPrune
{
    private static readonly Regex DateInPath = new(@"(?<!\d)(20\d\d)-(\d\d)-(\d\d)(?!\d)");
    private static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".webp", ".mp4", ".webm", ".gif", ".mov" };

    /// <summary>Wann ein Ergebnis entstand: Datum aus dem SwarmUI-Pfad („raw/2026-11-29/…“), sonst Änderungsdatum der lokalen Datei.</summary>
    public static DateTime DateOf(string? localPath, string? serverPath)
    {
        if (DateFromServerPath(serverPath) is { } d) return d;
        try { if (localPath != null && File.Exists(localPath)) return File.GetLastWriteTime(localPath); } catch { }
        return DateTime.MinValue;
    }

    public static DateTime? DateFromServerPath(string? serverPath)
    {
        if (serverPath != null && DateInPath.Match(serverPath) is { Success: true } m
            && DateTime.TryParse($"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value}", System.Globalization.CultureInfo.InvariantCulture,
                                 System.Globalization.DateTimeStyles.None, out var d))
            return d;
        return null;
    }

    /// <summary>Bleibt das Ergebnis? keepDays = Anzahl Kalendertage inklusive heute (0 = keine nach Datum).</summary>
    public static bool Keep(DateTime date, bool starred, int keepDays, bool keepStarred, DateTime now)
    {
        if (keepStarred && starred) return true;
        return keepDays > 0 && date.Date > now.Date.AddDays(-keepDays);
    }

    public static bool IsResultImage(string name) =>
        ImageExt.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>Datum und Stern einer Bilddatei aus ihrer Begleitdatei (name.png.json: „server“, „starred“), sonst Dateidatum.</summary>
    public static (DateTime Date, bool Starred) InfoOf(string? sidecarJson, DateTime fileTime)
    {
        try
        {
            if (sidecarJson != null && JsonNode.Parse(sidecarJson) is JsonObject o)
                return (DateFromServerPath(o["server"]?.ToString()) ?? fileTime, o["starred"]?.ToString() == "true");
        }
        catch { }
        return (fileTime, false);
    }

    /// <summary>Bilddateien in einem lokalen Ergebnisordner, die nach der Regel weg sollen (ohne die, die in der Liste bleiben).
    /// Liefert die Bildpfade; die Begleitdatei (.json) und bei Videos das Standbild (.poster) gehören jeweils dazu.</summary>
    public static List<string> FilesToPrune(string folder, int keepDays, bool keepStarred, DateTime now, IEnumerable<string> keepPaths)
    {
        var res = new List<string>();
        if (!Directory.Exists(folder)) return res;
        var keep = new HashSet<string>(keepPaths.Select(p => Path.GetFileName(p)), StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(folder))
        {
            string name = Path.GetFileName(f);
            if (!IsResultImage(name) || keep.Contains(name)) continue;
            string? side = null;
            try { if (File.Exists(f + ".json")) side = File.ReadAllText(f + ".json"); } catch { }
            var (date, starred) = InfoOf(side, File.GetLastWriteTime(f));
            if (!Keep(date, starred, keepDays, keepStarred, now)) res.Add(f);
        }
        return res;
    }

    /// <summary>Kurztext für die Rückfrage, z. B. „Bilder der letzten 4 Tage und alle mit Stern bleiben“.</summary>
    public static string Describe(int keepDays, bool keepStarred) =>
        (keepDays, keepStarred) switch
        {
            (<= 0, false) => "Alle Bilder werden entfernt",
            (<= 0, true) => "Nur Bilder mit Stern bleiben",
            (1, false) => "Bilder von heute bleiben",
            (1, true) => "Bilder von heute und alle mit Stern bleiben",
            (_, false) => $"Bilder der letzten {keepDays} Tage bleiben",
            _ => $"Bilder der letzten {keepDays} Tage und alle mit Stern bleiben",
        };
}
