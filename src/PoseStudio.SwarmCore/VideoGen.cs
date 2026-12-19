using System.Text.Json.Nodes;

namespace PoseStudio.Swarm;

/// <summary>Eigenschaften einer Videomodell-Familie in SwarmUI (Werte aus der SwarmUI-Doku „Video Model Support“ und eigenen Probeläufen).</summary>
/// <param name="Fps">Bilder pro Sekunde, für die das Modell trainiert ist.</param>
/// <param name="FrameBase">Bildzahl = FrameBase + n · FrameStep (Latent-Raster des Modells).</param>
/// <param name="MaxSeconds">Längster sinnvoller Clip.</param>
/// <param name="Steps">Schritte ohne Turbo-LoRA.</param>
/// <param name="Cfg">CFG ohne Turbo-LoRA.</param>
/// <param name="Audio">Erzeugt Ton mit (Ton gehört dann in den Prompt).</param>
/// <param name="Align">Breite/Höhe auf Vielfache davon.</param>
public sealed record VideoFamily(string Key, string Label, int Fps, int FrameBase, int FrameStep, int MaxSeconds, int Steps, double Cfg, bool Audio, int Align = 32)
{
    /// <summary>Gültige Bildzahl für eine Länge in Sekunden (aufgerundet aufs Raster, mindestens ein Schritt).</summary>
    public int FramesFor(double seconds)
    {
        int want = (int)Math.Ceiling(Math.Clamp(seconds, 0.5, MaxSeconds) * Fps);
        int n = Math.Max(1, (int)Math.Ceiling((want - FrameBase) / (double)FrameStep));
        return FrameBase + n * FrameStep;
    }

    public double SecondsOf(int frames) => frames / (double)Fps;
}

/// <summary>Erkennung von Videomodellen und passenden Turbo-LoRAs.</summary>
public static class VideoModels
{
    public static readonly VideoFamily MiniMaxH3 = new("minimax-h3", "MiniMax H3", 24, 5, 17, 15, 20, 1.0, true);
    public static readonly VideoFamily Wan22Small = new("wan-22-5b", "Wan 2.2 5B", 24, 1, 4, 10, 20, 3.5, false);
    public static readonly VideoFamily Wan = new("wan", "Wan", 16, 1, 4, 10, 20, 3.5, false, 16);
    public static readonly VideoFamily Ltx = new("ltx", "LTX-Video", 24, 1, 8, 10, 20, 3.0, false);
    public static readonly VideoFamily Other = new("", "Video", 24, 1, 4, 10, 20, 5.0, false);

    /// <summary>Familie eines Modells nach der SwarmUI-Architektur; null = kein Videomodell.</summary>
    public static VideoFamily? FamilyOf(string? architecture)
    {
        string a = (architecture ?? "").ToLowerInvariant();
        if (a.Contains("/lora") || a.Contains("/controlnet")) return null;
        if (a.StartsWith("minimax-h3")) return a.Contains("image") ? null : MiniMaxH3;
        if (a.StartsWith("wan-2_2-ti2v")) return Wan22Small;
        if (a.StartsWith("wan-")) return Wan;
        if (a.StartsWith("ltx")) return Ltx;
        if (a.StartsWith("hunyuan-video") || a.StartsWith("mochi") || a.StartsWith("cosmos") || a.StartsWith("stable-video-diffusion")
            || a.StartsWith("kandinsky5-video")) return Other;
        return null;
    }

    public static VideoFamily? FamilyOf(SwarmModel m) => FamilyOf(m.Architecture);

    /// <summary>Bewegungs-Bausteine fürs Videofenster (PC und Tablet): Beschriftung, Text für den Prompt.</summary>
    public static readonly (string Label, string Text)[] Moves =
    {
        ("Kamera fährt heran", "The camera slowly pushes in."),
        ("Kamera kreist", "The camera slowly orbits around her."),
        ("Wind im Haar", "Her hair and clothes sway gently in a soft breeze."),
        ("lächelt", "She smiles warmly at the camera."),
        ("winkt", "She raises her hand and waves at the camera."),
        ("blinzelt", "She blinks naturally and looks around."),
        ("dreht sich", "She slowly turns around once."),
        ("geht los", "She starts walking towards the camera."),
    };

    /// <summary>Hinweis zum Endbild (PC und Tablet).</summary>
    public const string EndImageHint = "Das Endbild muss zum Startbild passen (gleicher Hintergrund, gleiche Kleidung) – sonst springt oder überblendet das Video. "
        + "Am besten mit „✎ Bearbeiten“ aus dem Startbild ableiten (nur die Figur neu zeichnen).";

    /// <summary>Tipp zur Länge (PC und Tablet).</summary>
    public const string LengthTip = "Tipp: Eine einzelne Geste braucht etwa 2–3 s. Ist das Video länger, bleibt die Figur danach oft stehen – dann im Prompt sagen, "
        + "was danach passiert („keeps waving“, „holds the pose and smiles“).";

    public static List<SwarmModel> VideoModelsOf(IEnumerable<SwarmModel> models) => models.Where(m => FamilyOf(m) != null).ToList();

    /// <summary>LoRAs, die zur Familie des Videomodells passen (Architektur „minimax-h3/lora“ usw.).</summary>
    public static List<SwarmModel> LorasFor(SwarmModel video, IEnumerable<SwarmModel> loras)
    {
        string fam = (video.Architecture ?? "").Split('/')[0];
        if (fam == "") return new();
        // Wan 2.2 5B und Wan 14B teilen sich keine LoRAs; MiniMax H3 FL2VA/Ref2VA haben getrennte Turbo-LoRAs (fl2v/ref2v im Namen)
        return loras.Where(l => (l.Architecture ?? "").Split('/')[0] == fam).ToList();
    }

    /// <summary>Schrittzahl einer Turbo-LoRA aus dem Namen („…_4step_…“, „8steps“, „lightning-4step“); null = keine Turbo-LoRA.</summary>
    public static int? TurboSteps(string loraName)
    {
        var m = System.Text.RegularExpressions.Regex.Match(loraName.ToLowerInvariant(), @"(\d{1,2})[-_ ]?steps?");
        if (m.Success && int.TryParse(m.Groups[1].Value, out int s) && s is >= 1 and <= 16) return s;
        string n = loraName.ToLowerInvariant();
        return n.Contains("turbo") || n.Contains("lightning") || n.Contains("lightx2v") || n.Contains("causvid") ? 4 : null;
    }

    /// <summary>Vorschlag: Turbo-LoRA mit den wenigsten Schritten für ein Videomodell (bei H3 FL2VA die fl2v-Variante).</summary>
    public static SwarmModel? DefaultTurbo(SwarmModel video, IEnumerable<SwarmModel> loras)
    {
        var cands = LorasFor(video, loras).Where(l => TurboSteps(l.Name) != null).ToList();
        if (FamilyOf(video) == MiniMaxH3)
        {
            bool reference = video.Name.Contains("ref2v", StringComparison.OrdinalIgnoreCase);
            var match = cands.Where(l => l.Name.Contains(reference ? "ref2v" : "fl2v", StringComparison.OrdinalIgnoreCase)).ToList();
            if (match.Count > 0) cands = match;
        }
        return cands.OrderBy(l => TurboSteps(l.Name)).ThenByDescending(l => l.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }
}

/// <summary>Einstellungen fürs Video (global, nicht je Profil).</summary>
public sealed class VideoSettings
{
    /// <summary>Modell-Id (ohne .safetensors); leer = erstes MiniMax-H3- bzw. Videomodell.</summary>
    public string Model { get; set; } = "";
    /// <summary>Turbo-LoRA (Name wie in ListModels); "" = automatisch, "-" = ohne.</summary>
    public string Lora { get; set; } = "";
    public double Seconds { get; set; } = 3;
    /// <summary>Kürzere Bildseite in Pixeln (480 oder 720).</summary>
    public int ShortSide { get; set; } = 544;
    public string Sound { get; set; } = "";
    public bool WithSound { get; set; } = true;
    public string LastPrompt { get; set; } = "";
}

/// <summary>Auftrag „Bild → Video“: baut die SwarmUI-Parameter (Init Image mit Creativity 0 + Videomodell).</summary>
public sealed class VideoRequest
{
    public required string Prompt { get; init; }
    public required SwarmModel Model { get; init; }
    public SwarmModel? Lora { get; init; }
    public double Seconds { get; init; } = 3;
    public int ShortSide { get; init; } = 544;
    public bool WithSound { get; init; } = true;
    public string Sound { get; init; } = "";
    public long Seed { get; init; } = -1;
    /// <summary>Bildmodell für den (übersprungenen) Bild-Schritt; SwarmUI verlangt eins.</summary>
    public required string ImageModel { get; init; }

    public VideoFamily Family => VideoModels.FamilyOf(Model) ?? VideoModels.Other;
    public int Frames => Family.FramesFor(Seconds);
    public int Steps => Lora != null && VideoModels.TurboSteps(Lora.Name) is int s ? s : Family.Steps;
    public double Cfg => Lora != null && VideoModels.TurboSteps(Lora.Name) != null ? 1.0 : Family.Cfg;

    /// <summary>Videogröße zum Seitenverhältnis des Bildes: kürzere Seite = <paramref name="shortSide"/>, beide auf das Raster gerundet.</summary>
    public static (int W, int H) SizeFor(int imageW, int imageH, int shortSide, int align = 32)
    {
        if (imageW <= 0 || imageH <= 0) return (shortSide, shortSide);
        double scale = shortSide / (double)Math.Min(imageW, imageH);
        int R(double v) => Math.Max(align, (int)Math.Round(v / align) * align);
        return (R(imageW * scale), R(imageH * scale));
    }

    /// <summary>Text, der an den Prompt gehängt wird: Ton (nur bei Modellen mit Ton) und die Turbo-LoRA nur fürs Videomodell.</summary>
    public string FullPrompt()
    {
        string p = Prompt.Trim();
        if (Family.Audio)
        {
            if (!WithSound) p += "\noverall_soundscape: silence.\nnon_diegetic_music: N/A";
            else if (Sound.Trim() != "" && !p.Contains("overall_soundscape", StringComparison.OrdinalIgnoreCase))
                p += "\noverall_soundscape: " + Sound.Trim();
        }
        if (Lora != null) p += $"\n<video> <lora:{Lora.Name}>";
        return p;
    }

    /// <param name="startDataUrl">Startbild als data:-URL, schon auf <paramref name="w"/>×<paramref name="h"/> gebracht.</param>
    /// <param name="endDataUrl">Optionales Endbild (gleiche Größe).</param>
    public JsonObject Build(string startDataUrl, int w, int h, string? endDataUrl)
    {
        var p = new JsonObject
        {
            ["prompt"] = FullPrompt(), ["negativeprompt"] = "", ["images"] = 1, ["seed"] = Seed,
            ["model"] = ImageModel, ["steps"] = 1, ["cfgscale"] = 1,
            ["width"] = w, ["height"] = h, ["aspectratio"] = "Custom",
            ["initimage"] = startDataUrl, ["initimagecreativity"] = 0,
            ["videomodel"] = Model.Id, ["videoframes"] = Frames, ["videosteps"] = Steps, ["videocfg"] = Cfg, ["videofps"] = Family.Fps,
            ["videoresolution"] = "Image", ["videoformat"] = "h264-mp4",
        };
        if (endDataUrl != null) p["videoendimage"] = endDataUrl;
        if (Family.Audio) p["audiosilentprefixduration"] = 0.1;
        return p;
    }

    /// <summary>Grobe Laufzeit in Sekunden (RTX 3060, gemessen 2026-12-19): H3 4 Schritte 544×960×124 Bilder ≈ 260 s,
    /// davon ≈ 100 s fest (Laden, Textencoder, VAE); Wan 2.2 5B 11,5 s je Schritt bei 480×864×121.</summary>
    public static double EstimateSeconds(VideoFamily fam, int w, int h, int frames, int steps)
    {
        double work = w * (double)h * frames / (544.0 * 960 * 124);
        return fam == VideoModels.MiniMaxH3 ? 100 + steps * 37 * work
             : fam == VideoModels.Wan22Small ? 60 + steps * 11.5 * work * (544.0 * 960 / (480 * 864))
             : 60 + steps * 20 * work;
    }

    /// <summary>Kurzbeschreibung für die Ergebnisliste.</summary>
    public string Describe(int w, int h, bool withEnd) =>
        $"▶ Video {Family.SecondsOf(Frames):0.#} s · {Path.GetFileNameWithoutExtension(Model.Name)} · {w}×{h} · {Steps} Schritte"
        + (withEnd ? " · mit Endbild" : "") + (Family.Audio && WithSound ? " · Ton" : "");
}
