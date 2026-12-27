using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PoseStudio.Swarm;

/// <summary>Vertiefte Anima-Modelle („2.9B“ mit 40, „3.8B“ mit 52 statt 28 Transformer-Blöcken).
/// ControlNets (LLLite) und LoRAs werden in ComfyUI über die Blocknummer zugeordnet und wirken auf diesen Modellen ohne Umbau kaum.
/// Umgebaute Kopien legt tools/anima-remap/Convert-AnimaBlocks.ps1 als „&lt;name&gt;-2.9B“ bzw. „&lt;name&gt;-3.8B“ neben die Originale.
/// Beim Senden tauscht <see cref="Adapt"/> die Namen passend zum Modell aus (und bei 28-Block-Modellen wieder zurück).</summary>
public static class AnimaBlocks
{
    public const int Standard = 28;

    /// <summary>Hinweis unter dem Modell; leer bei 28 Blöcken.</summary>
    public static string Info(int blocks, bool read) => blocks == Standard ? ""
        : $"{blocks} Blöcke ({Suffix(blocks).TrimStart('-')}{(read ? "" : ", aus dem Namen geschätzt")}) – LoRAs und ControlNets werden als Kopie „{Suffix(blocks)}“ gesendet.";

    /// <summary>Namenszusatz der umgebauten Kopien; leer für 28 Blöcke oder unbekannte Größen.</summary>
    public static string Suffix(int blocks) => blocks switch { 40 => "-2.9B", 52 => "-3.8B", _ => "" };

    private static readonly Regex CopySuffix = new(@"-(?:2\.9B|3\.8B)(?=(?:\.safetensors)?$)", RegexOptions.IgnoreCase);
    // „2.9B“, „2_9B“, „29B“, „3.8B“, „38BQwen“ im Dateinamen; kein Kleinbuchstabe direkt dahinter („2.9beta“) und keine Ziffer/Punkt davor
    private static readonly Regex SizeInName = new(@"(?<![\d.])(2[._]?9|3[._]?8)[bB](?![a-z])");

    // Blocknummer in einem Gewichtsnamen: „blocks.12.“, „blocks_12_“ (nicht resblocks/input_blocks, nicht llm_adapter.blocks)
    private static readonly Regex BlockKey = new(@"(?:^|[._])blocks[._](\d+)[._]");

    /// <summary>Blockzahl aus den Gewichtsnamen eines Modells (SwarmUI GetModelHeaders); null = keine Anima-Blöcke erkennbar.</summary>
    public static int? FromKeys(IEnumerable<string> keys)
    {
        int max = -1;
        foreach (var k in keys)
        {
            if (k.Contains("llm_adapter", StringComparison.Ordinal)) continue;
            if (k.Contains("input_blocks", StringComparison.Ordinal) || k.Contains("double_blocks", StringComparison.Ordinal)) return null;   // SDXL/Flux
            var m = BlockKey.Match(k);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > max) max = n;
        }
        return max >= 0 ? max + 1 : null;
    }

    /// <summary>Ist der Name eine umgebaute Kopie (endet auf -2.9B/-3.8B)?</summary>
    public static bool IsCopy(string name) => CopySuffix.IsMatch(name);

    /// <summary>Name ohne Kopie-Zusatz.</summary>
    public static string BaseName(string name) => CopySuffix.Replace(name, "");

    /// <summary>Kopie-Zusätze in einem Prompt entfernen (&lt;lora:name-2.9B:0.8&gt; → &lt;lora:name:0.8&gt;), z. B. beim Übernehmen aus der Historie.</summary>
    public static string StripCopies(string text) =>
        LoraTag.Replace(text, m => m.Groups[1].Value + BaseName(m.Groups[2].Value) + m.Groups[3].Value);

    private static readonly Regex LoraTag = new(@"(<lora:)([^:>]+?)((?::[^>]*)?>)", RegexOptions.IgnoreCase);

    /// <summary>Notlösung, solange die Blockzahl nicht beim Server ausgelesen ist: aus dem Dateinamen schätzen.
    /// Bewusst nur der Dateiname: Titel sind unzuverlässig (z. B. ein 28-Block-Modell mit „2.9B“ im Titel). Unbekannt = 28.</summary>
    public static int Guess(string modelName)
    {
        string file = modelName.Contains('/') ? modelName[(modelName.LastIndexOf('/') + 1)..] : modelName;
        var m = SizeInName.Match(file);
        if (!m.Success) return Standard;
        return m.Groups[1].Value.StartsWith('2') ? 40 : 52;
    }

    internal static string Key(string name) => name.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase) ? name[..^12] : name;

    /// <summary>Blockzahl eines Modells: beim Server aus der Datei gelesen (<paramref name="detected"/>), sonst frühere Einstellung, sonst Schätzung
    /// aus dem Dateinamen. Was in der Datei steht, gilt immer: Eine alte Einstellung darf es nicht überstimmen. Andere Modelle als Anima = 28.</summary>
    public static int Of(SwarmModel? model, IReadOnlyDictionary<string, int>? overrides, Func<SwarmModel, int?>? detected = null)
    {
        if (model == null) return Standard;
        if (detected?.Invoke(model) is { } read) return read;
        if (!MayBeAnima(model)) return Standard;
        if (overrides != null && (overrides.TryGetValue(model.Id, out var b) || overrides.TryGetValue(model.Name, out b)) && b > 0) return b;
        return Guess(model.Name);
    }

    /// <summary>Anima oder ohne Typangabe: Der Server nennt den Typ nicht immer, dann entscheidet der Inhalt der Datei.</summary>
    public static bool MayBeAnima(SwarmModel m) => m.Family == "" || IsAnima(m);

    /// <summary>Gewichtsnamen, wie sie nur Anima-Modelle haben (für Modelle ohne Typangabe).</summary>
    public static bool LooksLikeAnima(IEnumerable<string> keys) => keys.Any(k => k.Contains("adaln_modulation_cross_attn", StringComparison.Ordinal) || k.Contains("llm_adapter.blocks", StringComparison.Ordinal));

    /// <summary>Namen aller LoRAs und ControlNets eines Auftrags (auch aus &lt;lora:…&gt; im Prompt).</summary>
    public static (List<string> Loras, List<string> Nets) Used(JsonObject p)
    {
        var loras = new List<string>();
        if (p["loras"] is JsonArray la) loras.AddRange(la.Select(l => l?.ToString() ?? "")); else if (p["loras"] is { } one) loras.AddRange(one.ToString().Split(',').Select(s => s.Trim()));
        foreach (var key in new[] { "prompt", "negativeprompt" }) if (p[key]?.ToString() is { } text) loras.AddRange(LoraTag.Matches(text).Select(m => m.Groups[2].Value));
        var nets = p.Where(kv => NetKey.IsMatch(kv.Key)).Select(kv => kv.Value?.ToString() ?? "").ToList();
        return (loras.Where(l => l != "").Select(Key).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), nets.Where(n => n != "").Select(Key).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static readonly Regex NetKey = new(@"^controlnet(?:two|three)?model$");

    public static bool IsAnima(SwarmModel m) => m.Family.StartsWith("anima", StringComparison.OrdinalIgnoreCase);

    /// <summary>Modell zu einem Parameterwert („Ordner/Name“ mit oder ohne .safetensors).</summary>
    public static SwarmModel? Find(IEnumerable<SwarmModel> models, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string k = Key(name.Trim());
        return models.FirstOrDefault(m => m.Id.Equals(k, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>LoRA- und ControlNet-Namen in den Parametern an die Blockzahl des Modells anpassen (in place). Liefert die Namen, zu denen die nötige Kopie fehlt.</summary>
    /// <param name="loras">Alle LoRAs des Servers (mit Kopien).</param>
    /// <param name="controlNets">Alle ControlNets des Servers (mit Kopien).</param>
    public static List<string> Adapt(JsonObject p, int blocks, IReadOnlyCollection<SwarmModel> loras, IReadOnlyCollection<SwarmModel> controlNets)
    {
        string suffix = Suffix(blocks);
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        // gewünschter Name für Original-Name n: Kopie, wenn vorhanden; sonst Original (Hinweis, wenn es eine Anima-Datei ist)
        string Map(string name, IReadOnlyCollection<SwarmModel> list)
        {
            string ext = name.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase) ? ".safetensors" : "";
            string baseKey = BaseName(Key(name));
            var original = Find(list, baseKey);
            if (suffix == "")
                return original != null || !IsCopy(name) ? baseKey + ext : name;   // zurück zum Original, falls es existiert
            if (Find(list, baseKey + suffix) != null) return baseKey + suffix + ext;
            missing.Add(baseKey);
            return original != null ? baseKey + ext : name;
        }

        if (loras.Count > 0)
        {
            if (p["loras"] is JsonArray la)
                for (int i = 0; i < la.Count; i++)
                {
                    if (la[i]?.ToString() is { Length: > 0 } n) la[i] = Map(n, loras);
                }
            else if (p["loras"] is JsonValue lv && lv.TryGetValue<string>(out var ls) && ls.Trim() != "")
                p["loras"] = string.Join(",", ls.Split(',').Select(s => Map(s.Trim(), loras)));
            foreach (var key in new[] { "prompt", "negativeprompt" })
                if (p[key] is JsonValue tv && tv.TryGetValue<string>(out var text) && text.Contains("<lora:", StringComparison.OrdinalIgnoreCase))
                    p[key] = LoraTag.Replace(text, m => m.Groups[1].Value + Key(Map(m.Groups[2].Value, loras)) + m.Groups[3].Value);
        }
        if (controlNets.Count > 0)
            foreach (var key in p.Select(kv => kv.Key).Where(k => NetKey.IsMatch(k)).ToList())
                if (p[key]?.ToString() is { Length: > 0 } cn) p[key] = Map(cn, controlNets);
        return missing.ToList();
    }
}
