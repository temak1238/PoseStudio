using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PoseStudio.Swarm;

/// <summary>Lesbare Angaben zu einem Ergebnis aus den gesendeten Parametern (oder den SwarmUI-Daten im Bild):
/// Modell, LoRAs, Prompts (Haupt-Prompt und je Refiner-Bereich getrennt), Einstellungen. Für den Knopf „Details“.</summary>
public static class ResultDetails
{
    /// <summary>Eine Zeile: Überschrift, Wert; <c>Long</c> = mehrzeiliger Text (Prompts), bekommt einen Kopieren-Knopf.</summary>
    public sealed record Row(string Label, string Value, bool Long = false);

    private static readonly Regex Segment = new(@"<segment:([^>]*)>", RegexOptions.IgnoreCase);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static List<Row> Rows(JsonObject? p, long seed = -1)
    {
        var rows = new List<Row>();
        if (p == null) return rows;
        string S(string k) => p[k] is JsonValue v ? v.ToString().Trim() : "";

        if (S("model") is { Length: > 0 } model) rows.Add(new("Modell", model));
        rows.AddRange(Loras(p));

        var (main, segments) = SplitPrompt(S("prompt"));
        if (main != "") rows.Add(new("Prompt", main, true));
        if (S("negativeprompt") is { Length: > 0 } neg) rows.Add(new("Negativ-Prompt", neg, true));
        foreach (var (target, text) in segments)
            rows.Add(new("Refiner " + TargetName(target), text == "" ? "(Prompt wie das Bild)" : text, true));

        long sd = seed >= 0 ? seed : long.TryParse(S("seed"), NumberStyles.Integer, Inv, out var s2) ? s2 : -1;
        if (sd >= 0) rows.Add(new("Seed", sd.ToString(Inv)));
        if (S("width") is { Length: > 0 } w && S("height") is { Length: > 0 } h) rows.Add(new("Größe", $"{w} × {h}"));
        var gen = Join(("Schritte", S("steps")), ("CFG", S("cfgscale")), ("Sampler", S("sampler")), ("Scheduler", S("scheduler")));
        if (gen != "") rows.Add(new("Einstellungen", gen));
        if (S("vae") is { Length: > 0 } vae) rows.Add(new("VAE", vae));
        if (S(SwarmSettings.EncoderKey) is { Length: > 0 } encoder) rows.Add(new("Text-Encoder", encoder));

        if (p.ContainsKey("initimage"))
        {
            string init = "mitgeschickt" + (S("initimagecreativity") is { Length: > 0 } c ? ", Kreativität " + c : "");
            if (p.ContainsKey("maskimage")) init += ", mit Maske (Bearbeiten)";
            rows.Add(new("Init-Bild", init));
        }
        if (S("controlnetmodel") is { Length: > 0 } cn)
            rows.Add(new("ControlNet", cn + Prefix(", ", Join(("Preprocessor", S("controlnetpreprocessor")), ("Stärke", S("controlnetstrength")),
                ("Start", S("controlnetstart")), ("Ende", S("controlnetend"))))));
        if (p.ContainsKey("refinerupscale") || p.ContainsKey("refinercontrolpercentage") || p.ContainsKey("refinermodel"))
            rows.Add(new("Nachbessern", Join(("Modell", S("refinermodel")), ("Anteil", S("refinercontrolpercentage")), ("Hochskalieren", S("refinerupscale")),
                ("Methode", S("refinerupscalemethod")), ("Schritte", S("refinersteps")), ("CFG", S("refinercfgscale")),
                ("Kacheln", S("refinerdotiling") == "true" ? "ja" : ""))));
        return rows;
    }

    /// <summary>LoRAs mit Gewicht; LoRAs mit Bereich (nur in einem Refiner) sind gekennzeichnet.</summary>
    private static IEnumerable<Row> Loras(JsonObject p)
    {
        if (p["loras"] is not JsonArray la || la.Count == 0) yield break;
        var wa = p["loraweights"] as JsonArray;
        var conf = p["lorasectionconfinement"] as JsonArray;
        var lines = new List<string>();
        for (int i = 0; i < la.Count; i++)
        {
            string name = la[i]?.ToString() ?? "";
            if (name == "") continue;
            string w = wa != null && i < wa.Count ? wa[i]?.ToString() ?? "1" : "1";
            string c = conf != null && i < conf.Count ? conf[i]?.ToString() ?? "" : "";
            bool scoped = c != "" && c != "0" && c != "-1";
            lines.Add($"{name}  ({w})" + (scoped ? "  – nur im Refiner" : ""));
        }
        if (lines.Count > 0) yield return new Row(lines.Count == 1 ? "LoRA" : $"LoRAs ({lines.Count})", string.Join("\n", lines), lines.Count > 1);
    }

    /// <summary>Prompt in Haupt-Prompt und Refiner-Bereiche (<c>&lt;segment:…&gt;</c> + Text bis zum nächsten) zerlegen.</summary>
    public static (string Main, List<(string Target, string Text)> Segments) SplitPrompt(string prompt)
    {
        var segs = new List<(string, string)>();
        var ms = Segment.Matches(prompt);
        if (ms.Count == 0) return (prompt.Trim(), segs);
        string main = prompt[..ms[0].Index].Trim().TrimEnd(',').Trim();
        for (int i = 0; i < ms.Count; i++)
        {
            int start = ms[i].Index + ms[i].Length;
            int end = i + 1 < ms.Count ? ms[i + 1].Index : prompt.Length;
            string target = ms[i].Groups[1].Value.Split(',')[0].Trim();
            segs.Add((target, prompt[start..end].Trim().Trim(',').Trim()));
        }
        return (main, segs);
    }

    /// <summary>Lesbarer Name eines Refiner-Ziels: „yolo-face_yolov8m.pt-2“ → „Gesicht (Figur 2)“, Textziel „hand“ → „„hand““.</summary>
    public static string TargetName(string target)
    {
        var m = Regex.Match(target, @"^yolo-(.+?)(?:\.pt)?(?:-(\d+))?$", RegexOptions.IgnoreCase);
        if (!m.Success) return "„" + target + "“";
        string model = m.Groups[1].Value.ToLowerInvariant();
        string kind = model.StartsWith("face") ? "Gesicht" : model.StartsWith("hand") ? "Hände" : model.StartsWith("person") ? "Person"
                    : model.StartsWith("eye") ? "Augen" : model.StartsWith("foot") || model.StartsWith("feet") ? "Füße" : m.Groups[1].Value;
        return kind + (m.Groups[2].Success ? $" (Figur {m.Groups[2].Value})" : "");
    }

    /// <summary>Alles als Text (für „Alles kopieren“).</summary>
    public static string AsText(IEnumerable<Row> rows)
    {
        var sb = new StringBuilder();
        foreach (var r in rows)
            sb.AppendLine(r.Long || r.Value.Contains('\n') ? $"{r.Label}:\n{r.Value}\n" : $"{r.Label}: {r.Value}");
        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    private static string Join(params (string Name, string Value)[] parts) =>
        string.Join(", ", parts.Where(x => x.Value != "" && x.Value != "0").Select(x => $"{x.Name} {x.Value}"));
    private static string Prefix(string pre, string s) => s == "" ? "" : pre + s;
}
