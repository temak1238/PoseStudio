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
        /// <summary>Bild wurde erweitert (Outpaint): Beschriftung des Formats, sonst null.</summary>
        public string? Extend { get; set; }
        /// <summary>Bild eingefügt (weiche Maske): Beschriftung, sonst null.</summary>
        public string? Pasted { get; set; }
    }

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

    private static readonly string[] DropPrefixes = { "initimage", "maskimage", "controlnet", "refiner", "maskshrinkgrow", "maskblur", "maskgrow" };

    /// <summary>Parameter für SwarmUI. <paramref name="baseParams"/> sind die Parameter, mit denen das Bild entstand (Modell, LoRAs,
    /// Sampler …); ohne sie die aktuellen Einstellungen. Bild und Maske als data-URL in Originalgröße.</summary>
    public static JsonObject Build(JsonObject baseParams, string imageDataUrl, string maskDataUrl, int width, int height,
                                   (int X, int Y, int W, int H) maskBox, Options o)
    {
        var p = (JsonObject)baseParams.DeepClone();
        foreach (var key in p.Select(kv => kv.Key).Where(k => DropPrefixes.Any(k.StartsWith)).ToList()) p.Remove(key);
        string basePrompt = StripSegments(p["prompt"]?.ToString() ?? "");
        if (o.FamilyVae != null) basePrompt = StripLoraTags(basePrompt);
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
        p["maskblur"] = Math.Clamp(o.Blur, 0, 64);
        p["maskshrinkgrow"] = ContextGrow(maskBox.W, maskBox.H, o.Context);
        if (o.Steps > 0) p["steps"] = o.Steps;
        if (o.Cfg > 0) p["cfgscale"] = o.Cfg;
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
        }
        return p;
    }

    /// <summary>Sind das Parameter eines Inpaint-Auftrags (mit Maske)?</summary>
    public static bool IsInpaint(JsonObject p) => p.ContainsKey("maskimage");

    private static readonly string[] FromImage = { "prompt", "negativeprompt", "model", "loras", "loraweights", "lorasectionconfinement", "steps", "cfgscale", "sampler", "scheduler", "vae" };

    /// <summary>Grundlage für ein fremdes Bild: die aktuellen Einstellungen (<paramref name="profile"/>), aber ohne deren Prompt –
    /// der gehört zu einem anderen Bild. Was die Metadaten des Bildes (<see cref="ImageMeta"/>) hergeben, ersetzt die Einstellungen;
    /// bringt das Bild ein Modell mit, fallen die LoRAs der Einstellungen weg.</summary>
    public static JsonObject ForeignBase(JsonObject profile, JsonObject? imageParams)
    {
        var p = (JsonObject)profile.DeepClone();
        p["prompt"] = "";
        if (imageParams == null) return p;
        if (imageParams.ContainsKey("model"))
            foreach (var key in p.Select(kv => kv.Key).Where(k => k.StartsWith("lora")).ToList()) p.Remove(key);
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
    public static string Caption(Options o)
    {
        var de = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        if (o.Pasted != null) return $"Eingefügt ({o.Pasted}){(o.Prompt.Trim() != "" ? $" „{Short(o.Prompt.Trim())}“" : "")}, Stärke {o.Strength.ToString("0.##", de)}";
        if (o.Extend != null) return $"Erweitert ({o.Extend}){(o.Prompt.Trim() != "" ? $" „{Short(o.Prompt.Trim())}“" : "")}";
        return $"Inpaint{(o.Prompt.Trim() != "" ? $" „{Short(o.Prompt.Trim())}“" : "")}, Stärke {o.Strength.ToString("0.##", de)}, Umgebung {o.Context.ToString("0.#", de)}×";
    }

    private static string Short(string s) => s.Length <= 40 ? s : s[..40] + "…";
}
