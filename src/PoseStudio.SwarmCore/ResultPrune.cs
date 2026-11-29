using System.Text.RegularExpressions;

namespace PoseStudio.Swarm;

/// <summary>„Liste leeren“ mit Auswahl, was bleibt: Bilder der letzten N Kalendertage und/oder Bilder mit Stern.</summary>
public static class ResultPrune
{
    private static readonly Regex DateInPath = new(@"(?<!\d)(20\d\d)-(\d\d)-(\d\d)(?!\d)");

    /// <summary>Wann ein Ergebnis entstand: Datum aus dem SwarmUI-Pfad („raw/2026-11-29/…“), sonst Änderungsdatum der lokalen Datei.</summary>
    public static DateTime DateOf(string? localPath, string? serverPath)
    {
        if (serverPath != null && DateInPath.Match(serverPath) is { Success: true } m
            && DateTime.TryParse($"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value}", System.Globalization.CultureInfo.InvariantCulture,
                                 System.Globalization.DateTimeStyles.None, out var d))
            return d;
        try { if (localPath != null && File.Exists(localPath)) return File.GetLastWriteTime(localPath); } catch { }
        return DateTime.MinValue;
    }

    /// <summary>Bleibt das Ergebnis in der Liste? keepDays = Anzahl Kalendertage inklusive heute (0 = keine nach Datum).</summary>
    public static bool Keep(DateTime date, bool starred, int keepDays, bool keepStarred, DateTime now)
    {
        if (keepStarred && starred) return true;
        return keepDays > 0 && date.Date > now.Date.AddDays(-keepDays);
    }

    /// <summary>Kurztext für die Rückfrage, z. B. „Bilder der letzten 4 Tage und alle mit Stern bleiben“.</summary>
    public static string Describe(int keepDays, bool keepStarred) =>
        (keepDays, keepStarred) switch
        {
            (<= 0, false) => "Alle Bilder werden aus der Liste entfernt",
            (<= 0, true) => "Nur Bilder mit Stern bleiben",
            (1, false) => "Bilder von heute bleiben",
            (1, true) => "Bilder von heute und alle mit Stern bleiben",
            (_, false) => $"Bilder der letzten {keepDays} Tage bleiben",
            _ => $"Bilder der letzten {keepDays} Tage und alle mit Stern bleiben",
        };
}
