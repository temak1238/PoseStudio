using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PoseStudio.Swarm;

/// <summary>„Liste leeren“ mit Auswahl, was bleibt: Bilder der letzten N Kalendertage und/oder Bilder mit Stern. Betrifft Liste und
/// die lokalen Kopien in den Pose-Studio-Ordnern – nie die Bilder auf dem SwarmUI-Server.</summary>
public static class ResultPrune
{
    private static readonly Regex DateInPath = new(@"(?<!\d)(20\d\d)-(\d\d)-(\d\d)(?!\d)");
    private static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".webp", ".mp4", ".webm", ".gif", ".mov" };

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
