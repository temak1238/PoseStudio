using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Reiter „Prompt“: Texte, Prompt je Figur, Profile und Übernahme aus der Historie.</summary>
internal sealed partial class GeneratePage
{
    private Control Tags(TextBox box) => new TagInput(box, () => S.TagSuggest);

    /// <summary>Feld mit Lupe und, solange etwas drinsteht, ✕ zum Entfernen.</summary>
    private Control Finder(Group g, Control field, bool artist, Func<string> text)
    {
        string what = artist ? "Künstler" : "Charakter"; var find = Kit.Icon("search", what + " suchen", () => _host.Run(() => FindAsync(artist))); var clear = Kit.Icon("clear", what + " entfernen", () => { Remove(artist); g.Bind.Refresh(); });
        g.Bind.OnRefresh(() => clear.IsVisible = text().Trim() != "");
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 0, 0, 0), Children = { clear, find } }; Grid.SetColumn(right, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { field, right } };
    }

    private TextHistory? _promptHistory;

    private void FillPrompt(Group g)
    {
        var prompt = g.Bind.Text("Prompt", () => S.Prompt, v => Set(() => S.Prompt = v), 6, "Szene, Pose, Kleidung …");
        prompt.LostFocus += (_, _) => { if (S.TakeSegmentsFromPrompt(true)) _hub.Replace(() => { }); };   // eingefügte <segment:…> werden zu Refinern
        g.Add(Heading("Englische Tags oder Sätze", new UndoBar(prompt, _promptHistory ??= new TextHistory(S.Prompt), "Prompt")), Tags(prompt), Kit.Tiles(2, Kit.Button("Verbessern …", () => _host.Run(() => AssistAsync())), Kit.Button("Bild → Prompt …", () => _host.Run(DescribeAsync))));
        g.Bind.Refresh();
    }

    private static Control Heading(string label, Control right) { var t = Kit.Text(label); t.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(right, 1); return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { t, right } }; }

    private void FillCharacter(Group g)
    {
        var summary = Kit.Button("", () => _host.Run(CharacterTagsAsync)); summary.HorizontalContentAlignment = HorizontalAlignment.Left;
        var character = g.Bind.Text("Charakter", () => S.Character, v => Set(() => S.Character = v), 1, "z. B. frieren, sousou no frieren");
        character.LostFocus += (_, _) => Set(S.CharacterEdited);
        g.Bind.OnRefresh(() =>
        {
            summary.IsVisible = (S.CharacterTags.Count > 0 || S.CharacterTrigger != "") && CharacterChips.List(S.Character, S.CharacterTrigger, S.CharacterTags).Any(c => !c.Fixed);
            if (summary.IsVisible) summary.Content = new TextBlock { Text = CharacterChips.Summary(S.Character, S.CharacterTrigger, S.CharacterTags), TextTrimming = TextTrimming.CharacterEllipsis };
        });
        g.Add(Kit.Labeled("Charakter (steht vor dem Prompt)", Finder(g, Tags(character), false, () => S.Character)), summary, Kit.Labeled("Stil oder Künstler", Finder(g, Tags(g.Bind.Text("Stil", () => S.Style, v => Set(() => S.Style = v))), true, () => S.Style)));
        g.Bind.Refresh();
    }

    private void FillNegative(Group g)
    {
        g.Add(Tags(g.Bind.Text("Negativ-Prompt", () => S.Negative, v => Set(() => S.Negative = v), 3, "Was nicht ins Bild soll")), g.Bind.Switch("Tag-Vorschläge beim Tippen (Danbooru)", () => S.TagSuggest, v => Set(() => S.TagSuggest = v)));
        g.Bind.Refresh();
    }

    private async Task CharacterTagsAsync()
    {
        var wrap = new WrapPanel(); var text = Kit.Text("");
        void Fill()
        {
            wrap.Children.Clear(); text.Text = S.Character;
            foreach (var (tag, on, set) in CharacterChips.List(S.Character, S.CharacterTrigger, S.CharacterTags))
            {
                var b = new Avalonia.Controls.Primitives.ToggleButton { Content = tag, IsChecked = on, IsEnabled = !set, Classes = { "tag" } };
                b.Click += (_, _) => { S.ToggleCharacterTag(tag); Fill(); }; wrap.Children.Add(b);
            }
        }
        Fill();
        await _host.ShowAsync("Merkmale des Charakters", new StackPanel { Spacing = 14, Children = { Kit.Text("Antippen nimmt ein Merkmal dazu oder heraus. Name und Serie bleiben immer.", "dim"), wrap, text } }, false, ("Fertig", true));
        Set(() => { });
    }

    // ================================================================= Prompt je Figur

    private void FillFigures(Group g)
    {
        int n = _hub.Scene.Figures.Count;
        if (_figureSection != null) _figureSection.IsVisible = _all.Source == GenSource.Scene && n >= 2;   // sonst gibt es hier nichts einzustellen
        if (_all.Source != GenSource.Scene || n < 2) return;
        bool sentences = FigureRegions.ModeFor(_hub.Link.FamilyOf(S.Model)) == FigureRegions.Mode.Sentences;
        void Again(Action change) { Set(change); Avalonia.Threading.Dispatcher.UIThread.Post(_figures.Rebuild); }
        g.Add(g.Bind.Switch($"Eigener Prompt je Figur ({n} Figuren)", () => S.Regional, v => Again(() => S.Regional = v)));
        if (!S.Regional) return;
        g.Add(Kit.Text((sentences ? "Dieses Modell bekommt Ortssätze („On the left: …“)." : "Jede Figur bekommt ihren Bildbereich.") + " Der Prompt oben beschreibt Szene und Stil. Leere Figuren bleiben unbeachtet.", "dim"));
        if (_hub.Link.Yolos.Count > 0 && SwarmSettings.PersonYolo == null) g.Add(Kit.Text("Zum Nachbessern je Figur fehlt auf dem Server ein YOLO-Personenmodell, z. B. person_yolov8s-seg.pt.", "dim"));
        if (!sentences && !S.SameCharacter) g.Add(g.Bind.Slider("Stärke der Bereiche", 0, 1, () => S.RegionStrength, v => Set(() => S.RegionStrength = v), unit: 0.05));
        g.Add(g.Bind.Switch("Gleicher Charakter (Character Sheet)", () => S.SameCharacter, v => Again(() => S.SameCharacter = v)));
        if (S.SameCharacter) g.Add(Kit.Text("Charakter und Aussehen stehen oben und gelten für alle. Je Figur kommen Ansicht und Zusatz dazu.", "dim"), g.Bind.Switch("Ansicht je Figur aus der Szene (von vorne, seitlich, von hinten)", () => S.SheetViews, v => Set(() => S.SheetViews = v)));
        for (int i = 0; i < n; i++)
        {
            var f = S.FigurePromptAt(i); string name = $"Figur {i + 1}";
            if (S.SameCharacter) { g.Add(Kit.Labeled(name, Tags(g.Bind.Text("Zusatz " + name, () => f.SheetText, v => Set(() => f.SheetText = v), 1, "z. B. arms crossed, smile")))); continue; }
            var refine = g.Bind.Slider("Stärke", 0.2, 0.8, () => f.Refine > 0 ? f.Refine : 0.45, v => Set(() => { if (f.Refine > 0) f.Refine = v; }), unit: 0.05);
            g.Add(new Section(_all, "Gen/Figuren", name,
                Kit.Labeled("Charakter", Tags(g.Bind.Text("Charakter " + name, () => f.Character, v => Set(() => { f.Character = v; if (f.CharacterTrigger != "" && !v.Contains(f.CharacterTrigger, StringComparison.OrdinalIgnoreCase)) f.CharacterTrigger = ""; })))),
                Kit.Labeled("Prompt", Tags(g.Bind.Text("Prompt " + name, () => f.Text, v => Set(() => f.Text = v), 3, "Haare, Kleidung, Ausdruck …"))),
                g.Bind.Switch("Diese Figur nachbessern", () => f.Refine > 0, v => Set(() => f.Refine = v ? 0.45 : 0)), g.Bind.When(refine, () => f.Refine > 0),
                g.Bind.When(Kit.Labeled("Prompt dafür (leer = wie oben)", g.Bind.Text("Nachbessern " + name, () => f.RefineText, v => Set(() => f.RefineText = v))), () => f.Refine > 0)));
        }
    }

    // ================================================================= Profile und Übernahme

    private string _profile = "";

    private void FillProfiles(Group g)
    {
        var delete = Kit.Button("Löschen", () => _host.Run(async () =>
        {
            if (_profile == "" || !await _host.ConfirmAsync("Profil löschen", $"Das Profil „{_profile}“ wird gelöscht. Deine aktuellen Einstellungen bleiben.", "Löschen")) return;
            S.Profiles.Remove(_profile); _profile = ""; Set(() => { }); _profiles.Rebuild();
        })); delete.IsEnabled = _profile != "";
        g.Add(g.Bind.Pick("Profil", () => S.Profiles.Keys.OrderBy(k => k, StringComparer.CurrentCultureIgnoreCase), () => _profile, v => { _profile = v; if (S.Profiles.TryGetValue(v, out var p)) Avalonia.Threading.Dispatcher.UIThread.Post(() => _hub.Replace(() => S.ApplyProfile(p))); }, "Profil wählen …"),
            Kit.Tiles(2, Kit.Button("Speichern …", () => _host.Run(async () =>
            {
                if (await _host.AskAsync("Profil speichern", "Name", _profile == "" ? "Mein Profil" : _profile, "Speichern") is not { } name) return;
                if (S.Profiles.ContainsKey(name) && !await _host.ConfirmAsync("Profil ersetzen", $"Es gibt schon ein Profil „{name}“.", "Ersetzen")) return;
                S.Profiles[name] = S.CloneProfile(); _profile = name; Set(() => { }); _profiles.Rebuild(); _host.Say($"Profil „{name}“ gespeichert.");
            })), delete),
            Kit.Button("Aus der SwarmUI-Historie …", () => _host.Run(HistoryAsync)),
            Kit.Button("Aus dem heutigen Programm …", () => _host.Run(ImportAsync)));
        if (S.Base is { Count: > 0 } b) g.Add(Kit.Text($"Zusätzlich aus einem Bild übernommen: {string.Join(", ", b.Select(x => x.Key).Take(6))}{(b.Count > 6 ? " …" : "")}", "dim"), Kit.Button("Diese Zusätze entfernen", () => _hub.Replace(() => S.Base = null)));
    }

    private async Task HistoryAsync()
    {
        var c = await _hub.Link.EnsureAsync(); _host.Say("Historie wird geladen …", 30);
        var list = (await c.ListHistoryAsync(300)).Where(h => h.Params != null).ToList(); _host.Say("");
        if (list.Count == 0) { await _host.MessageAsync("Historie", "SwarmUI hat keine Bilder mit gespeicherten Einstellungen."); return; }
        var only = Kit.Switch("Nur Prompt und Negativ-Prompt übernehmen", S.HistoryPromptsOnly, v => S.HistoryPromptsOnly = v); DockPanel.SetDock(only, Dock.Bottom); only.Margin = new Thickness(0, 10, 0, 0);
        var picker = new TilePicker(_host, list.Select(h => new Tile(Path.GetFileNameWithoutExtension(h.Params!["model"]?.ToString() ?? "Ohne Modell"), h.Params!["model"]?.ToString() ?? "Ohne Modell", h, _ => _hub.WebAsync(h.PreviewUrl)) { Hint = h.OriginalPrompt ?? h.Params!["prompt"]?.ToString() }), 150, 190);
        picker.Children.Insert(0, only);
        if (await _host.ShowAsync("Einstellungen übernehmen", picker, true, ("Abbrechen", null)) is SwarmHistoryImage pick) Use(pick.Params!, pick.OriginalPrompt, S.HistoryPromptsOnly);
    }

    /// <summary>Einstellungen eines Bildes übernehmen.</summary>
    public void Use(JsonObject p, string? prompt, bool promptsOnly)
    {
        _hub.Replace(() => { if (promptsOnly) S.ImportPromptsFrom(p, prompt); else S.ImportFrom(p, prompt); });
        _host.Say(promptsOnly ? "Prompts übernommen." : "Einstellungen übernommen.");
    }

    private async Task ImportAsync()
    {
        if (await _host.PickFileAsync("settings.json oder Sicherung der Swarm-App", new FilePickerFileType("Einstellungen (.json)") { Patterns = ["*.json"], MimeTypes = ["application/json", "application/octet-stream"] }) is not { } f) return;
        SwarmSettings? got; try { got = SwarmHub.Parse(System.Text.Encoding.UTF8.GetString(f.Data)); } catch (System.Text.Json.JsonException) { got = null; }
        if (got == null) throw new InvalidDataException($"„{f.Name}“ enthält keine Einstellungen von Pose Studio.");
        if (!await _host.ConfirmAsync("Einstellungen ersetzen", "Server, Profile, Prompt und alle Werte zum Generieren werden durch die Datei ersetzt.", "Ersetzen")) return;
        _hub.Replace(() => { _all.Swarm = got; got.MigrateTriggers(); }); await ConnectAsync(false);
    }
}
