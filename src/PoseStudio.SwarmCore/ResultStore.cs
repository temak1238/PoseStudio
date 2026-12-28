using System.Text.Json.Nodes;

namespace PoseStudio.Swarm;

/// <summary>Gespeichertes Ergebnis: Bilddatei plus Beschriftung, Seed und gesendete Parameter (für „Nachbessern“).</summary>
public sealed record StoredResult(string Path, string Caption, long Seed, JsonObject? Sent, string? ServerPath = null, bool Starred = false);

/// <summary>Ergebnisliste dauerhaft ablegen: je Bild eine Begleitdatei &lt;bild&gt;.json. Die Liste entsteht aus dem Ordnerinhalt.
/// Gleiches Format in Pose Studio und der Tablet-App.</summary>
public static class ResultStore
{
    /// <param name="serverPath">Pfad des Bildes in SwarmUI (für den Stern).</param>
    public static void Save(string imagePath, string caption, long seed, JsonObject? sent, string? serverPath = null, bool starred = false)
    {
        try
        {
            var o = new JsonObject { ["caption"] = caption, ["seed"] = seed, ["sent"] = sent?.DeepClone(), ["server"] = serverPath, ["starred"] = starred };
            File.WriteAllText(imagePath + ".json", o.ToJsonString());
        }
        catch { /* Bild bleibt trotzdem in der Liste dieser Sitzung */ }
    }

    /// <summary>Nur die kleinen Angaben einer Begleitdatei lesen – „sent“ (mit eingebetteten Bildern oft Megabytes) wird übersprungen.</summary>
    public static (string? Caption, long Seed, string? Server, bool Starred) ReadMeta(byte[] json)
    {
        string? caption = null, server = null; long seed = -1; bool starred = false;
        var r = new System.Text.Json.Utf8JsonReader(json);
        if (!r.Read() || r.TokenType != System.Text.Json.JsonTokenType.StartObject) return (null, -1, null, false);
        while (r.Read() && r.TokenType == System.Text.Json.JsonTokenType.PropertyName)
        {
            string name = r.GetString() ?? "";
            if (!r.Read()) break;
            switch (name)
            {
                case "caption" when r.TokenType == System.Text.Json.JsonTokenType.String: caption = r.GetString(); break;
                case "server" when r.TokenType == System.Text.Json.JsonTokenType.String: server = r.GetString(); break;
                case "seed" when r.TokenType == System.Text.Json.JsonTokenType.Number: seed = r.TryGetInt64(out var sd) ? sd : -1; break;
                case "seed" when r.TokenType == System.Text.Json.JsonTokenType.String: seed = long.TryParse(r.GetString(), out var sd2) ? sd2 : -1; break;
                case "starred": starred = r.TokenType == System.Text.Json.JsonTokenType.True || (r.TokenType == System.Text.Json.JsonTokenType.String && r.GetString() == "true"); break;
                default: r.Skip(); break;
            }
        }
        return (caption, seed, server, starred);
    }

    /// <summary>„sent“ einer Begleitdatei bei Bedarf lesen (z. B. fürs Nachbessern).</summary>
    public static JsonObject? ReadSent(string imagePath)
    {
        try
        {
            if (File.Exists(imagePath + ".json") && JsonNode.Parse(File.ReadAllText(imagePath + ".json")) is JsonObject o && o["sent"] is JsonObject s)
                return (JsonObject)s.DeepClone();
        }
        catch { }
        return null;
    }

    /// <summary>Tatsächlichen Seed aus den Metadaten einer Generierung lesen.</summary>
    public static long? SeedFrom(string? metadata)
    {
        try
        {
            if (metadata != null && JsonNode.Parse(metadata) is JsonObject m && m["sui_image_params"]?["seed"] is JsonNode s
                && long.TryParse(s.ToString(), out var seed)) return seed;
        }
        catch { }
        return null;
    }

    /// <summary>Dateiendung eines Ergebnisses nach seinem Pfad auf dem Server.</summary>
    public static string ExtensionOf(string serverPath)
    {
        string path = serverPath.Split('?')[0];
        foreach (var ext in new[] { ".jpg", ".webp", ".mp4", ".webm", ".gif", ".mov" })
            if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return ext;
        return ".png";
    }

    public static readonly string[] VideoExtensions = { ".mp4", ".webm", ".gif", ".mov" };

    /// <summary>Ist das Ergebnis ein Video (nach der Dateiendung)?</summary>
    public static bool IsVideo(string? path) => path != null && VideoExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>Standbild zu einem Video (erstes Bild bzw. Startbild) für die Kachel: &lt;video&gt;.poster (JPG/PNG-Daten).</summary>
    public static string PosterOf(string videoPath) => videoPath + ".poster";
}
