using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Reiter „Vorlage“ (Quelle, Init-Bild, ControlNet) und „Feinschliff“ (Refiner, Nachbessern).</summary>
internal sealed partial class GeneratePage
{
    private static readonly string[] SceneLooks = ["Wie in der Ansicht", "Normal", "Cel-Shading", "2D flach", "Strichzeichnung"];
    private static readonly string[] Kinds = SwarmSettings.ImageControlKinds.Select(k => k.Name).ToArray();

    /// <summary>Bildfeld mit Vorschau und Auswahl; das Bild wird in den Datenordner kopiert.</summary>
    private Control ImageField(string label, string? file, Action<string?> set, Group show, bool clear = false)
    {
        var p = new StackPanel { Spacing = 8 };
        if (file != null && File.Exists(file)) { var img = new Image { MaxHeight = 170, Stretch = Stretch.Uniform }; p.Children.Add(img); _ = LoadAsync(img, Task.Run<byte[]?>(() => { var d = Images.Decode(File.ReadAllBytes(file), 500, false); return Images.Encode(d.Data, d.Width, d.Height, false, 88); })); }
        p.Children.Add(Kit.Button(file == null ? label + " wählen …" : "Anderes Bild …", () => _host.Run(async () => { if (await _host.PickFileAsync(label, FilePickerFileTypes.ImageAll) is not { } f) return; string path = _hub.Import(f.Data); Set(() => set(path)); show.Rebuild(); })));
        if (clear && file != null) p.Children.Add(Kit.Button("Bild entfernen", () => { Set(() => set(null)); Dispatcher.UIThread.Post(show.Rebuild); }));
        return p;
    }

    /// <summary>Ergebnis als eigenes Bild benutzen.</summary>
    public void UseImage(string file) { string path = _hub.Import(File.ReadAllBytes(file)); Set(() => { _all.SourceImage = path; _all.Source = GenSource.Image; }); Rebuild(_source, _init, _control, _figures); _tabs.Select("Vorlage"); }

    private void FillSource(Group g)
    {
        g.Add(g.Bind.Chips("Quelle", ["Szene", "Eigenes Bild", "Nur Prompt"], 3, () => (int)_all.Source, i => { Set(() => _all.Source = (GenSource)i); Dispatcher.UIThread.Post(() => Rebuild(_source, _init, _control, _figures)); }),
            Kit.Text(_all.Source switch { GenSource.Scene => "Pose, Format und Kulisse kommen direkt aus dem Bereich Posieren.", GenSource.Image => "Dein Bild gibt Format und Inhalt vor.", _ => "Es zählt nur der Prompt. Das Format wählst du unter Modell → Werte." }, "dim"));
        if (_all.Source == GenSource.Image) g.Add(ImageField("Bild", _all.SourceImage, f => _all.SourceImage = f, g));
    }

    private void FillInit(Group g)
    {
        if (_all.Source == GenSource.PromptOnly) { g.Add(Kit.Text("Ohne Quelle gibt es kein Init-Bild.", "dim")); return; }
        bool scene = _all.Source == GenSource.Scene; bool On() => S.UseInitImage;
        g.Add(g.Bind.Switch(scene ? "Szene als Init-Bild mitschicken" : "Bild als Init-Bild mitschicken", On, v => Set(() => S.UseInitImage = v)),
            g.Bind.When(Kit.Text("Aus: Die Pose kommt allein über ControlNet, Stil und Kleidung sind frei.", "dim"), () => !On()));
        var on = new StackPanel { Spacing = 14 }; g.Add(g.Bind.When(on, On));
        on.Children.Add(g.Bind.Slider("Creativity (höher = freier)", 0, 1, () => S.Creativity, v => Set(() => S.Creativity = v), unit: 0.05));
        bool Own() => !scene || S.InitFromFile;
        if (scene)
        {
            on.Children.Add(g.Bind.Chips("Init-Bild", ["Aus der Szene", "Eigenes Bild"], 2, () => S.InitFromFile ? 1 : 0, i => { Set(() => S.InitFromFile = i == 1); Dispatcher.UIThread.Post(g.Rebuild); }));
            if (S.InitFromFile) on.Children.AddRange([ImageField("Init-Bild", File.Exists(S.InitFile) ? S.InitFile : null, f => S.InitFile = f ?? "", g), Kit.Text("Die Pose kommt dann über ControlNet aus der Szene. Weicht das Format ab, wird das Bild mittig zugeschnitten.", "dim")]);
            else on.Children.Add(Kit.Labeled("Darstellung", g.Bind.Combo("Darstellung des Init-Bilds", SceneLooks, () => Math.Clamp(S.Look, -1, 3) + 1, i => Set(() => S.Look = i - 1))));
        }
        void Noise(string name, Func<double> get, Action<double> set, Func<int> grain, Action<int> setGrain) => on.Children.AddRange([g.Bind.Slider("Rauschen " + name, 0, 1, get, v => Set(() => set(v)), unit: 0.05), g.Bind.When(g.Bind.Slider("Körnung " + name + " in Pixeln", 1, 64, () => grain(), v => Set(() => setGrain((int)v))), () => get() > 0)]);
        if (Own()) Noise("im Bild", () => S.InitFileNoise, v => S.InitFileNoise = v, () => S.InitFileNoiseGrain, v => S.InitFileNoiseGrain = v);
        else { Noise("im Hintergrund", () => S.InitNoise, v => { S.InitNoiseFloor = S.FloorNoise; S.InitNoise = v; }, () => S.InitNoiseGrain, v => S.InitNoiseGrain = v); Noise("auf dem Boden", () => S.FloorNoise, v => S.InitNoiseFloor = v, () => S.InitNoiseFloorGrain, v => S.InitNoiseFloorGrain = v); }
        on.Children.AddRange([g.Bind.When(g.Bind.Switch("Rauschen nur schwarz-weiß", () => S.InitNoiseMono, v => Set(() => S.InitNoiseMono = v)), () => Own() ? S.InitFileNoise > 0 : S.InitNoiseSettings().Active), Kit.Text("Rauschen gibt SwarmUI mehr Freiheit für eigene Ideen. Die Figuren der Szene bleiben frei davon.", "dim")]);
    }

    private void FillControl(Group g)
    {
        if (_all.Source == GenSource.PromptOnly) { g.Add(Kit.Text("Ohne Quelle gibt es kein Steuerbild.", "dim")); return; }
        bool scene = _all.Source == GenSource.Scene; bool On() => scene ? S.UseControlNet : S.ImageUseControlNet; IReadOnlyList<string> Nets() => _hub.Link.ControlNetsFor(S.Model);
        g.Add(g.Bind.Switch("ControlNet mitschicken", On, v => Set(() => { if (scene) S.UseControlNet = v; else { S.ImageUseControlNet = v; if (v && S.ImageControlModel == "") S.ImageControlModel = SwarmSettings.SuggestImageControlModel(S.ImageControlKind, Nets()) ?? ""; } })));
        var on = new StackPanel { Spacing = 14 }; g.Add(g.Bind.When(on, On));
        if (scene)
        {
            on.Children.Add(Kit.Labeled("Art", g.Bind.Combo("Art des Steuerbilds", ["3D-Pose (anima_3dpose)", "Regionen (anima_regional)", .. Kinds], () => S.ControlFromImage ? 2 + Math.Clamp(S.TemplateControlKind, 0, Kinds.Length - 1) : S.ControlRegions ? 1 : 0, i =>
            {
                Set(() => { S.ControlFromImage = i >= 2; S.ControlRegions = i == 1; if (i >= 2) S.TemplateControlKind = i - 2; if ((i >= 2 ? SwarmSettings.SuggestImageControlModel(i - 2, Nets()) : Nets().FirstOrDefault(n => n.Contains(i == 1 ? "regional" : "3dpose", StringComparison.OrdinalIgnoreCase))) is { } fit) S.ControlModel = fit; });
                Dispatcher.UIThread.Post(g.Rebuild);
            })));
            if (S.ControlFromImage) on.Children.AddRange([Kit.Text("SwarmUI macht aus dem Bild zuerst Linien, Skizze, Tiefe oder ein Skelett. Ohne eigenes Bild nimmt Pose Studio die Szene.", "dim"), ImageField("Eigenes Steuerbild", S.ControlFile is { } f && File.Exists(f) ? f : null, x => S.ControlFile = x, g, true)]);
        }
        else on.Children.Add(Kit.Labeled("Art", g.Bind.Combo("Art des Steuerbilds", Kinds, () => Math.Clamp(S.ImageControlKind, 0, Kinds.Length - 1), i => Set(() => { S.ImageControlKind = i; if (SwarmSettings.SuggestImageControlModel(i, Nets()) is { } fit) S.ImageControlModel = fit; }))));
        on.Children.AddRange([Kit.Labeled("Modell", g.Bind.Pick("ControlNet-Modell", Nets, () => scene ? S.ControlModel : S.ImageControlModel, v => Set(() => { if (scene) S.ControlModel = v; else S.ImageControlModel = v; }), "Keins")),
            g.Bind.When(Kit.Text("Zum gewählten Modell ist kein passendes ControlNet installiert.", "dim"), () => _hub.Link.Status == SwarmLink.State.Ready && Nets().Count == 0),
            g.Bind.Slider("Stärke", 0, 2, () => S.ControlStrength, v => Set(() => S.ControlStrength = v), unit: 0.05), g.Bind.Slider("Beginn", 0, 1, () => S.ControlStart, v => Set(() => S.ControlStart = v), unit: 0.05), g.Bind.Slider("Ende", 0, 1, () => S.ControlEnd, v => Set(() => S.ControlEnd = v), unit: 0.05)]);
    }

    // ================================================================= Refiner für Bereiche

    private const string OwnTarget = "Eigenes Ziel …", OwnRefiner = "Eigener …";

    private void FillSegments(Group g)
    {
        void Again(Action change) { Set(change); Dispatcher.UIThread.Post(g.Rebuild); }
        g.Add(Kit.Text("Jeder Eintrag sucht seinen Bereich im fertigen Bild und malt ihn mit eigenem Prompt neu.", "dim"));
        foreach (var r in S.Segments.ToList())
        {
            var targets = SegmentRefiners.TargetChoices(r.Name, r.Target, _hub.Link.Yolos, S.AllSegmentPresets());
            var target = g.Bind.Combo("Ziel", targets.Select(t => t.Label).Append(OwnTarget), () => targets.FindIndex(t => t.Target.Equals(r.Target, StringComparison.OrdinalIgnoreCase)), i => _host.Run(async () =>
            {
                string? to = i < targets.Count ? targets[i].Target : await _host.AskAsync("Eigenes Ziel", "Englischer Begriff (z. B. feet) oder yolo-datei.pt", r.IsYolo ? "" : r.Target, "Übernehmen");
                if (to != null && !to.Equals(r.Target, StringComparison.OrdinalIgnoreCase)) { bool was = r.IsYolo; r.Target = to; if (was != r.IsYolo) r.Threshold = r.IsYolo ? SegmentRefiners.YoloThreshold : SegmentRefiners.ClipThreshold; }
                Again(() => { });
            }));
            var loras = new StackPanel { Spacing = 10 }; foreach (var l in r.Loras) loras.Children.Add(LoraRow(g, r.Loras, l));
            g.Add(new Section(_all, "Gen/Refiner", r.Name == "" ? "Ohne Namen" : r.Name, g.Bind.Switch("Eingeschaltet", () => r.Enabled, v => Set(() => r.Enabled = v)), Kit.Labeled("Name", g.Bind.Text("Name", () => r.Name, v => Set(() => r.Name = v))), Kit.Labeled("Sucht", target),
                Kit.Labeled("Prompt", Tags(g.Bind.Text("Prompt " + r.Name, () => r.Prompt, v => Set(() => r.Prompt = v), 2, "z. B. detailed face, blush"))), g.Bind.Switch("Charakter mitgeben (Name, Serie, Haare, Augen)", () => r.WithCharacter, v => Set(() => r.WithCharacter = v)),
                g.Bind.Slider("Kreativität", 0, 1, () => r.Creativity, v => Set(() => r.Creativity = v), unit: 0.05), g.Bind.Slider("Schwelle der Erkennung", 0, 1, () => r.Threshold, v => Set(() => r.Threshold = v), unit: 0.05),
                loras, Kit.Button("LoRAs nur für diesen Bereich …", () => _host.Run(() => PickLorasAsync("LoRAs für " + r.Name, r.Loras, _segments))),
                Kit.Tiles(2, Kit.Button("Als Vorlage merken", () => _host.Run(async () =>
                {
                    if (string.IsNullOrWhiteSpace(r.Name) || string.IsNullOrWhiteSpace(r.Target)) { await _host.MessageAsync("Als Vorlage merken", "Dafür braucht der Eintrag einen Namen und ein Ziel."); return; }
                    Again(() => { S.CustomSegments.RemoveAll(c => c.Name.Equals(r.Name, StringComparison.OrdinalIgnoreCase)); S.CustomSegments.Add(r.Clone()); }); _host.Say($"„{r.Name}“ steht jetzt unter „Hinzufügen“.");
                })), Kit.Button("Entfernen", () => Again(() => S.Segments.Remove(r))))));
        }
        string[] names = [.. S.AllSegmentPresets().Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase), OwnRefiner];
        var add = g.Bind.Combo("Hinzufügen", names, () => -1, i => Again(() =>
        {
            var custom = S.CustomSegments.FirstOrDefault(c => c.Name == names[i])?.Clone(); if (custom != null) custom.Enabled = true;
            S.Segments.Add(names[i] == OwnRefiner ? new SegmentRefiner { Name = "Eigener", Creativity = 0.45, Threshold = SegmentRefiners.ClipThreshold } : custom ?? SegmentRefiners.FromPreset(SegmentRefiners.Presets.First(p => p.Name == names[i]), _hub.Link.Yolos));
        })); add.PlaceholderText = "Hinzufügen …"; g.Add(add);
        if (S.CustomSegments.Count > 0) { var del = g.Bind.Combo("Eigene Vorlage löschen", S.CustomSegments.Select(c => c.Name).ToArray(), () => -1, i => _host.Run(async () => { string n = S.CustomSegments[i].Name; if (await _host.ConfirmAsync("Vorlage löschen", $"Die eigene Vorlage „{n}“ wird gelöscht.", "Löschen")) S.CustomSegments.RemoveAll(c => c.Name == n); Again(() => { }); })); del.PlaceholderText = "Eigene Vorlage löschen …"; g.Add(del); }
    }

    // ================================================================= Nachbessern

    private void FillRefine(Group g) => g.Add(Kit.Text("Gilt für den Knopf „Nachbessern“ an einem Ergebnis: dasselbe Bild noch einmal, verfeinert und größer.", "dim"),
        g.Bind.Slider("Hochskalieren ×", 1, 4, () => S.RefinerUpscale, v => Set(() => S.RefinerUpscale = v), unit: 0.05), g.Bind.Slider("Anteil des Refiners", 0, 1, () => S.RefinerControl, v => Set(() => S.RefinerControl = v), unit: 0.05),
        Kit.Labeled("Modell", g.Bind.Pick("Modell zum Nachbessern", () => _hub.Link.Models.Select(m => m.Id), () => S.RefinerModel, v => Set(() => S.RefinerModel = v), "Wie das Bild")),
        Kit.Labeled("Hochskalieren mit", g.Bind.Pick("Hochskalieren mit", () => _hub.Link.Values("refinerupscalemethod"), () => S.RefinerUpscaleMethod, v => Set(() => S.RefinerUpscaleMethod = v), "Standard")),
        Kit.Labeled("Methode", g.Bind.Pick("Methode", () => _hub.Link.Values("refinermethod"), () => S.RefinerMethod, v => Set(() => S.RefinerMethod = v), "Standard")),
        g.Bind.Slider("Schritte (0 = wie das Bild)", 0, 100, () => S.RefinerSteps, v => Set(() => S.RefinerSteps = (int)v), 60), g.Bind.Slider("CFG (0 = wie das Bild)", 0, 30, () => S.RefinerCfg, v => Set(() => S.RefinerCfg = v), 15, unit: 0.5),
        g.Bind.Switch("In Kacheln nachbessern", () => S.RefinerTiling, v => Set(() => S.RefinerTiling = v)), Kit.Text("Gegen ein feines Raster im Bild, meist auch schneller.", "dim"),
        g.Bind.Switch("Turbo-Modelle mit wenigen Schritten", () => S.RefineTurboAuto, v => Set(() => S.RefineTurboAuto = v)), Kit.Text("Stehen Schritte und CFG auf 0: 8 Schritte und höchstens CFG 3.", "dim"));
}
