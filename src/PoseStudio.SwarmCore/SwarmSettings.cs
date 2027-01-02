using System.Globalization;
using System.Text.Json.Nodes;

namespace PoseStudio.Swarm;

public sealed class SwarmLora
{
    public string Name { get; set; } = "";
    public double Weight { get; set; } = 0.8;
    /// <summary>Trigger-Wörter dieser LoRA automatisch in den Prompt. null = alte Einstellung (gemeinsamer Haken AutoTrigger).</summary>
    public bool? Trigger { get; set; }
    public SwarmLora Clone() => new() { Name = Name, Weight = Weight, Trigger = Trigger };
    public bool UsesTrigger(bool legacy) => Trigger ?? legacy;
}

/// <summary>Einstellungen des SwarmUI-Fensters (zugleich Inhalt eines Profils).</summary>
public sealed class SwarmSettings
{
    public string Url { get; set; } = "http://192.168.188.2:7801";
    /// <summary>AnimaDex (Charakter- und Künstler-Katalog), z. B. http://192.168.x.x:5000; leer = nicht genutzt. Gehört nicht zum Profil.</summary>
    public string AnimaDexUrl { get; set; } = "";
    /// <summary>Init Image aus einer eigenen Bilddatei statt aus der Szene bzw. Vorlage – ControlNet kommt weiter aus der Szene/Vorlage.
    /// Gerätebezogen (Dateipfad), gehört nicht zum Profil.</summary>
    public bool InitFromFile { get; set; }
    /// <summary>„Liste leeren“: Bilder der letzten so vielen Tage behalten (0 = keine) und Bilder mit Stern behalten. Nicht im Profil.</summary>
    public int ClearKeepDays { get; set; }
    public bool ClearKeepStarred { get; set; } = true;
    public string InitFile { get; set; } = "";
    /// <summary>Beim Tippen im Prompt Danbooru-Tags vorschlagen. Gehört nicht zum Profil.</summary>
    public bool TagSuggest { get; set; } = true;
    /// <summary>Beim Übernehmen eines Charakters auch seine Aussehen-Tags einfügen.</summary>
    public bool AnimaDexWithTags { get; set; }
    /// <summary>Aus einem SwarmUI-Bild übernommene Parameter (alles, was das Fenster nicht selbst einstellt, z. B. Segment/FaceRefine).</summary>
    public JsonObject? Base { get; set; }
    public string Model { get; set; } = "";
    public List<SwarmLora> Loras { get; set; } = new();
    /// <summary>Früher gemeinsamer Haken für alle LoRAs; heute nur noch Vorgabe für LoRAs ohne eigene Einstellung (alte Profile).</summary>
    public bool AutoTrigger { get; set; } = true;

    /// <summary>Alte Profile: den gemeinsamen Haken auf jede LoRA übertragen (auch Refiner-LoRAs und gespeicherte Profile);
    /// danach gilt AutoTrigger = an, d. h. neu hinzugefügte LoRAs bekommen ihre Trigger-Wörter, bis man den Haken abwählt.</summary>
    /// <summary>Gewählte Trigger-Wörter je LoRA-Name (gilt überall, nicht Teil eines Profils).</summary>
    public Dictionary<string, LoraTagChoice> LoraTagChoices { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Blockzahl je Anima-Modell (Modell-Id → 28/40/52) als Notbehelf, nur in settings.json; normal liest Pose Studio sie beim Server aus, sonst Schätzung aus dem Dateinamen
    /// (<see cref="AnimaBlocks.Guess"/>). Global, gehört nicht zum Profil.</summary>
    public Dictionary<string, int> ModelBlocks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Auswahl für eine LoRA (Groß-/Kleinschreibung egal); create = anlegen, wenn noch keine da ist.</summary>
    public LoraTagChoice? TagChoice(string lora, bool create = false)
    {
        if (LoraTagChoices.TryGetValue(lora, out var c)) return c;
        var key = LoraTagChoices.Keys.FirstOrDefault(k => k.Equals(lora, StringComparison.OrdinalIgnoreCase));
        if (key != null) return LoraTagChoices[key];
        if (!create) return null;
        return LoraTagChoices[lora] = new LoraTagChoice();
    }

    /// <summary>Was für diese LoRA an den Prompt angehängt wird (leer, wenn „Trigger“ aus oder nichts gewählt).</summary>
    public List<string> TriggerTags(SwarmLora l) =>
        l.UsesTrigger(AutoTrigger) ? TagChoice(l.Name)?.All() ?? new() : new();

    /// <summary>Alle Trigger-Wörter der normalen LoRAs, die an den Haupt-Prompt gehen.</summary>
    public List<string> MainTriggerTags() =>
        Loras.SelectMany(TriggerTags).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public void MigrateTriggers()
    {
        foreach (var l in Loras.Concat(Segments.SelectMany(r => r.Loras)).Concat(CustomSegments.SelectMany(r => r.Loras)))
            l.Trigger ??= AutoTrigger;
        AutoTrigger = true;
        foreach (var p in Profiles.Values) p.MigrateTriggers();
    }
    /// <summary>Historie: nur Prompt und Negativ-Prompt übernehmen.</summary>
    public bool HistoryPromptsOnly { get; set; }
    public string Prompt { get; set; } = "";
    public string Negative { get; set; } = "";
    /// <summary>Charakter (z. B. aus AnimaDex „frieren, sousou no frieren, white hair …“); steht beim Senden vor dem Prompt.</summary>
    public string Character { get; set; } = "";
    /// <summary>Name + Serie des Charakters (AnimaDex-Trigger) – geht immer an Refiner mit „Charakter“, auch ohne Aussehen-Tags.</summary>
    public string CharacterTrigger { get; set; } = "";
    /// <summary>Aussehen-Tags, die AnimaDex zum Charakter angeboten hat (als Chips an- und abwählbar, auch die nicht übernommenen).</summary>
    public List<string> CharacterTags { get; set; } = new();

    /// <summary>Charakter von Hand geändert: anderer Charakter → Trigger und Tag-Angebot vergessen.</summary>
    public void CharacterEdited()
    {
        if (CharacterTrigger != "" && !Character.Contains(CharacterTrigger, StringComparison.OrdinalIgnoreCase)) CharacterTrigger = "";
        if (CharacterTrigger == "" && !CharacterTags.Any(t => LoraTags.Contains(Character, t))) CharacterTags = new();
    }

    /// <summary>Charakter samt Trigger und Tag-Angebot entfernen.</summary>
    public void ClearCharacter() { Character = ""; CharacterTrigger = ""; CharacterTags = new(); }

    /// <summary>Charakter-Tag an- oder abwählen (ändert den Charaktertext).</summary>
    public void ToggleCharacterTag(string tag) => Character = CharacterChips.Toggle(Character, CharacterTrigger, CharacterTags, tag);
    /// <summary>Künstler/Stil (z. B. „@künstler“); steht beim Senden nach dem Charakter, vor dem Prompt.</summary>
    public string Style { get; set; } = "";

    private static string CleanPart(string s) => (s ?? "").Trim().Trim(',').Trim();

    /// <summary>Charakter, Stil und Hauptprompt, mit Kommas verbunden.</summary>
    public string HeadAndPrompt(string main) =>
        string.Join(", ", new[] { CleanPart(Character), CleanPart(Style), (main ?? "").Trim() }.Where(x => x != ""));

    private static readonly string[] HeadTagHints =
    {
        "hair", "bang", "ahoge", "twintail", "ponytail", "braid", "bun", "eye", "pupil", "sclera", "ear", "elf", "horn",
        "freckle", "mole", "skin", "makeup", "lip", "fang", "halo", "scar", "glasses", "tattoo", "face", "blush",
    };

    /// <summary>Charaktertext für Refiner: Name + Serie, dazu nur Tags, die den Kopf betreffen (Haare, Augen, Ohren, Gesicht) – keine Kleidung.</summary>
    public string RefinerCharacter() => RefinerCharacterOf(Character, CharacterTrigger);

    public static string RefinerCharacterOf(string character, string trigger)
    {
        var parts = character.Split(',').Select(x => x.Trim()).Where(x => x != "").ToList();
        if (parts.Count == 0) return "";
        var trig = new HashSet<string>(trigger.Split(',').Select(x => x.Trim()).Where(x => x != ""), StringComparer.OrdinalIgnoreCase);
        var keep = parts.Where((x, i) => trig.Contains(x) || (trig.Count == 0 && i == 0) || HeadTagHints.Any(h => x.Contains(h, StringComparison.OrdinalIgnoreCase)));
        return string.Join(", ", keep);
    }

    /// <summary>Prompt beginnt mit part (gefolgt von Ende, Komma oder Leerraum)? Dann Rest zurückgeben.</summary>
    private static bool StripHead(string prompt, string part, out string rest)
    {
        rest = prompt;
        if (part == "" || !prompt.TrimStart().StartsWith(part, StringComparison.OrdinalIgnoreCase)) return false;
        string after = prompt.TrimStart()[part.Length..];
        if (after.Length > 0 && after[0] != ',' && !char.IsWhiteSpace(after[0])) return false;
        rest = after.TrimStart().TrimStart(',').TrimStart();
        return true;
    }

    /// <summary>Nach der Übernahme eines Prompts (Historie/SwarmUI-Bild): Charakter und Stil vorne abtrennen, wenn sie passen, sonst leeren
    /// (sie stecken dann im Prompt). In Refiner-Prompts den mitgeschickten Charakter wieder als Haken „Charakter“ erkennen.</summary>
    public void TakeHeadFromPrompt()
    {
        if (StripHead(Prompt, CleanPart(Character), out var r1)) Prompt = r1; else { Character = ""; CharacterTrigger = ""; CharacterTags = new(); }
        if (StripHead(Prompt, CleanPart(Style), out var r2)) Prompt = r2; else Style = "";
        string rc = RefinerCharacter();
        foreach (var seg in Segments)
            if (StripHead(seg.Prompt, rc, out var r3)) { seg.Prompt = r3; seg.WithCharacter = true; }
    }
    /// <summary>Regional Prompt: bei mehreren Figuren eigener Prompt je Figur (Index = Figur in der Szene).</summary>
    public bool Regional { get; set; } = true;
    /// <summary>Stärke der &lt;region&gt;-Bereiche (nur Modelle ohne Ortssätze, z. B. SDXL).</summary>
    public double RegionStrength { get; set; } = 0.8;
    /// <summary>Character Sheet: alle Figuren sind derselbe Charakter (aus dem Haupt-Prompt), je Figur nur Ansicht und Zusatz.</summary>
    public bool SameCharacter { get; set; }
    /// <summary>Character Sheet: Ansicht je Figur (von vorne/seitlich/von hinten) aus der Szene in den Prompt.</summary>
    public bool SheetViews { get; set; } = true;
    public List<FigureRegions.FigurePrompt> FigurePrompts { get; set; } = new();
    /// <summary>YOLO-Personenmodell des Servers fürs Nachbessern je Figur (wird nach dem Verbinden gesetzt; gilt für alle Profile, nicht gespeichert).</summary>
    public static string? PersonYolo { get; set; }

    /// <summary>Personenmodell aus der YOLO-Liste des Servers.</summary>
    public static string? FindPersonYolo(IEnumerable<string> yolos) =>
        yolos.FirstOrDefault(y => y.Contains("person", StringComparison.OrdinalIgnoreCase) && y.Contains("seg", StringComparison.OrdinalIgnoreCase))
        ?? yolos.FirstOrDefault(y => y.Contains("person", StringComparison.OrdinalIgnoreCase));

    /// <summary>Prompt der Figur <paramref name="i"/> (legt fehlende an).</summary>
    public FigureRegions.FigurePrompt FigurePromptAt(int i)
    {
        while (FigurePrompts.Count <= i) FigurePrompts.Add(new());
        return FigurePrompts[i];
    }

    /// <summary>Gilt Regional Prompt für diese Bereiche (an, mindestens zwei Figuren im Bild, mindestens eine hat etwas eingetragen)?</summary>
    public bool UsesRegional(IReadOnlyList<FigureRegions.Region>? regions) =>
        Regional && regions is { Count: >= 2 } && (SameCharacter || regions.Any(r => r.Figure < FigurePrompts.Count && !FigurePrompts[r.Figure].IsEmpty));

    /// <summary>Begriffe (kommagetrennt) anhängen, die noch fehlen.</summary>
    private static string AddTerms(string text, string terms)
    {
        var have = text.Split(',').Select(t => t.Trim().ToLowerInvariant()).ToHashSet();
        var add = terms.Split(',').Select(t => t.Trim()).Where(t => t != "" && !have.Contains(t.ToLowerInvariant())).ToList();
        if (add.Count == 0) return text;
        string n = text.TrimEnd().TrimEnd(',');
        return (n == "" ? "" : n + ", ") + string.Join(", ", add);
    }

    /// <summary>Zusatz einer Figur im Character Sheet: Ansicht (falls an) und eigener Text.</summary>
    public string SheetDetail(int figure, IReadOnlyList<string>? views)
    {
        string v = SheetViews && views != null && figure < views.Count ? views[figure] : "";
        string t = figure < FigurePrompts.Count ? FigurePrompts[figure].SheetText.Trim().Trim(',') : "";
        return string.Join(", ", new[] { v, t }.Where(x => x != ""));
    }

    /// <summary>Bereichs-Refiner (Gesicht, Hände …); werden beim Senden als „<segment:…>“ ans Ende des Prompts gehängt.</summary>
    public List<SegmentRefiner> Segments { get; set; } = new();
    /// <summary>Selbst definierte Refiner-Vorlagen (gehören nicht zum Profil).</summary>
    public List<SegmentRefiner> CustomSegments { get; set; } = new();
    /// <summary>Darstellung des Init Image: -1 = wie im Hauptfenster, 0 = Normal, 1 = Cel, 2 = 2D flach, 3 = Strichzeichnung.</summary>
    public int Look { get; set; } = -1;
    /// <summary>Szene als Init Image mitschicken (aus = nur Prompt, Pose ggf. über ControlNet).</summary>
    public bool UseInitImage { get; set; } = true;
    public double Creativity { get; set; } = 0.6;
    /// <summary>Rauschen über dem Hintergrund (oberhalb des Horizonts) des Init Image, Deckkraft 0…1: gibt SwarmUI dort mehr Spielraum.</summary>
    public double InitNoise { get; set; }
    /// <summary>Körnung des Hintergrund-Rauschens in Pixeln (grob wirkt besser als Pixelrauschen).</summary>
    public int InitNoiseGrain { get; set; } = 16;
    /// <summary>Rauschen auf dem Boden (unterhalb des Horizonts), Deckkraft 0…1; -1 = noch nicht gesetzt (aus 0.22.34/35 übernommen).</summary>
    public double InitNoiseFloor { get; set; } = -1;
    public int InitNoiseFloorGrain { get; set; } = 24;
    /// <summary>Bis 0.22.35: Rauschen auch über Boden und Kulisse (wird beim ersten Lesen in InitNoiseFloor übernommen).</summary>
    public bool InitNoiseAll { get; set; }
    /// <summary>Schwarz-Weiß- statt Farbrauschen (der Farbton des Hintergrunds bleibt klarer erhalten).</summary>
    public bool InitNoiseMono { get; set; }
    public int SideLength { get; set; } = 1280;

    /// <summary>Boden-Deckkraft mit Übernahme der alten Einstellung (bis 0.22.35 gab es nur „auch über Boden“).</summary>
    public double FloorNoise => InitNoiseFloor >= 0 ? InitNoiseFloor : InitNoiseAll ? InitNoise : 0;
    public NoiseSettings InitNoiseSettings() => new(InitNoise, InitNoiseGrain, FloorNoise, InitNoiseFloorGrain, InitNoiseMono);
    /// <summary>Rauschen über ein eigenes Init-Bild: gleichmäßig über das ganze Bild (keine Trennung Hintergrund/Boden, keine Figurmaske).</summary>
    public double InitFileNoise { get; set; }
    public int InitFileNoiseGrain { get; set; } = 16;
    /// <summary>Einstellungen fürs eigene Init-Bild – mit Horizont weit unter dem Bild gilt überall die „Hintergrund“-Deckkraft.</summary>
    public NoiseSettings InitFileNoiseSettings() => new(InitFileNoise, InitFileNoiseGrain, 0, 1, InitNoiseMono);
    /// <summary>Horizont für InitFileNoiseSettings: so weit unten, dass das ganze Bild „Hintergrund“ ist.</summary>
    public const double NoHorizon = 1e9;
    public int Count { get; set; } = 2;
    public long Seed { get; set; } = -1;
    public int Steps { get; set; }
    public double Cfg { get; set; }
    public string Sampler { get; set; } = "";
    public string Scheduler { get; set; } = "";
    public string Vae { get; set; } = "";
    /// <summary>Text-Encoder (SwarmUI „qwenmodel“), z. B. ein nachtrainierter für Anima; leer = SwarmUI nimmt den üblichen.</summary>
    public string TextEncoder { get; set; } = "";
    public Dictionary<string, string> TextEncoderByFamily { get; set; } = new();
    public const string EncoderKey = "qwenmodel";

    /// <summary>Liest diese Modellfamilie den Prompt mit einem Qwen-Encoder, der sich austauschen lässt?</summary>
    public static bool HasEncoder(string? family) => family != null && new[] { "anima", "qwen", "z-image", "omnigen" }.Any(f => family.Contains(f, StringComparison.OrdinalIgnoreCase));

    /// <summary>Gewählter Encoder einer Familie; <paramref name="current"/> = Familie des eingestellten Modells. Leer = Standard.</summary>
    public string EncoderFor(string family, string? current) => !HasEncoder(family) ? "" : family == current ? TextEncoder : TextEncoderByFamily.GetValueOrDefault(family) ?? "";
    // ControlNet
    public bool UseControlNet { get; set; }
    public bool ControlRegions { get; set; }
    public string ControlModel { get; set; } = "";
    public double ControlStrength { get; set; } = 1.0;
    public double ControlStart { get; set; }
    public double ControlEnd { get; set; } = 1.0;
    // ControlNet mit eigenem Bild: SwarmUI erzeugt das Steuerbild per Preprocessor (Linien, Skizze, Tiefe, Pose)
    /// <summary>Neue App: eigenes Steuerbild statt der Szene (Kopie im Datenordner); null = Szene.</summary>
    public string? ControlFile { get; set; }
    /// <summary>Pose Studio (PC): ControlNet-Bild aus einem Bild (Referenzfoto/Datei) statt aus der Szene; Art = ImageControlKind.</summary>
    public bool ControlFromImage { get; set; }
    public bool ImageUseControlNet { get; set; }
    public int ImageControlKind { get; set; }
    public string ImageControlModel { get; set; } = "";
    /// <summary>Tablet, Quelle Posen-Vorlage: Art bei ControlFromImage (Index in ImageControlKinds) und Darstellung des Steuerbilds (0 Normal … 3 Strich).</summary>
    public int TemplateControlKind { get; set; }
    public int ControlLook { get; set; } = 3;
    /// <summary>Preprocessor für diesen Auftrag (nur zur Laufzeit gesetzt); null = keiner (Pose-Studio-Renderbilder).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? ControlPreprocessor { get; set; }

    /// <summary>Arten für ControlNet mit eigenem Bild: Anzeige, SwarmUI-Preprocessor, Namensteile passender Modelle (Anima-LLLite).</summary>
    public static readonly (string Name, string Preprocessor, string[] ModelHints)[] ImageControlKinds =
    {
        ("Linien (Lineart)", "AnimeLineArtPreprocessor", new[] { "any-test", "lineart", "union", "promax" }),
        ("Skizze (Scribble)", "Scribble_PiDiNet_Preprocessor", new[] { "any-test", "scribble", "union", "promax" }),
        ("Tiefe (Depth)", "DepthAnythingV2Preprocessor", new[] { "depth", "union", "promax" }),
        ("Pose (DWPose, schwach)", "DWPreprocessor", new[] { "lllite-pose", "dwpose", "openpose", "union", "promax" }),
    };

    /// <summary>Passendes Modell zur Art aus der Liste der ControlNets (erstes nach Reihenfolge der Hinweise).</summary>
    public static string? SuggestImageControlModel(int kind, IEnumerable<string> models)
    {
        var list = models.ToList();
        foreach (var hint in ImageControlKinds[Math.Clamp(kind, 0, ImageControlKinds.Length - 1)].ModelHints)
            if (list.FirstOrDefault(m => m.Contains(hint, StringComparison.OrdinalIgnoreCase)) is { } m) return m;
        return null;
    }
    /// <summary>Zuletzt genutzte VAE und ControlNet-Modelle je Modellfamilie (SwarmModel.Family). Beim Wechsel z. B. von Anima auf
    /// Illustrious werden sie getauscht, damit keine VAE/kein ControlNet der falschen Familie mitgeschickt wird.</summary>
    public Dictionary<string, string> VaeByFamily { get; set; } = new();
    public Dictionary<string, string> ControlModelByFamily { get; set; } = new();
    public Dictionary<string, string> ImageControlModelByFamily { get; set; } = new();

    /// <summary>VAE „None“: die im Modell enthaltene VAE (Standard bei SDXL/Illustrious). „Automatic“ nimmt die SwarmUI-API nicht an.</summary>
    public const string AutoVae = "None";

    /// <summary>Modellfamilie gewechselt: Werte der alten Familie merken, die der neuen holen (neu: VAE None = im Modell enthalten, kein ControlNet).
    /// Gibt true zurück, wenn sich etwas geändert hat.</summary>
    public bool SwitchFamily(string oldFamily, string newFamily)
    {
        if (newFamily == "" || oldFamily == newFamily) return false;
        if (oldFamily != "")
        {
            VaeByFamily[oldFamily] = Vae;
            TextEncoderByFamily[oldFamily] = TextEncoder;
            ControlModelByFamily[oldFamily] = ControlModel;
            ImageControlModelByFamily[oldFamily] = ImageControlModel;
        }
        Vae = VaeByFamily.GetValueOrDefault(newFamily) ?? AutoVae;
        TextEncoder = TextEncoderByFamily.GetValueOrDefault(newFamily) ?? "";
        ControlModel = ControlModelByFamily.GetValueOrDefault(newFamily) ?? "";
        ImageControlModel = ImageControlModelByFamily.GetValueOrDefault(newFamily) ?? "";
        return true;
    }

    // Nachbessern (Refiner)
    public double RefinerControl { get; set; } = 0.1;
    public double RefinerUpscale { get; set; } = 2.0;
    public string RefinerUpscaleMethod { get; set; } = "";
    public string RefinerMethod { get; set; } = "PostApply";
    /// <summary>Modell fürs Nachbessern (SwarmUI „refinermodel“, Modell-Id wie bei Model); leer = dasselbe Modell wie das Bild.</summary>
    public string RefinerModel { get; set; } = "";
    public int RefinerSteps { get; set; }
    public double RefinerCfg { get; set; }
    /// <summary>Nachbessern in Kacheln (SwarmUI „refinerdotiling“): das hochskalierte Bild wird in Stücken nahe der Trainingsgröße
    /// gerechnet. Verhindert das feine Raster mancher Modelle auf doppelter Auflösung (z. B. Anima „One obsession“) und war im Test schneller.</summary>
    public bool RefinerTiling { get; set; } = true;
    /// <summary>Turbo-Modelle (<see cref="TurboModels"/>) beim Nachbessern automatisch mit wenigen Schritten und kleiner CFG rechnen,
    /// solange Steps/CFG des Nachbesserns auf 0 stehen. Gegen das Raster nicht nötig (dafür <see cref="RefinerTiling"/>), daher aus.</summary>
    public bool RefineTurboAuto { get; set; }
    /// <summary>Video aus einem Ergebnis (global, gehört nicht zum Profil).</summary>
    public VideoSettings Video { get; set; } = new();
    /// <summary>Sprachmodell für „Prompt verbessern“ (global, gehört nicht zum Profil; der API-Schlüssel liegt getrennt, siehe <see cref="LlmKeys"/>).</summary>
    public LlmSettings Llm { get; set; } = new();
    public Dictionary<string, SwarmSettings> Profiles { get; set; } = new();
    public string? WindowPlacement { get; set; }

    /// <summary>Kopie ohne Server-Adresse und Profile (Inhalt eines Profils).</summary>
    public SwarmSettings CloneProfile()
    {
        var c = (SwarmSettings)MemberwiseClone();
        c.Base = Base?.DeepClone() as JsonObject;
        c.Loras = Loras.Select(l => l.Clone()).ToList();
        c.Segments = Segments.Select(r => r.Clone()).ToList();
        c.CustomSegments = CustomSegments.Select(r => r.Clone()).ToList();
        c.Profiles = new();
        c.CharacterTags = new(CharacterTags);
        c.FigurePrompts = FigurePrompts.Select(f => f.Clone()).ToList();
        c.LoraTagChoices = new(StringComparer.OrdinalIgnoreCase);   // gehört nicht zum Profil
        c.ModelBlocks = new(StringComparer.OrdinalIgnoreCase);
        c.Llm = new();
        c.VaeByFamily = new(VaeByFamily);
        c.TextEncoderByFamily = new(TextEncoderByFamily);
        c.ControlModelByFamily = new(ControlModelByFamily);
        c.ImageControlModelByFamily = new(ImageControlModelByFamily);
        return c;
    }

    /// <summary>Profil anwenden (Server-Adresse und Profilliste bleiben).</summary>
    public void ApplyProfile(SwarmSettings p)
    {
        var url = Url; var profiles = Profiles; var place = WindowPlacement; var dex = AnimaDexUrl; var dexTags = AnimaDexWithTags; var custom = CustomSegments; var tagChoices = LoraTagChoices; var suggest = TagSuggest; var initFrom = InitFromFile; var initFile = InitFile; var keepDays = ClearKeepDays; var keepStar = ClearKeepStarred; var video = Video; var blocks = ModelBlocks; var llm = Llm;
        foreach (var prop in typeof(SwarmSettings).GetProperties().Where(x => x.CanWrite))
            prop.SetValue(this, prop.GetValue(p.CloneProfile()));
        Url = url; Profiles = profiles; WindowPlacement = place; AnimaDexUrl = dex; AnimaDexWithTags = dexTags; CustomSegments = custom; LoraTagChoices = tagChoices; TagSuggest = suggest; InitFromFile = initFrom; InitFile = initFile; ClearKeepDays = keepDays; ClearKeepStarred = keepStar; Video = video; ModelBlocks = blocks; Llm = llm;
        TakeSegmentsFromPrompt();
    }

    // Werte, die beim Übernehmen nicht in die Grundlage gehören: Bildquellen, Größen, Seeds, Refiner (nur für „Nachbessern“)
    private static readonly string[] NotInBase =
    {
        "initimage", "initimagecreativity", "initimage_filename", "initimage_resolution", "initimageresettonorm", "initimagenoise",
        "controlnetimageinput", "controlnetimageinput_filename", "controlnetimageinput_resolution", "controlnetmodel", "controlnetstrength",
        "controlnetstart", "controlnetend", "controlnetpreprocessor", "seed", "wildcardseed", "images", "width", "height", "aspectratio", "sidelength", "swarm_version",
        "prompt", "negativeprompt", "model", "loras", "loraweights", "steps", "cfgscale", "sampler", "scheduler", "vae", EncoderKey, SwarmClient.PathKey, "variationseed",
        "variationseedstrength", "lorasectionconfinement", "date", "generation_time", "prep_time", "original_prompt", "used_wildcards", "unused_parameters",
    };

    /// <summary>Einstellungen eines SwarmUI-Bildes übernehmen: sichtbare Felder setzen, den Rest als Grundlage merken.
    /// Refiner-Werte werden zur Vorgabe für „Nachbessern“.</summary>
    /// <summary>Nur Prompt und Negativ-Prompt aus einem Historienbild übernehmen, alles andere bleibt.</summary>
    public void ImportPromptsFrom(JsonObject p, string? originalPrompt)
    {
        Prompt = AnimaBlocks.StripCopies(originalPrompt ?? p["prompt"]?.ToString() ?? Prompt);
        Negative = p["negativeprompt"]?.ToString() ?? "";
        TakeSegmentsFromPrompt();
        TakeHeadFromPrompt();
    }

    public void ImportFrom(JsonObject p, string? originalPrompt)
    {
        string? S(string k) => p[k]?.ToString();
        double? D(string k) => double.TryParse(S(k), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        // umgebaute Anima-Kopien (<name>-2.9B/-3.8B) als Original übernehmen – beim Senden wählt Pose Studio passend zum Modell
        Prompt = AnimaBlocks.StripCopies(originalPrompt ?? S("prompt") ?? Prompt);
        Negative = AnimaBlocks.StripCopies(S("negativeprompt") ?? "");
        TakeSegmentsFromPrompt();
        TakeHeadFromPrompt();
        Model = S("model") ?? Model;
        Steps = (int)(D("steps") ?? 0);
        Cfg = D("cfgscale") ?? 0;
        Sampler = S("sampler") ?? "";
        Scheduler = S("scheduler") ?? "";
        Vae = S("vae") ?? "";
        TextEncoder = S(EncoderKey) ?? "";
        if (D("sidelength") is { } side) SideLength = (int)side;
        Loras.Clear();
        if (p["loras"] is JsonArray la)
        {
            var wa = p["loraweights"] as JsonArray;
            var conf = p["lorasectionconfinement"] as JsonArray;   // LoRAs mit Bereich (z. B. nur im Refiner) stehen schon im Prompt hinter <segment:…>
            for (int i = 0; i < la.Count; i++)
            {
                string c = conf != null && i < conf.Count ? conf[i]?.ToString() ?? "" : "";
                if (c != "" && c != "0" && c != "-1") continue;
                Loras.Add(new SwarmLora
                {
                    Name = AnimaBlocks.BaseName(la[i]?.ToString() ?? ""),
                    Weight = wa != null && i < wa.Count && double.TryParse(wa[i]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var w) ? w : 1
                });
            }
        }
        if (p.ContainsKey("refinerupscale") || p.ContainsKey("refinercontrolpercentage"))
        {
            RefinerControl = D("refinercontrolpercentage") ?? RefinerControl;
            RefinerUpscale = D("refinerupscale") ?? RefinerUpscale;
            RefinerUpscaleMethod = S("refinerupscalemethod") ?? RefinerUpscaleMethod;
            RefinerMethod = S("refinermethod") ?? RefinerMethod;
            RefinerSteps = (int)(D("refinersteps") ?? 0);
            RefinerCfg = D("refinercfgscale") ?? 0;
            if (p.ContainsKey("refinerdotiling")) RefinerTiling = p["refinerdotiling"]?.ToString() is "true" or "True";   // fehlt = Einstellung behalten
        }
        var b = new JsonObject();
        foreach (var (k, v) in p)
            if (!NotInBase.Contains(k) && !k.StartsWith("refiner")) b[k] = v?.DeepClone();
        if (OwnSegmentModel(b["segmentmodel"], Model)) b.Remove("segmentmodel");   // hat BuildParams gesetzt, gilt nur für dieses Modell
        Base = b;
    }

    /// <summary>Enthält der Prompt „<segment:…>“-Teile (alte Profile, Historie, SwarmUI-Bilder), werden sie zu Refinern und ersetzen die bisherigen.</summary>
    public bool TakeSegmentsFromPrompt(bool append = false)
    {
        var (main, found) = SegmentRefiners.Split(Prompt, AllSegmentPresets());
        if (found.Count == 0) return false;
        Prompt = main;
        if (append) Segments.AddRange(found); else Segments = found;
        return true;
    }

    /// <summary>Vorgaben plus eigene Refiner-Vorlagen (für Auswahl und Namenserkennung).</summary>
    public List<SegmentPreset> AllSegmentPresets() =>
        SegmentRefiners.Presets.Concat(CustomSegments.Select(c => new SegmentPreset(c.Name, c.IsYolo ? "" : c.Target, c.IsYolo ? new[] { c.Target[5..] } : Array.Empty<string>(), c.Prompt, c.Creativity, c.WithCharacter))).ToList();

    /// <summary>Breite/Höhe für ein Seitenverhältnis bei gleicher Pixelzahl wie SideLength², auf 16 gerundet.</summary>
    public (int W, int H) SizeFor(double aspect)
    {
        double area = (double)SideLength * SideLength;
        int w = (int)Math.Round(Math.Sqrt(area * aspect) / 16) * 16, h = (int)Math.Round(Math.Sqrt(area / aspect) / 16) * 16;
        return (Math.Max(256, w), Math.Max(256, h));
    }

    /// <summary>Parameter für einen Generierungs-Auftrag.</summary>
    /// <param name="regions">Bereiche der Figuren (Regional Prompt), von links nach rechts; null = ohne.</param>
    /// <param name="family">Modellfamilie (bestimmt Ortssätze oder &lt;region&gt;).</param>
    /// <param name="views">Ansicht je Figur (Index = Figur) für das Character Sheet; null = unbekannt.</param>
    public JsonObject BuildParams(string initDataUrl, int w, int h, string? controlDataUrl, IReadOnlyList<FigureRegions.Region>? regions = null, string family = "",
                                  IReadOnlyList<string>? views = null)
    {
        var p = Base?.DeepClone() as JsonObject ?? new JsonObject();
        string prompt = LoraTags.Append(Prompt, MainTriggerTags());
        string head = HeadAndPrompt(prompt);
        List<string>? figChars = null;
        if (UsesRegional(regions) && SameCharacter)
            head = FigureRegions.ComposeSheet(head, regions!, i => SheetDetail(i, views), FigureRegions.ModeFor(family), RegionStrength);
        else if (UsesRegional(regions))
        {
            FigureRegions.FigurePrompt? Eff(int i) => i < FigurePrompts.Count && FigurePrompts[i] is var f && !f.IsEmpty
                ? new FigureRegions.FigurePrompt { Text = f.Full, Refine = f.Refine, RefineText = f.RefineText } : null;
            head = FigureRegions.Compose(head, regions!, Eff, FigureRegions.ModeFor(family), RegionStrength, PersonYolo);
            figChars = regions!.Select(r => r.Figure < FigurePrompts.Count ? RefinerCharacterOf(FigurePrompts[r.Figure].Character, FigurePrompts[r.Figure].CharacterTrigger) : "").ToList();
        }
        p["prompt"] = SegmentRefiners.Compose(head, Segments, TriggerTags, RefinerCharacter(), figChars);
        p["negativeprompt"] = UsesRegional(regions) && SameCharacter ? AddTerms(Negative, FigureRegions.SheetNegative) : Negative;
        if (!string.IsNullOrWhiteSpace(Model)) p["model"] = Model;
        p["images"] = Math.Clamp(Count, 1, 16);
        p["seed"] = Seed;
        if (Steps > 0) p["steps"] = Steps;
        if (Cfg > 0) p["cfgscale"] = Cfg;
        if (!string.IsNullOrWhiteSpace(Sampler)) p["sampler"] = Sampler;
        if (!string.IsNullOrWhiteSpace(Scheduler)) p["scheduler"] = Scheduler;
        if (!string.IsNullOrWhiteSpace(Vae) && !Vae.Equals("Automatic", StringComparison.OrdinalIgnoreCase)) p["vae"] = Vae;   // Automatic lehnt die API ab
        if (!string.IsNullOrWhiteSpace(TextEncoder)) p[EncoderKey] = TextEncoder; else p.Remove(EncoderKey);
        if (Loras.Count > 0)
        {
            p["loras"] = new JsonArray(Loras.Select(l => (JsonNode?)JsonValue.Create(l.Name)).ToArray());
            p["loraweights"] = new JsonArray(Loras.Select(l => (JsonNode?)JsonValue.Create(l.Weight.ToString("0.###", CultureInfo.InvariantCulture))).ToArray());
        }
        p["aspectratio"] = "Custom";
        p["width"] = w;
        p["height"] = h;
        if (UseInitImage)
        {
            p["initimage"] = initDataUrl;
            p["initimagecreativity"] = Math.Clamp(Creativity, 0, 1);
        }
        if (UseControlNet && controlDataUrl != null && !string.IsNullOrWhiteSpace(ControlModel))
        {
            p["controlnetimageinput"] = controlDataUrl;
            p["controlnetmodel"] = ControlModel;
            p["controlnetstrength"] = ControlStrength;
            p["controlnetstart"] = ControlStart;
            p["controlnetend"] = ControlEnd;
            // Renderbilder aus Pose Studio nicht vorverarbeiten: sonst macht SwarmUI daraus automatisch ein OpenPose-Skelett und anima_3dpose sieht die Pose nicht.
            // Eigene Bilder: SwarmUI erzeugt das Steuerbild mit dem gewählten Preprocessor.
            p["controlnetpreprocessor"] = string.IsNullOrWhiteSpace(ControlPreprocessor) ? "None" : ControlPreprocessor;
            // Sonst malt SwarmUI Gesicht und Hände mit demselben ControlNet, das dann das Steuerbild der ganzen Figur auf den kleinen Ausschnitt legt.
            // Mit ausdrücklich genanntem Modell beginnt der Bereich wieder beim Modell samt LoRAs, ohne ControlNet.
            if (!p.ContainsKey("segmentmodel") && !string.IsNullOrWhiteSpace(Model) && p["prompt"]!.ToString().Contains("<segment:", StringComparison.OrdinalIgnoreCase)) p["segmentmodel"] = Model;
        }
        return p;
    }

    private static bool OwnSegmentModel(JsonNode? segment, string? model) => segment != null && model != null && AnimaBlocks.Key(segment.ToString()).Equals(AnimaBlocks.Key(model), StringComparison.OrdinalIgnoreCase);

    /// <summary>Nachbessern: dieselben Parameter (mit dem tatsächlichen Seed des Bildes) plus Refiner-Durchgang.</summary>
    /// <param name="familyOf">Modellfamilie zu einer Modell-Id (aus der Modellliste des Servers), für die passende VAE
    /// des Nachbesser-Modells, wenn es zu einer anderen Familie gehört als das Bild (z. B. Anima-Bild mit Illustrious nachbessern).</param>
    /// <param name="isTurbo">Prüft, ob ein Modell ein Turbo-Modell ist (<see cref="TurboModels.Lookup"/>). Ist <see cref="RefineTurboAuto"/> an
    /// und stehen Schritte bzw. CFG des Nachbesserns auf 0 (automatisch), werden dann <see cref="TurboModels.RefineSteps"/> Schritte und höchstens
    /// <see cref="TurboModels.RefineMaxCfg"/> CFG gesendet.</param>
    /// <param name="resultImage">Das fertige Bild als data-URL. Pflicht bei Inpaint-Ergebnissen (<see cref="Inpaint.IsInpaint"/>):
    /// deren Parameter zeigen auf das Bild vor der Bearbeitung und eine Maske – nachgebessert wird aber das ganze fertige Bild
    /// (Init-Bild = Ergebnis, Creativity 0, keine Maske), sonst arbeitet der Refiner nur im Maskenausschnitt.</param>
    public JsonObject BuildRefine(JsonObject sent, long seed, Func<string, string?>? familyOf = null, Func<string, bool>? isTurbo = null, string? resultImage = null)
    {
        var p = (JsonObject)sent.DeepClone();
        if (Inpaint.IsInpaint(sent))
        {
            if (resultImage == null) throw new InvalidOperationException("Zum Nachbessern eines bearbeiteten Bildes fehlt die Bilddatei.");
            foreach (var key in p.Select(kv => kv.Key).Where(k => k.StartsWith("mask") || k.StartsWith("posestudio") || k == "segmenttargetresolution").ToList()) p.Remove(key);
            p["initimage"] = resultImage;
            p["initimagecreativity"] = 0;
        }
        if (OwnSegmentModel(p["segmentmodel"], p["model"]?.ToString())) p.Remove("segmentmodel");   // hier lässt SwarmUI das ControlNet selbst weg, und ein eigenes Modell zum Nachbessern soll auch für die Bereiche gelten
        p["images"] = 1;
        p["seed"] = seed;
        p["refinercontrolpercentage"] = RefinerControl;
        p["refinerupscale"] = RefinerUpscale;
        p["refinermethod"] = string.IsNullOrWhiteSpace(RefinerMethod) ? "PostApply" : RefinerMethod;
        if (!string.IsNullOrWhiteSpace(RefinerUpscaleMethod)) p["refinerupscalemethod"] = RefinerUpscaleMethod;
        if (RefinerSteps > 0) p["refinersteps"] = RefinerSteps;
        if (RefinerCfg > 0) p["refinercfgscale"] = RefinerCfg;
        if (RefinerTiling) p["refinerdotiling"] = true; else p.Remove("refinerdotiling");
        if (RefineTurbo(sent, isTurbo))
        {
            if (RefinerSteps <= 0) p["refinersteps"] = TurboModels.RefineSteps;
            double cfg = p["cfgscale"] is JsonValue cv && cv.TryGetValue<double>(out var c) ? c : 7;
            if (RefinerCfg <= 0 && cfg > TurboModels.RefineMaxCfg) p["refinercfgscale"] = TurboModels.RefineMaxCfg;
        }
        if (!string.IsNullOrWhiteSpace(RefinerModel))
        {
            p["refinermodel"] = RefinerModel;
            string? baseFam = p["model"]?.ToString() is { } bm && familyOf != null ? familyOf(bm) : null;
            string? refFam = familyOf?.Invoke(RefinerModel);
            // andere Familie: deren zuletzt genutzte VAE (sonst die im Modell enthaltene) – die VAE des Bildes passt dann nicht
            if (refFam != null && refFam != "" && refFam != baseFam) p["refinervae"] = VaeByFamily.GetValueOrDefault(refFam) ?? AutoVae;
            // Der Encoder gilt für beide Durchgänge. Brauchen beide Familien einen eigenen, nimmt SwarmUI den üblichen
            if (refFam != null && refFam != "" && refFam != baseFam && HasEncoder(refFam))
            {
                string own = HasEncoder(baseFam) ? "" : EncoderFor(refFam, familyOf!(Model));
                if (own != "") p[EncoderKey] = own; else p.Remove(EncoderKey);
            }
        }
        return p;
    }

    /// <summary>Wird beim Nachbessern dieses Bildes die Turbo-Vorgabe genutzt (Turbo-Modell, Schritte oder CFG auf automatisch)?</summary>
    public bool RefineTurbo(JsonObject sent, Func<string, bool>? isTurbo)
    {
        if (!RefineTurboAuto || isTurbo == null || RefinerSteps > 0 && RefinerCfg > 0) return false;
        string model = !string.IsNullOrWhiteSpace(RefinerModel) ? RefinerModel : sent["model"]?.ToString() ?? "";
        return model != "" && isTurbo(model);
    }

    /// <summary>Kurztext für die Bildunterschrift, wenn die Turbo-Vorgabe greift.</summary>
    public string RefineTurboNote(JsonObject refineParams)
        => $", Turbo-Modell: {refineParams["refinersteps"]} Schritte" + (refineParams["refinercfgscale"] is { } c ? $", CFG {c}" : "");
}
