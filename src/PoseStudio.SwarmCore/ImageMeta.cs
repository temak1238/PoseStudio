using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PoseStudio.Swarm;

/// <summary>Generierungs-Parameter aus fremden Bildern lesen: SwarmUI (<c>sui_image_params</c> in PNG-Text oder JPG/WebP-EXIF)
/// und Automatic1111/Forge (Textblock „parameters“). Ergebnis im SwarmUI-Format (prompt, negativeprompt, model, steps …),
/// null, wenn das Bild nichts mitbringt.</summary>
public static class ImageMeta
{
    private const int ScanLimit = 512 * 1024;   // Metadaten stehen am Dateianfang

    public static JsonObject? Read(byte[] data)
    {
        try
        {
            foreach (var text in Texts(data))
                if (Parse(text) is { } p) return p;
        }
        catch { }
        return null;
    }

    /// <summary>Kurzbeschreibung für den Status („SwarmUI-Daten: Modell …“), leer ohne Daten.</summary>
    public static string Describe(JsonObject? p)
    {
        if (p == null) return "";
        var parts = new List<string>();
        if (p["model"]?.ToString() is { Length: > 0 } m) parts.Add("Modell " + Path.GetFileName(m));
        if (p["prompt"]?.ToString() is { Length: > 0 }) parts.Add("Prompt");
        if (p["loras"] is JsonArray { Count: > 0 } l) parts.Add($"{l.Count} LoRA(s)");
        return parts.Count == 0 ? "" : "aus dem Bild übernommen: " + string.Join(", ", parts);
    }

    private static IEnumerable<string> Texts(byte[] d)
    {
        bool png = d.Length > 8 && d[0] == 0x89 && d[1] == (byte)'P' && d[2] == (byte)'N' && d[3] == (byte)'G';
        if (png)
        {
            foreach (var t in PngTexts(d)) yield return t;
            yield break;
        }
        int n = Math.Min(d.Length, ScanLimit);
        // SwarmUI schreibt den JSON-Text in EXIF (UTF-8 oder UTF-16)
        foreach (var enc in new Encoding[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
            for (int shift = 0; shift < (enc == Encoding.UTF8 ? 1 : 2); shift++)
            {
                string s = enc.GetString(d, shift, n - shift);
                int i = s.IndexOf("{\"sui_image_params\"", StringComparison.Ordinal);
                if (i >= 0 && Balanced(s, i) is { } json) yield return json;
            }
        // A1111: EXIF UserComment „UNICODE\0“ + UTF-16
        var marker = Encoding.ASCII.GetBytes("UNICODE\0");
        int at = IndexOf(d, marker, n);
        if (at >= 0)
        {
            int start = at + marker.Length;
            int end = start;
            while (end + 1 < Math.Min(d.Length, start + 64 * 1024) && !(d[end] == 0 && d[end + 1] == 0)) end += 2;
            if (end > start)
            {
                bool be = d[start] == 0;
                yield return (be ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(d, start, end - start);
            }
        }
    }

    private static IEnumerable<string> PngTexts(byte[] d)
    {
        int pos = 8;
        while (pos + 12 <= d.Length)
        {
            int len = (d[pos] << 24) | (d[pos + 1] << 16) | (d[pos + 2] << 8) | d[pos + 3];
            string type = Encoding.ASCII.GetString(d, pos + 4, 4);
            int data = pos + 8;
            if (len < 0 || data + len > d.Length || type == "IEND") yield break;
            string? text = null;
            if (type is "tEXt" or "zTXt" or "iTXt")
            {
                int z = Array.IndexOf(d, (byte)0, data, len);
                if (z > data)
                {
                    string key = Encoding.Latin1.GetString(d, data, z - data);
                    if (key is "parameters" or "Comment" or "Description")
                    {
                        if (type == "tEXt") text = Encoding.Latin1.GetString(d, z + 1, data + len - z - 1);
                        else if (type == "zTXt") text = Encoding.Latin1.GetString(Inflate(d, z + 2, data + len - z - 2));
                        else
                        {
                            bool compressed = d[z + 1] == 1;
                            int p = z + 3;
                            p = Array.IndexOf(d, (byte)0, p, data + len - p) + 1;   // Sprache
                            p = Array.IndexOf(d, (byte)0, p, data + len - p) + 1;   // übersetztes Schlüsselwort
                            if (p > 0)
                                text = compressed ? Encoding.UTF8.GetString(Inflate(d, p, data + len - p)) : Encoding.UTF8.GetString(d, p, data + len - p);
                        }
                    }
                }
            }
            if (text != null) yield return text;
            pos = data + len + 4;
        }
    }

    private static byte[] Inflate(byte[] d, int off, int len)
    {
        using var z = new ZLibStream(new MemoryStream(d, off, len), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        z.CopyTo(ms);
        return ms.ToArray();
    }

    private static int IndexOf(byte[] d, byte[] what, int limit)
    {
        for (int i = 0; i + what.Length <= limit; i++)
        {
            int k = 0;
            while (k < what.Length && d[i + k] == what[k]) k++;
            if (k == what.Length) return i;
        }
        return -1;
    }

    /// <summary>JSON-Objekt ab <paramref name="start"/> bis zur passenden schließenden Klammer.</summary>
    private static string? Balanced(string s, int start)
    {
        int depth = 0; bool str = false, esc = false;
        for (int i = start; i < s.Length; i++)
        {
            char c = s[i];
            if (str) { if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') str = false; continue; }
            if (c == '"') str = true;
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return s[start..(i + 1)];
        }
        return null;
    }

    /// <summary>Text aus einem Bild auswerten (SwarmUI-JSON oder A1111-Block). Öffentlich für Tests.</summary>
    public static JsonObject? Parse(string text)
    {
        text = text.Trim('\0', ' ', '\r', '\n');
        if (text.StartsWith('{'))
        {
            try
            {
                if (JsonNode.Parse(text) is JsonObject o)
                {
                    var p = o["sui_image_params"] as JsonObject;
                    if (p == null) return null;
                    var r = (JsonObject)p.DeepClone();
                    // Originalprompt mit Wildcards ist für Inpaint egal; nur der tatsächlich benutzte zählt
                    return r;
                }
            }
            catch { }
            return null;
        }
        return ParseA1111(text);
    }

    private static JsonObject? ParseA1111(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        int paramLine = lines.FindLastIndex(l => l.StartsWith("Steps: ", StringComparison.Ordinal));
        if (paramLine < 0) return null;
        int neg = lines.FindIndex(l => l.StartsWith("Negative prompt:", StringComparison.Ordinal));
        int promptEnd = neg >= 0 && neg < paramLine ? neg : paramLine;
        var r = new JsonObject { ["prompt"] = string.Join("\n", lines.Take(promptEnd)).Trim() };
        if (neg >= 0 && neg < paramLine)
            r["negativeprompt"] = string.Join("\n", lines.Skip(neg).Take(paramLine - neg))["Negative prompt:".Length..].Trim();
        string pl = string.Join(", ", lines.Skip(paramLine));
        if (Regex.Match(pl, @"(?:^|, )Steps: (\d+)") is { Success: true } st) r["steps"] = int.Parse(st.Groups[1].Value, CultureInfo.InvariantCulture);
        if (Regex.Match(pl, @"(?:^|, )CFG scale: ([\d.]+)") is { Success: true } cf && double.TryParse(cf.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var cfg))
            r["cfgscale"] = cfg;
        return r;
    }
}
