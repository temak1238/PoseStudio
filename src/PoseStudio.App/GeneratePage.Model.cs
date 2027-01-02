using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Reiter „Modell“: Modell, LoRAs mit Trigger-Wörtern, Größe, Seed und VAE.</summary>
internal sealed partial class GeneratePage
{
    private static string Short(string id) => Path.GetFileNameWithoutExtension(id);

    private Control Picture(string? url, double w, double h)
    {
        var img = new Image { Width = w, Height = h, Stretch = Stretch.UniformToFill }; if (url != null) _ = LoadAsync(img, _hub.WebAsync(url));
        var b = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Width = w, Height = h, Child = img }; b[!Border.BackgroundProperty] = Res("Field"); return b;
    }

    private void FillModel(Group g)
    {
        var m = _hub.Link.Model(S.Model); var pic = Picture(m?.PreviewUrl, 84, 104);
        var text = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = {
            new TextBlock { Text = S.Model == "" ? "Noch kein Modell gewählt" : Short(m?.Name ?? S.Model), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
            Kit.Text(m == null ? "" : $"{SwarmModel.FamilyLabel(m.Family)}{(m.Folder == "" ? "" : " · " + m.Folder)}", "dim"), Kit.Button("Modell wählen …", () => _host.Run(PickModelAsync)) } };
        Grid.SetColumn(text, 2); g.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,12,*"), Children = { pic, text } });
        g.Add(g.Bind.When(Kit.Button("Keine Verbindung: Server einstellen …", () => _host.Run(ShowServerAsync)), () => _hub.Link.Status == SwarmLink.State.Failed)); g.Bind.Refresh();
        if (m == null || !AnimaBlocks.IsAnima(m) || _hub.Link.Client is not { } c) return;
        string info = AnimaBlocks.Info(c.BlocksOf(m.Id), c.Detected(m) != null || S.ModelBlocks.ContainsKey(m.Id)); if (info != "") g.Add(Kit.Text(info, "dim"));
        if (!c.BlocksQueried(m)) _ = c.DetectBlocksAsync(m.Name).ContinueWith(_ => Dispatcher.UIThread.Post(() => { if (S.Model == m.Id) _model.Rebuild(); }));
    }

    private Tile ModelTile(SwarmModel m) => new(Short(m.Name), m.Folder == "" ? "Ohne Ordner" : m.Folder, m, _ => _hub.WebAsync(m.PreviewUrl)) { Hint = m.Title };

    private async Task PickModelAsync()
    {
        await _hub.Link.EnsureAsync();
        if (await _host.ShowAsync("Modell wählen", new TilePicker(_host, _hub.Link.Models.Select(ModelTile), 150, 190, _hub.Link.Model(S.Model)), true, ("Abbrechen", null)) is not SwarmModel m) return;
        string? note = null; Set(() => note = _hub.Link.UseModel(m)); Rebuild(_model, _params, _control, _figures); if (note != null) _host.Say(note, 8);
    }

    // ================================================================= LoRAs

    /// <summary>LoRAs dazu- und abwählen; gemeinsam für Bild und Refiner.</summary>
    private async Task PickLorasAsync(string title, List<SwarmLora> into, Group show)
    {
        await _hub.Link.EnsureAsync(); var all = _hub.Link.Loras;
        var chosen = new HashSet<object>(all.Where(l => into.Any(x => x.Name.Equals(l.Id, StringComparison.OrdinalIgnoreCase))));
        var tiles = all.Select(l => new Tile(l.Short, l.Folder == "" ? "Ohne Ordner" : l.Folder, l, _ => _hub.WebAsync(l.PreviewUrl)) { Hint = Short(l.Name) + (string.IsNullOrWhiteSpace(l.Trigger) ? "" : "\nTrigger: " + (l.Trigger.Length > 160 ? l.Trigger[..160] + " …" : l.Trigger)) });
        if (await _host.ShowAsync(title, new TilePicker(_host, tiles, 130, 160, many: chosen), true, ("Abbrechen", null), ("Fertig", true)) is not true) return;
        Set(() =>
        {
            into.RemoveAll(x => _hub.Link.Lora(x.Name) is { } l && !chosen.Contains(l));   // auf dem Server fehlende bleiben, bis man sie entfernt
            foreach (SwarmModel l in chosen) if (!into.Any(x => x.Name.Equals(l.Id, StringComparison.OrdinalIgnoreCase))) into.Add(new SwarmLora { Name = l.Id, Weight = 0.8, Trigger = true });
        });
        show.Rebuild();
    }

    private Control LoraRow(Group g, List<SwarmLora> list, SwarmLora l)
    {
        var info = _hub.Link.Lora(l.Name); var tags = S.TagChoice(l.Name)?.All() ?? [];
        var remove = Kit.Icon("clear", $"{l.Name} entfernen", () => { Set(() => { list.Remove(l); _all.OpenLoras.Remove(l.Name); }); Dispatcher.UIThread.Post(g.Rebuild); }); Grid.SetColumn(remove, 1);
        var name = new TextBlock { Text = info?.Short ?? Short(l.Name), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };
        var on = g.Bind.Switch("Trigger-Wörter in den Prompt", () => l.Trigger != false, v => Set(() => l.Trigger = v));
        var words = Kit.Button("", () => _host.Run(() => TriggerAsync(l, info, g))); words.HorizontalContentAlignment = HorizontalAlignment.Left;
        words.Content = new TextBlock { Text = tags.Count > 0 ? string.Join(", ", tags) : info != null && string.IsNullOrWhiteSpace(info.Trigger) ? "Keine hinterlegt – eigene eintragen …" : "Trigger-Wörter wählen …", TextTrimming = TextTrimming.CharacterEllipsis };
        // Zugeklappt nur Bild und Name; Antippen der Zeile zeigt die Einstellungen
        var more = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0), IsVisible = _all.OpenLoras.Contains(l.Name), Children = { g.Bind.Slider("Stärke", -1, 2, () => l.Weight, v => Set(() => l.Weight = v), unit: 0.05), on, g.Bind.When(words, () => l.Trigger != false) } };
        var arrow = new StrokeIcon { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }; var pic = Picture(info?.PreviewUrl, 44, 44); Grid.SetColumn(pic, 1); Grid.SetColumn(name, 2);
        var head = new Button { Classes = { "section" }, BorderThickness = new Thickness(0), Content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), Children = { arrow, pic, name } } }; AutomationProperties.SetName(head, "Einstellungen von " + (info?.Short ?? Short(l.Name)));
        void Fold() { arrow.Kind = more.IsVisible ? "down" : "right"; } Fold();
        head.Click += (_, _) => { more.IsVisible = !more.IsVisible; if (more.IsVisible) _all.OpenLoras.Add(l.Name); else _all.OpenLoras.Remove(l.Name); Fold(); };
        var body = new StackPanel { Children = { new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { head, remove } }, more } }; if (info == null && _hub.Link.Status == SwarmLink.State.Ready) body.Children.Insert(1, Kit.Text("Auf dem Server nicht gefunden.", "dim"));
        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(12, 8), Child = body }; card[!Border.BorderBrushProperty] = Res("Edge"); return card;
    }

    private void FillLoras(Group g)
    {
        foreach (var l in S.Loras) g.Add(LoraRow(g, S.Loras, l));
        if (S.Loras.Count == 0) g.Add(Kit.Text("Keine LoRA gewählt.", "dim"));
        g.Add(Kit.Button("LoRAs wählen …", () => _host.Run(() => PickLorasAsync("LoRAs wählen", S.Loras, _loras))));
    }

    /// <summary>Trigger-Wörter einer LoRA aus ihren Angaben wählen oder eigene eintragen; gilt überall, wo die LoRA benutzt wird.</summary>
    private async Task TriggerAsync(SwarmLora l, SwarmModel? info, Group show)
    {
        var choice = S.TagChoice(l.Name, true)!; var (tags, texts) = LoraTags.Parse(info?.Trigger);
        bool Has(string t) => choice.Tags.Contains(t, StringComparer.OrdinalIgnoreCase);
        // Früher gewählte Wörter behalten, auch wenn sie nicht mehr in den Angaben stehen
        var all = choice.Tags.Where(t => !tags.Contains(t, StringComparer.OrdinalIgnoreCase) && !texts.Contains(t, StringComparer.OrdinalIgnoreCase)).Concat(tags).ToList();
        var groups = BooruTags.Default is { } db && all.Count > 0 ? db.Group(all, texts.Count) : (Groups: [("", all)], Junk: []);
        var sum = Kit.Text(""); var box = new StackPanel { Spacing = 8 }; var buttons = new List<(string Tag, ToggleButton B)>();
        void Sum() => sum.Text = choice.All() is { Count: > 0 } a ? "Kommt in den Prompt: " + string.Join(", ", a) : "Nichts gewählt.";
        ToggleButton Word(string t)
        {
            var b = new ToggleButton { Content = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6) }, IsChecked = Has(t), Classes = { "tag" } }; AutomationProperties.SetName(b, t);
            b.IsCheckedChanged += (_, _) => { choice.Tags.RemoveAll(x => x.Equals(t, StringComparison.OrdinalIgnoreCase)); if (b.IsChecked == true) choice.Tags.Add(t); Sum(); };
            buttons.Add((t, b)); return b;
        }
        void Part(string title, IEnumerable<string> words) { var w = new WrapPanel(); foreach (var t in words) w.Children.Add(Word(t)); if (w.Children.Count == 0) return; if (title != "") box.Children.Add(Kit.Text(title, "dim")); box.Children.Add(w); }
        foreach (var (title, words) in groups.Groups) Part(title, words);
        Part("Übrige Wörter", groups.Junk); Part("Ganze Beschreibungen", texts);
        var search = new TextBox { PlaceholderText = "Suchen", MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center, IsVisible = buttons.Count > 30 }; search.TextChanged += (_, _) => { foreach (var (t, b) in buttons) b.IsVisible = t.Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase); };
        var own = new TextBox { Text = choice.Own, PlaceholderText = "kommagetrennt, z. B. golden jewelry, veil", MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center }; own.TextChanged += (_, _) => { choice.Own = (own.Text ?? "").Trim(); Sum(); };
        void Only(Func<int, bool> on) { for (int i = 0; i < buttons.Count; i++) buttons[i].B.IsChecked = on(i); }
        Sum();
        await _host.ShowAsync(info?.Short ?? Short(l.Name), new StackPanel { Spacing = 12, Children = { sum, Kit.Labeled("Eigene Wörter", own), Kit.Tiles(3, Kit.Button("Alle", () => Only(_ => true)), Kit.Button("Nur das erste", () => Only(i => i == 0)), Kit.Button("Keine", () => Only(_ => false))), search, box } }, true, ("Fertig", true));
        Set(() => { }); show.Rebuild();
    }

    // ================================================================= Werte

    private static readonly int[] Sides = [512, 640, 768, 832, 896, 1024, 1152, 1280, 1408, 1536, 1792, 2048];

    private static string Usual(string value) => value == "" ? "Standard" : $"Standard ({value})";

    private void FillParams(Group g)
    {
        var size = Kit.Text("", "dim"); g.Bind.OnRefresh(() => { var (w, h) = _hub.Size(); size.Text = $"Ausgabe: {w} × {h} Pixel" + (_all.Source == GenSource.Scene ? ", Format wie die Ansicht im Bereich Posieren" : ""); });
        var formats = AspectFormat.All.Where(f => !f.IsCustom && !f.Fixed).ToArray(); int[] sides = [.. Sides.Append(S.SideLength).Distinct().Order()];
        var seed = g.Bind.Text("Seed", () => S.Seed < 0 ? "" : S.Seed.ToString(), v => Set(() => S.Seed = long.TryParse(v.Trim(), out var n) && n >= 0 ? n : -1), 1, "zufällig"); var dice = Kit.Button("Zufall", () => { Set(() => S.Seed = -1); seed.Text = ""; }); Grid.SetColumn(dice, 2);
        g.Add(g.Bind.When(Kit.Labeled("Bildformat", g.Bind.Combo("Bildformat", formats.Select(f => f.Name), () => Math.Max(0, Array.FindIndex(formats, f => f.Key == _all.GenFormat)), i => Set(() => _all.GenFormat = formats[i].Key))), () => _all.Source == GenSource.PromptOnly),
            Kit.Labeled("Bildgröße (Seitenlänge bei quadratischem Bild)", g.Bind.Combo("Bildgröße", sides.Select(x => x.ToString()), () => Math.Max(0, Array.IndexOf(sides, S.SideLength)), i => Set(() => S.SideLength = sides[i]))), size,
            Kit.Labeled("Seed", new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto"), Children = { seed, dice } }),
            g.Bind.Slider("Schritte (0 = Standard" + (_all.DefaultSteps > 0 ? $": {_all.DefaultSteps})" : ")"), 0, 150, () => S.Steps, v => Set(() => S.Steps = (int)v), 60), g.Bind.Slider("CFG (0 = Standard" + (_all.DefaultCfg > 0 ? $": {GenRequest.F(_all.DefaultCfg)})" : ")"), 0, 30, () => S.Cfg, v => Set(() => S.Cfg = v), 15, unit: 0.5),
            Kit.Labeled("Sampler", g.Bind.Pick("Sampler", () => _hub.Link.Values("sampler"), () => S.Sampler, v => Set(() => S.Sampler = v), Usual(_all.DefaultSampler))), Kit.Labeled("Scheduler", g.Bind.Pick("Scheduler", () => _hub.Link.Values("scheduler"), () => S.Scheduler, v => Set(() => S.Scheduler = v), Usual(_all.DefaultScheduler))),
            Kit.Labeled("VAE", g.Bind.Pick("VAE", () => _hub.Link.Vaes, () => S.Vae, v => Set(() => S.Vae = v), "Standard")), Kit.Text("VAE „None“ nimmt die im Modell enthaltene, richtig für Illustrious und SDXL. Die Wahl wird je Modellfamilie gemerkt.", "dim"),
            g.Bind.When(new StackPanel { Spacing = 14, Children = { Kit.Labeled("Text-Encoder", g.Bind.Pick("Text-Encoder", () => _hub.Link.Encoders, () => S.TextEncoder, v => Set(() => S.TextEncoder = v), "Standard")),
                Kit.Text("Liest deinen Prompt. „Standard“ nimmt den üblichen zum Modell. Ein anderer muss zur Modellfamilie passen, und derselbe Seed ergibt damit ein anderes Bild.", "dim") } }, () => S.TextEncoder != "" || SwarmSettings.HasEncoder(_hub.Link.FamilyOf(S.Model))));
        g.Bind.Refresh();
    }
}
