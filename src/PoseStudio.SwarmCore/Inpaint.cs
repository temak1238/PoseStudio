using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PoseStudio.Swarm;

/// <summary>Inpaint: Bereiche eines fertigen Bildes neu zeichnen lassen. SwarmUI schneidet den Bereich mit Umgebung selbst
/// aus (<c>maskshrinkgrow</c>), rechnet ihn in der Auflösung des Modells und setzt ihn in Originalgröße zurück.
/// Gemeinsam für das Windows-Programm und die Tablet-App.</summary>
public static class Inpaint
{
    /// <summary>Einstellungen eines Inpaint-Auftrags.</summary>
    public sealed class Options
    {
        /// <summary>Was im gemalten Bereich entstehen soll (leer: Prompt des Bildes).</summary>
        public string Prompt { get; set; } = "";
        /// <summary>Prompt des Bildes (Stil, Charakter) vor den eigenen setzen.</summary>
        public bool PrependImagePrompt { get; set; } = true;
        /// <summary>0,4–0,6 korrigiert, 0,8–1 zeichnet neu (initimagecreativity).</summary>
        public double Strength { get; set; } = 0.75;
        /// <summary>So viel größer als die Maske sieht das Modell den Ausschnitt (1 = nur die Maske).</summary>
        public double Context { get; set; } = 2.0;
        /// <summary>Weichheit des Übergangs in Pixeln (maskblur).</summary>
        public int Blur { get; set; } = 8;
        public int Count { get; set; } = 1;
        public long Seed { get; set; } = -1;
        /// <summary>0 = wie beim Bild.</summary>
        public int Steps { get; set; }
        public double Cfg { get; set; }
        /// <summary>Anderes Modell als beim Bild ("" = wie das Bild).</summary>
        public string Model { get; set; } = "";
        /// <summary>Nur bei einem Modell aus einer anderen Familie: deren VAE ("None" = im Modell enthalten). LoRAs des Bildes
        /// passen dann nicht mehr und fallen weg. null = Familie gleich, nichts tauschen.</summary>
        public string? FamilyVae { get; set; }
        /// <summary>Dazu der Text-Encoder dieser Familie ("" = Standard).</summary>
        public string FamilyEncoder { get; set; } = "";
        /// <summary>Bild wurde erweitert (Outpaint): Beschriftung des Formats, sonst null.</summary>
        public string? Extend { get; set; }
        /// <summary>Beim Erweitern keine zusätzlichen Personen im neuen Rand (Begriffe in den Negativ-Prompt).</summary>
        public bool NoExtraPeople { get; set; } = true;
        /// <summary>Bild eingefügt (weiche Maske): Beschriftung, sonst null.</summary>
        public string? Pasted { get; set; }
        /// <summary>Ausschnitt nicht auf Modellgröße verkleinern, sondern in seiner echten Größe rechnen (bis <see cref="MaxTarget"/>).</summary>
        public bool Fine { get; set; }
        /// <summary>Bild vorher mit einem Upscale-Modell vergrößern (1 = nein); neu gezeichnet wird nur die Maske, dann immer „fein“.</summary>
        public double Scale { get; set; } = 1;
    }

    /// <summary>Auswahl „Auflösung“ im Bearbeiter.</summary>
    public static readonly (string Label, bool Fine, double Scale)[] Resolutions = { ("Normal", false, 1), ("Fein", true, 1), ("Bild 1,5×", true, 1.5), ("Bild 2×", true, 2) };

    /// <summary>Größe, in der Modelle den Ausschnitt ohne Vorgabe rechnen (lange × kurze Seite im Mittel).</summary>
    private const int ModelSide = 1024;
    /// <summary>Höchste Rechengröße des Ausschnitts: darüber neigen Modelle zu Doppelungen, und 12 GB Grafikspeicher werden knapp.</summary>
    public const int MaxTarget = 1536;
    /// <summary>Längste Seite eines vergrößerten Bildes.</summary>
    public const int MaxSide = 4096;
    /// <summary>Eigene Angaben für <see cref="SwarmClient.GenerateAsync"/>; gehen nicht an SwarmUI.</summary>
    public const string UpscaleKey = "posestudio_upscale", UpscaleModelKey = "posestudio_upscalemodel";

    /// <summary>Warum das Bild nicht so weit vergrößert werden kann, sonst null.</summary>
    public static string? ScaleProblem(int width, int height, double scale) =>
        scale > 1 && Math.Max(width, height) * scale > MaxSide
            ? $"Das Bild würde {Math.Round(width * scale)}×{Math.Round(height * scale)} px groß – höchstens {MaxSide} px sind möglich. „Fein“ rechnet die Markierung in der vorhandenen Größe." : null;

    /// <summary>Rechengröße für den Ausschnitt um die Maske (Vielfache von 64, gleiches Seitenverhältnis), so nah wie möglich an 1:1.
    /// Null, wenn der Ausschnitt nicht größer als die Modellgröße ist – dann vergrößert SwarmUI ihn ohnehin.</summary>
    public static (int W, int H)? TargetResolution((int X, int Y, int W, int H) box, int width, int height, int grow)
    {
        double w = Math.Min(width, box.X + box.W + grow) - Math.Max(0, box.X - grow);
        double h = Math.Min(height, box.Y + box.H + grow) - Math.Max(0, box.Y - grow);
        double side = Math.Sqrt(w * h);
        if (side <= ModelSide * 1.05) return null;
        double f = Math.Min(1, MaxTarget / side);
        int R(double v) => Math.Max(64, (int)Math.Round(v * f / 64) * 64);
        return (R(w), R(h));
    }

    /// <summary>Hinweis, wenn „Fein“ bei dieser Maske nichts ändert, sonst leer.</summary>
    public static string FineNote(JsonObject p, Options o) =>
        o.Fine && o.Scale <= 1 && !p.ContainsKey("segmenttargetresolution")
            ? " „Fein“ ändert hier nichts: Die Stelle ist klein und wird ohnehin vergrößert gerechnet. Mehr Details bringt „Bild 1,5×“ oder „2×“." : "";

    /// <summary>Höchster Wert, den SwarmUI für <c>maskshrinkgrow</c> annimmt.</summary>
    public const int MaxGrow = 512;

    /// <summary>Rand um die Maske in Pixeln, damit der Ausschnitt etwa <paramref name="context"/>-mal so groß ist wie die Maske.</summary>
    public static int ContextGrow(int boxWidth, int boxHeight, double context)
    {
        double side = Math.Max(boxWidth, boxHeight);
        return Math.Clamp((int)Math.Round(side * Math.Max(0, context - 1) / 2), 16, MaxGrow);
    }

    /// <summary>Begrenzungsrechteck der gemalten Maske (Graustufen, ein Byte je Pixel, &gt; 8 = gemalt). Null, wenn nichts gemalt ist.</summary>
    public static (int X, int Y, int W, int H)? MaskBox(byte[] gray, int width, int height)
    {
        int x0 = width, y0 = height, x1 = -1, y1 = -1;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
                if (gray[row + x] > 8)
                {
                    if (x < x0) x0 = x; if (x > x1) x1 = x;
                    if (y < y0) y0 = y; if (y > y1) y1 = y;
                }
        }
        return x1 < 0 ? null : (x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    private static readonly string[] DropPrefixes = { "initimage", "maskimage", "controlnet", "refiner", "maskshrinkgrow", "maskblur", "maskgrow", "segmenttargetresolution", "segmentmodel", "posestudio" };

    /// <summary>Parameter für SwarmUI. <paramref name="baseParams"/> sind die Parameter, mit denen das Bild entstand (Modell, LoRAs,
    /// Sampler …); ohne sie die aktuellen Einstellungen. Bild und Maske als data-URL in Originalgröße.</summary>
    public static JsonObject Build(JsonObject baseParams, string imageDataUrl, string maskDataUrl, int width, int height,
                                   (int X, int Y, int W, int H) maskBox, Options o)
    {
        if (ScaleProblem(width, height, o.Scale) is { } tooBig) throw new InvalidOperationException(tooBig);
        var p = (JsonObject)baseParams.DeepClone();
        string upscaler = p["refinerupscalemethod"]?.ToString() ?? "";
        double k = Math.Max(1, o.Scale);
        if (k > 1)
        {
            int S(double v) => (int)Math.Round(v * k);
            width = S(width); height = S(height);
            maskBox = (S(maskBox.X), S(maskBox.Y), S(maskBox.W), S(maskBox.H));
        }
        foreach (var key in p.Select(kv => kv.Key).Where(k => DropPrefixes.Any(k.StartsWith)).ToList()) p.Remove(key);
        string basePrompt = StripSegments(p["prompt"]?.ToString() ?? "");
        if (o.FamilyVae != null) basePrompt = StripLoraTags(basePrompt);
        if (o.Extend != null && o.NoExtraPeople) basePrompt = SceneOnly(basePrompt);
        string own = o.Prompt.Trim();
        p["prompt"] = own == "" ? basePrompt : o.PrependImagePrompt && basePrompt != "" ? basePrompt.TrimEnd(' ', ',') + ", " + own : own;
        p["images"] = Math.Clamp(o.Count, 1, 16);
        p["seed"] = o.Seed;
        p["width"] = width;
        p["height"] = height;
        p["aspectratio"] = "Custom";
        p.Remove("sidelength");
        p["initimage"] = imageDataUrl;
        p["maskimage"] = maskDataUrl;
        p["initimagecreativity"] = Math.Clamp(o.Strength, 0.05, 1);
        p["maskblur"] = Math.Clamp((int)Math.Round(o.Blur * k), 0, 64);
        int grow = ContextGrow(maskBox.W, maskBox.H, o.Context);
        p["maskshrinkgrow"] = grow;
        if ((o.Fine || k > 1) && TargetResolution(maskBox, width, height, grow) is { } t) p["segmenttargetresolution"] = $"{t.W}x{t.H}";
        if (k > 1)
        {
            // Bild bleibt hier in Originalgröße; vergrößert wird erst beim Senden (die Maske skaliert SwarmUI selbst mit)
            p[UpscaleKey] = k;
            if (upscaler.StartsWith("model-", StringComparison.OrdinalIgnoreCase)) p[UpscaleModelKey] = upscaler[6..];
        }
        if (o.Steps > 0) p["steps"] = o.Steps;
        if (o.Cfg > 0) p["cfgscale"] = o.Cfg;
        if (o.Extend != null && o.NoExtraPeople)
            p["negativeprompt"] = AddNoExtraPeople(p["negativeprompt"]?.ToString() ?? "", p["prompt"]?.ToString() ?? "");
        if (o.Extend != null || o.Pasted != null)
        {
            // Verlauf der Maske beim Zurücksetzen ins Bild behalten (sonst harte Kante an der 50-%-Schwelle)
            p["maskbehavior"] = "Differential";
            p["maskcompositeunthresholded"] = true;
        }
        if (o.Model.Trim() != "") p["model"] = o.Model.Trim();
        if (o.FamilyVae != null)
        {
            foreach (var key in p.Select(kv => kv.Key).Where(k => k.StartsWith("lora")).ToList()) p.Remove(key);
            if (o.FamilyVae.Trim() is var vae && vae != "" && !vae.Equals("Automatic", StringComparison.OrdinalIgnoreCase)) p["vae"] = vae; else p.Remove("vae");
            if (o.FamilyEncoder != "") p[SwarmSettings.EncoderKey] = o.FamilyEncoder; else p.Remove(SwarmSettings.EncoderKey);
        }
        return p;
    }

    private static readonly Regex PersonTag = new(
        @"\b(\d\+?(girl|boy|other)s?|girls?|boys?|solo|women|woman|man|men|female|male|person|people|humans?|character|hair|bangs|ahoge|ponytail|twintails|braids?|eyes?|eyelashes|pupils|face|lips|mouth|teeth|tongue|smile|smiling|blush|expression|looking|breasts?|cleavage|nipples|navel|collarbone|shoulders?|arms?|hands?|fingers?|legs?|thighs?|feet|foot|toes|knees?|hips?|waist|ass|skin|body|nude|naked|dress|skirt|shirt|blouse|pants|shorts|jeans|hoodie|jacket|coat|sweater|uniform|outfit|clothes|clothing|bikini|swimsuit|lingerie|underwear|panties|bra|stockings|thighhighs|pantyhose|socks|shoes|boots|heels|gloves|hat|headwear|jewelry|necklace|earrings|ribbon|bow|standing|sitting|kneeling|lying|walking|running|pose|posing|holding|wearing|cowboy shot|full body|upper body|portrait|close-?up|from (above|below|behind|side))\b",
        RegexOptions.IgnoreCase);

    /// <summary>Prompt nur mit Szene und Stil (für den neuen Rand beim Erweitern): Teile über Personen (Figur, Kleidung, Pose …) sowie
    /// Charakter- und Serien-Tags fallen weg, „scenery, no humans“ kommt dazu. &lt;lora:…&gt; bleiben.</summary>
    public static string SceneOnly(string prompt, BooruTags? tags = null)
    {
        tags ??= BooruTags.Default;
        var keep = new List<string>();
        foreach (var raw in prompt.Replace("\r", " ").Replace("\n", ",").Split(','))
        {
            string t = raw.Trim();
            if (t == "") continue;
            if (t.StartsWith("<lora:", StringComparison.OrdinalIgnoreCase)) { keep.Add(t); continue; }
            string core = Regex.Replace(t, @"^\(+|[:\d.\s]*\)+$", "").Trim();   // Gewichtung (tag:1.2) abstreifen
            if (PersonTag.IsMatch(core)) continue;
            if (tags?.Find(core) is { Category: BooruTag.Character or BooruTag.Copyright }) continue;
            keep.Add(t);
        }
        foreach (var add in new[] { "scenery", "no humans" })
            if (!keep.Any(k => k.Equals(add, StringComparison.OrdinalIgnoreCase))) keep.Add(add);
        return string.Join(", ", keep);
    }

    /// <summary>Negativ-Begriffe gegen eine zweite Figur im erweiterten Rand. Bei einer einzelnen Figur im Prompt (1girl/1boy/solo)
    /// auch die Mehrzahl-Tags; steht schon eine Mehrzahl im Prompt (2girls …), bleiben die weg.</summary>
    public static string AddNoExtraPeople(string negative, string prompt)
    {
        var tags = new List<string> { "extra person", "duplicate", "clone", "crowd" };
        bool single = Regex.IsMatch(prompt, @"\b(1girl|1boy|1other|solo)\b", RegexOptions.IgnoreCase);
        bool several = Regex.IsMatch(prompt, @"\b([2-9]\+?(girls|boys|others)|multiple (girls|boys|people))\b", RegexOptions.IgnoreCase);
        if (single && !several) tags.InsertRange(0, new[] { "multiple girls", "multiple boys", "2girls", "2boys" });
        var have = negative.Split(',').Select(t => t.Trim().ToLowerInvariant()).ToHashSet();
        var add = tags.Where(t => !have.Contains(t)).ToList();
        if (add.Count == 0) return negative;
        string n = negative.TrimEnd().TrimEnd(',');
        return (n == "" ? "" : n + ", ") + string.Join(", ", add);
    }

    /// <summary>Sind das Parameter eines Inpaint-Auftrags (mit Maske)?</summary>
    public static bool IsInpaint(JsonObject p) => p.ContainsKey("maskimage");

    private static readonly string[] FromImage = { "prompt", "negativeprompt", "model", "loras", "loraweights", "lorasectionconfinement", "steps", "cfgscale", "sampler", "scheduler", "vae", SwarmSettings.EncoderKey };

    /// <summary>Grundlage für ein fremdes Bild: die aktuellen Einstellungen (<paramref name="profile"/>), aber ohne deren Prompt –
    /// der gehört zu einem anderen Bild. Was die Metadaten des Bildes (<see cref="ImageMeta"/>) hergeben, ersetzt die Einstellungen;
    /// bringt das Bild ein Modell mit, fallen die LoRAs der Einstellungen weg.</summary>
    public static JsonObject ForeignBase(JsonObject profile, JsonObject? imageParams)
    {
        var p = (JsonObject)profile.DeepClone();
        p["prompt"] = "";
        if (imageParams == null) return p;
        if (imageParams.ContainsKey("model"))
            foreach (var key in p.Select(kv => kv.Key).Where(k => k.StartsWith("lora") || k == SwarmSettings.EncoderKey).ToList()) p.Remove(key);
        foreach (var key in FromImage)
            if (imageParams[key] is { } v) p[key] = v.DeepClone();
        return p;
    }

    /// <summary>&lt;lora:…&gt;-Angaben aus dem Prompt entfernen (beim Wechsel in eine andere Modellfamilie).</summary>
    public static string StripLoraTags(string prompt)
    {
        string s = Regex.Replace(prompt, @"<lora:[^>]*>", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"[ \t]+", " ");
        s = Regex.Replace(s, @"\s*,(\s*,)*\s*", ", ");
        return s.Trim(' ', ',');
    }

    /// <summary>Refiner-Blöcke &lt;segment:…&gt; aus dem Prompt entfernen (gelten beim Inpaint nicht).</summary>
    public static string StripSegments(string prompt)
    {
        int i = prompt.IndexOf("<segment:", StringComparison.OrdinalIgnoreCase);
        string s = i >= 0 ? prompt[..i] : prompt;
        return Regex.Replace(s, @"\s+$", "");
    }

    /// <summary>Kurztext für die Bildunterschrift.</summary>
    public static string Caption(Options o) => CaptionBase(o) + (o.Scale > 1 ? $", Bild {o.Scale.ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))}×" : o.Fine ? ", fein" : "");

    private static string CaptionBase(Options o)
    {
        var de = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        if (o.Pasted != null) return $"Eingefügt ({o.Pasted}){(o.Prompt.Trim() != "" ? $" „{Short(o.Prompt.Trim())}“" : "")}, Stärke {o.Strength.ToString("0.##", de)}";
        if (o.Extend != null) return $"Erweitert ({o.Extend}){(o.Prompt.Trim() != "" ? $" „{Short(o.Prompt.Trim())}“" : "")}";
        return $"Inpaint{(o.Prompt.Trim() != "" ? $" „{Short(o.Prompt.Trim())}“" : "")}, Stärke {o.Strength.ToString("0.##", de)}, Umgebung {o.Context.ToString("0.#", de)}×";
    }

    private static string Short(string s) => s.Length <= 40 ? s : s[..40] + "…";
}
