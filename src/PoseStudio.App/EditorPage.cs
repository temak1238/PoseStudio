using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Zuletzt benutzte Werte des Bearbeiters.</summary>
public sealed class EditSettings
{
    public double Brush { get; set; } = 64;
    public double Strength { get; set; } = 0.75;
    public double Context { get; set; } = 2;
    public bool Prepend { get; set; } = true;
    public int Variants { get; set; } = 1;
    public bool NoPeople { get; set; } = true;
}

/// <summary>Bereiche eines fertigen Bildes neu zeichnen lassen, das Bild erweitern oder ein anderes einfügen. Füllt die ganze App;
/// die Aufträge laufen über die normale Warteschlange, Ergebnisse erscheinen auch hier zum Weiterarbeiten.</summary>
internal sealed class EditorPage : UserControl, IGuarded
{
    private static readonly string[] Swatches = ["#E53935", "#FB8C00", "#FDD835", "#43A047", "#1E88E5", "#8E24AA", "#F48FB1", "#8D6E63", "#FFFFFF", "#212121"];
    private readonly SwarmHub _hub;
    private readonly IHost _host;
    private readonly JsonObject _base;
    private readonly EditSettings _set;
    private readonly EditLayers _layers = new();
    private readonly EditCanvas _canvas;
    private readonly TextBlock _status = Kit.Text("");
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Height = 6, MinHeight = 6, IsVisible = false };
    private readonly Button _undo, _redo, _go;
    private readonly TextBox _prompt, _seed;
    private readonly NumberSlider _strength, _steps, _cfg;
    private readonly WrapPanel _results = new();
    private readonly Section _resultPart, _extendPart, _pastePart;
    private readonly ColumnPanel _columns = new();
    private readonly DockPanel _side;
    private readonly Grid _body;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private int _pending, _resolution;
    private SwarmModel? _model; private string? _vae;
    private readonly PaneGrip _grip = new();
    private bool _portrait;
    private string _grid = "";

    public EditorPage(SwarmHub hub, byte[] image, JsonObject based, string note)
    {
        _hub = hub; _host = hub.Host; _base = based; _set = hub.All.Edit; _layers.Load(image);
        _canvas = new EditCanvas(_layers) { Brush = _set.Brush, Context = _set.Context };

        // ---- Kopfzeile
        _undo = Kit.Icon("undo", "Strich zurück", _layers.Undo); _redo = Kit.Icon("redo", "Strich wieder vor", _layers.Redo); _go = Kit.Button("Neu zeichnen", () => _host.Run(GoAsync), "go");
        var fit = Kit.Button("Einpassen", _canvas.ResetView); var title = Kit.Text("Bearbeiten", "title"); title.VerticalAlignment = VerticalAlignment.Center;
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto"), ColumnSpacing = 8, Margin = new Thickness(12, 7), Children = { Kit.Icon("left", "Zurück", () => _host.Run(CloseAsync)), title, fit, _undo, _redo, _go } };
        for (int i = 0; i < bar.Children.Count; i++) Grid.SetColumn(bar.Children[i], i);
        var head = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = bar }; Paint(head, "Bar"); DockPanel.SetDock(head, Dock.Top);

        // ---- Werkzeuge
        var colors = new WrapPanel { IsVisible = false };
        void Mark(Button b) { foreach (var o in colors.Children.OfType<Button>()) o.BorderThickness = new Thickness(o == b ? 4 : 1); }
        foreach (var hex in Swatches) { var b = new Button { Background = Avalonia.Media.Brush.Parse(hex), Classes = { "swatch" }, Margin = new Thickness(0, 0, 8, 8) }; AutomationProperties.SetName(b, "Farbe " + hex); b.Click += (_, _) => { _canvas.PaintColor = Convert.ToUInt32("FF" + hex[1..], 16); Mark(b); }; colors.Children.Add(b); }
        // eigene Farbe: das Feld zeigt die zuletzt gewählte
        var own = Kit.Button("Eigene …", () => { }); own.Margin = new Thickness(0, 0, 8, 8); AutomationProperties.SetName(own, "Eigene Farbe");
        own.Click += (_, _) => _host.Run(async () =>
        {
            uint now = _canvas.PaintColor; if (await _host.PickColorAsync("Eigene Farbe", Geometry.Color.FromRgb((byte)(now >> 16), (byte)(now >> 8), (byte)now), Swatches) is not { } c) return;
            _canvas.PaintColor = 0xFF000000 | (uint)c.R << 16 | (uint)c.G << 8 | c.B;
            var b = colors.Children.OfType<Button>().FirstOrDefault(x => x.Tag is "eigene");
            if (b == null) { b = new Button { Tag = "eigene", Classes = { "swatch" }, Margin = new Thickness(0, 0, 8, 8) }; AutomationProperties.SetName(b, "Zuletzt gewählte eigene Farbe"); b.Click += (_, _) => { _canvas.PaintColor = ((Avalonia.Media.ISolidColorBrush)b.Background!).Color.ToUInt32(); Mark(b); }; colors.Children.Insert(colors.Children.Count - 1, b); }
            b.Background = new Avalonia.Media.SolidColorBrush(_canvas.PaintColor); Mark(b);
        });
        colors.Children.Add(own); Mark(colors.Children.OfType<Button>().First());
        var tools = new Chips("Werkzeug", ["Maske", "Farbe", "Radierer", "Hand"], 4); tools.Picked += i => { _canvas.Tool = (EditTool)i; colors.IsVisible = i == 1; };
        var size = new NumberSlider("Pinsel in Bildpunkten", 4, 800, (int)_set.Brush, 400); size.ValueChanged += v => { _set.Brush = v; _canvas.Brush = v; hub.Touch(); _canvas.InvalidateVisual(); };
        var top = new StackPanel { Spacing = 10, Margin = new Thickness(18, 12, 18, 10), Children = { tools, colors, size, _progress, _status } }; DockPanel.SetDock(top, Dock.Top);

        // ---- Neu zeichnen
        _prompt = Box("Was soll hier entstehen", "leer = Prompt des Bildes; z. B. hand holding a red apple", 3); _seed = Box("Seed", "zufällig", 1);
        _strength = new NumberSlider("Stärke (0,4–0,6 korrigiert, ab 0,8 zeichnet neu)", 2, 20, (int)Math.Round(_set.Strength * 20), null, 0.05);
        _strength.ValueChanged += v => { if (!_layers.HasSoft) { _set.Strength = v * 0.05; hub.Touch(); } };
        var context = new NumberSlider("Umgebung, die das Modell sieht", 12, 40, (int)Math.Round(_set.Context * 10), null, 0.1); context.ValueChanged += v => { _set.Context = v * 0.1; _canvas.Context = _set.Context; hub.Touch(); };
        var resolution = new Chips("Auflösung", Inpaint.Resolutions.Select(r => r.Label).ToArray(), 4); resolution.Picked += i => _resolution = i; _resolutionChips = resolution;
        var variants = new Chips("Varianten", ["1", "2", "3", "4"], 4, Math.Clamp(_set.Variants, 1, 4) - 1); variants.Picked += i => { _set.Variants = i + 1; hub.Touch(); };
        _steps = new NumberSlider("Schritte (0 = wie das Bild)", 0, 100, 0, 60); _cfg = new NumberSlider("CFG (0 = wie das Bild)", 0, 60, 0, 30, 0.5);
        _modelButton = Kit.Button("", () => _host.Run(PickModelAsync)); ShowModel();
        Section Part(string name, params Control[] c) => new(hub.All, "Edit", name, c) { Margin = new Thickness(0, 0, 18, 0) };
        _resultPart = Part("Ergebnisse", Kit.Text("Antippen, um darauf weiterzuarbeiten. Die Maske bleibt stehen.", "dim"), _results); _resultPart.IsVisible = false;
        _extendPart = Part("Bild erweitern", _extendBox); _pastePart = Part("Bild einfügen", _pasteBox);
        FillExtend(); FillPaste();
        _columns.Children.AddRange([_resultPart, Part("Inhalt und Stärke", Kit.Labeled("Was soll hier entstehen?", new TagInput(_prompt, () => hub.S.TagSuggest)), Kit.Switch("Prompt des Bildes davor setzen", _set.Prepend, v => { _set.Prepend = v; hub.Touch(); }), _strength, Kit.Labeled("Varianten", variants)),
            _extendPart, _pastePart, Part("Modell und Feinheiten", Kit.Labeled("Modell", _modelButton), _modelNote, Kit.Labeled("Auflösung", resolution), Kit.Text("„Fein“ rechnet große Stellen schärfer. „1,5×“ und „2×“ vergrößern das ganze Bild, neue Details entstehen nur in der Markierung.", "dim"), context, Kit.Labeled("Seed", _seed), _steps, _cfg)]);
        _columns.Margin = new Thickness(18, 0, 0, 12);
        _side = new DockPanel { Children = { top, new ScrollViewer { Content = _columns } } }; var panel = new Border { Child = _side, BorderThickness = new Thickness(1, 1, 0, 0) }; Paint(panel, "Panel"); _panel = panel;
        var stage = new Border { Child = _canvas, Background = new SolidColorBrush(0xFF101214) }; _body = new Grid { Children = { stage, panel, _grip } };
        double from = 0; _grip.Grabbed += () => from = _portrait ? _panel.Bounds.Height / Math.Max(1, _body.Bounds.Height) : _panel.Bounds.Width; _grip.Dropped += hub.Touch; _grip.Reset += () => { if (_portrait) hub.All.PanelShare = 0; else hub.All.PanelWidth = 0; InvalidateMeasure(); };
        _grip.Dragged += d => { if (_portrait) hub.All.PanelShare = Math.Clamp(from + d / Math.Max(1, _body.Bounds.Height), 0.2, 0.85); else hub.All.PanelWidth = Math.Clamp(from + d, 300, Math.Max(300, Bounds.Width - 220)); InvalidateMeasure(); };
        var all = new DockPanel { Children = { head, _body } }; all[!Panel.BackgroundProperty] = Res("Ground"); Content = all;

        _layers.Changed += ShowButtons; ShowButtons(); Say("Übermale, was neu entstehen soll." + (note == "" ? "" : " " + note));
        _canvas.PreviewDragged += d => { if (Plan() is not { } p) return; double k = p.ImgW / (double)_layers.Width; if (p.CanvasW > p.ImgW) _fx = Math.Clamp(_fx + d.X * k / (p.CanvasW - p.ImgW), 0, 1); if (p.CanvasH > p.ImgH) _fy = Math.Clamp(_fy + d.Y * k / (p.CanvasH - p.ImgH), 0, 1); ShowPlan(); };
        _canvas.PreviewDropped += () => { _fx = Outpaint.Snap(_fx); _fy = Outpaint.Snap(_fy); ShowPlan(); };
        _tick.Tick += (_, _) => { var q = _hub.Queue; bool busy = _pending > 0 && q.Running; _progress.IsVisible = busy; if (busy) { _progress.Value = q.Progress; Say(q.Status); } else if (_pending > 0 && q.Paused) Say(q.Status); };
        AttachedToVisualTree += (_, _) => _tick.Start(); DetachedFromVisualTree += (_, _) => _tick.Stop();
    }

    private readonly Border _panel;
    private readonly Chips _resolutionChips;
    private readonly Button _modelButton;
    private readonly TextBlock _modelNote = Kit.Text("Andere Modellfamilie: Die LoRAs des Bildes fallen weg, die passende VAE wird genommen.", "dim");
    internal EditLayers Layers => _layers;
    internal EditCanvas Canvas => _canvas;
    internal string Status => _status.Text ?? "";

    private static Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension Res(string key) => new(key);
    private static void Paint(Border b, string key) { b[!Border.BackgroundProperty] = Res(key); b[!Border.BorderBrushProperty] = Res("Line"); }
    private void Say(string text) => _status.Text = text;
    private static TextBox Box(string name, string hint, int lines) { var t = new TextBox { PlaceholderText = hint, AcceptsReturn = lines > 1, TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = lines > 1 ? 24 + lines * 20 : 44, MaxHeight = 240, VerticalContentAlignment = lines > 1 ? VerticalAlignment.Top : VerticalAlignment.Center }; AutomationProperties.SetName(t, name); return t; }
    private void ShowButtons() { _undo.IsEnabled = _layers.CanUndo; _redo.IsEnabled = _layers.CanRedo; }

    protected override Size MeasureOverride(Size available)
    {
        // Quer: Bedienfeld rechts; hochkant: darunter, bei genug Breite in zwei Spalten
        bool portrait = available.Height > available.Width; var a = _hub.All; double share = a.PanelShare > 0 ? Math.Clamp(a.PanelShare, 0.2, 0.85) : 0.5, wide = portrait ? available.Width : a.PanelWidth > 0 ? Math.Clamp(a.PanelWidth, 300, Math.Max(300, available.Width - 220)) : 380;
        _portrait = _grip.Portrait = portrait; string want = portrait ? FormattableString.Invariant($"{1 - share:0.###}*,{share:0.###}*") : FormattableString.Invariant($"*,{wide:0.#}");
        if (want != _grid)
        {
            _grid = want; _body.ColumnDefinitions.Clear(); _body.RowDefinitions.Clear(); if (portrait) _body.RowDefinitions = new RowDefinitions(want); else _body.ColumnDefinitions = new ColumnDefinitions(want);
            foreach (var c in new Control[] { _panel, _grip }) { Grid.SetRow(c, portrait ? 1 : 0); Grid.SetColumn(c, portrait ? 0 : 1); }
        }
        _columns.Columns = wide >= 640 ? 2 : 1; return base.MeasureOverride(available);
    }

    // ================================================================= Auftrag

    private async Task GoAsync()
    {
        if (_canvas.Paste != null) throw new InvalidOperationException("Das eingefügte Bild liegt noch lose auf. Erst „Einsetzen“ oder „Verwerfen“.");
        if (_layers.Box == null) throw new InvalidOperationException("Erst einen Bereich übermalen oder das Bild erweitern.");
        var (_, fine, scale) = Inpaint.Resolutions[_resolution];
        var o = new Inpaint.Options
        {
            Prompt = _prompt.Text ?? "", PrependImagePrompt = _set.Prepend, Strength = _strength.Value * 0.05, Context = _set.Context, Count = Math.Clamp(_set.Variants, 1, 4), Seed = long.TryParse((_seed.Text ?? "").Trim(), out var s) && s >= 0 ? s : -1,
            Steps = _steps.Value, Cfg = _cfg.Value * 0.5, Model = _model?.Id ?? "", FamilyVae = _model == null ? null : _vae, FamilyEncoder = _model == null ? "" : _hub.S.EncoderFor(_model.Family, _hub.Link.FamilyOf(_hub.S.Model)), Extend = _layers is { HasSoft: true, SoftFromPaste: false } ? _extended : null, NoExtraPeople = _set.NoPeople,
            Pasted = _layers is { HasSoft: true, SoftFromPaste: true } ? _pasted : null, Fine = fine, Scale = scale,
        };
        if (Inpaint.ScaleProblem(_layers.Width, _layers.Height, o.Scale) is { } big) throw new InvalidOperationException(big);
        if (o.Model == "" && string.IsNullOrWhiteSpace(_base["model"]?.ToString())) throw new InvalidOperationException("Zu diesem Bild ist kein Modell bekannt. Bitte unter „Modell und Feinheiten“ eins wählen.");
        _go.IsEnabled = _canvas.IsHitTestVisible = false; Say("Bild und Maske werden vorbereitet …");
        try
        {
            await _hub.Link.EnsureAsync(); int w = _layers.Width, h = _layers.Height; static string Url(string mime, byte[] d) => $"data:{mime};base64,{Convert.ToBase64String(d)}";
            var p = await Task.Run(() => { var e = _layers.Export(); return Inpaint.Build(_base, Url(e.Mime, e.Image), Url("image/png", e.Mask), w, h, e.Box, o); });
            _pending += o.Count; _hub.Queue.Add(p, o.Count, Inpaint.Caption(o) + (_model != null ? ", Modell " + Path.GetFileNameWithoutExtension(_model.Name) : ""), got => Finished(got, o.Count));
            Say($"Eingereiht: {(o.Count == 1 ? "1 Bild" : o.Count + " Bilder")}.{Inpaint.FineNote(p, o)}");
        }
        catch { Say(""); throw; }
        finally { _go.IsEnabled = _canvas.IsHitTestVisible = true; }
    }

    private void Finished(IReadOnlyList<ResultItem> got, int asked)
    {
        _pending = Math.Max(0, _pending - asked); _progress.IsVisible = false;
        foreach (var r in got)
        {
            var img = new Image { Width = 96, Height = 120, Stretch = Stretch.UniformToFill }; _ = GeneratePage.LoadAsync(img, _hub.ThumbAsync(r)); var b = new Button { Content = img, Padding = new Thickness(0), ClipToBounds = true, Margin = new Thickness(0, 0, 8, 8) }; AutomationProperties.SetName(b, r.Caption);
            b.Click += (_, _) => _host.Run(async () =>
            {
                int before = _layers.Width; await _hub.Results.NeedAsync(r); _layers.Load(await File.ReadAllBytesAsync(r.File!));
                if (_layers.Width > before && _resolution > 1) _resolutionChips.Selected = _resolution = 1;   // sonst würde beim nächsten Mal noch einmal vergrößert
                foreach (var o in _results.Children.OfType<Button>()) { o.BorderThickness = new Thickness(o == b ? 3 : 1); o[!BorderBrushProperty] = Res(o == b ? "Acc" : "Edge"); }
                ShowPlan(); Say("Du arbeitest jetzt auf diesem Ergebnis weiter.");
            });
            _results.Children.Insert(0, b);
        }
        _resultPart.IsVisible = _results.Children.Count > 0; Say(got.Count == 0 ? "Es kam kein Bild zurück." : got.Count == 1 ? "Fertig: 1 Bild, siehe „Ergebnisse“." : $"Fertig: {got.Count} Bilder, siehe „Ergebnisse“.");
    }

    // ================================================================= Modell

    private string ImageModel => _base["model"]?.ToString() ?? "";
    private void ShowModel() { _modelButton.Content = _model != null ? Path.GetFileNameWithoutExtension(_model.Name) : "Wie das Bild" + (ImageModel == "" ? "" : ": " + Path.GetFileNameWithoutExtension(ImageModel)); _modelNote.IsVisible = _model != null && _vae != null; }

    private async Task PickModelAsync()
    {
        await _hub.Link.EnsureAsync(); var tiles = _hub.Link.Models.Select(m => new Tile(Path.GetFileNameWithoutExtension(m.Name), m.Folder == "" ? "Ohne Ordner" : m.Folder, m, _ => _hub.WebAsync(m.PreviewUrl)) { Hint = m.Title });
        var pick = await _host.ShowAsync("Modell zum Bearbeiten", new TilePicker(_host, tiles, 150, 190, _model), true, ("Abbrechen", null), ("Wie das Bild", "bild")); if (pick == null) return;
        _model = pick as SwarmModel; _vae = null; var s = _hub.S;
        if (_model is { Family: not "" } m && _hub.Link.FamilyOf(ImageModel) != m.Family) _vae = s.VaeByFamily.GetValueOrDefault(m.Family) ?? (_hub.Link.FamilyOf(s.Model) == m.Family ? s.Vae : SwarmSettings.AutoVae);
        ShowModel();
    }

    // ================================================================= Erweitern

    private readonly StackPanel _extendBox = new() { Spacing = 14 };
    private readonly TextBlock _extendInfo = Kit.Text("", "dim");
    private Chips _anchor = null!, _formats = null!; private Button _extendGo = null!;
    private int _format = -1, _extra; private double _fx = 0.5, _fy = 0.5; private string _extended = "Rand";

    private void FillExtend()
    {
        _formats = new Chips("Format", Outpaint.Formats.Select(f => f.Label).ToArray(), 4, -1); _formats.Picked += i => { _format = i; ShowPlan(); };
        _anchor = new Chips("Lage", ["Anfang", "Mitte", "Ende"], 3, 1); _anchor.Picked += i => { if (Direction == false) { _fy = i / 2.0; _fx = 0.5; } else { _fx = i / 2.0; _fy = 0.5; } ShowPlan(); };
        var extra = new Chips("Zusätzlich", Outpaint.Extras.Select(e => e.Label).ToArray(), 3); extra.Picked += i => { _extra = i; ShowPlan(); };
        _extendGo = Kit.Button("Leinwand erweitern", () => _host.Run(ExtendAsync)); var stop = Kit.Button("Doch nicht", () => { _format = -1; _formats.Selected = -1; ShowPlan(); });
        _extendBox.Children.AddRange([Kit.Labeled("Neues Format", _formats), Kit.Labeled("Wo bleibt das Bild?", _anchor), Kit.Labeled("Zusätzlich ringsum", extra), Kit.Switch("Keine weiteren Personen im neuen Rand", _set.NoPeople, v => { _set.NoPeople = v; _hub.Touch(); }), _extendInfo, Kit.Tiles(2, stop, _extendGo)]);
        ShowPlan();
    }

    private bool? Direction => _format < 0 ? null : Outpaint.Direction(_layers.Width, _layers.Height, Outpaint.Formats[_format].Ratio);
    private Outpaint.Plan? Plan() => _format < 0 ? null : Outpaint.ComputeAt(_layers.Width, _layers.Height, Outpaint.Formats[_format].Ratio, _fx, _fy, Outpaint.Extras[_extra].Value);

    private void ShowPlan()
    {
        var labels = Outpaint.AnchorLabels(Direction != false); for (int i = 0; i < 3; i++) { _anchor.Items[i].Content = labels[i]; _anchor.Items[i].IsEnabled = Direction != null; }
        double main = Direction == false ? _fy : _fx, other = Direction == false ? _fx : _fy; _anchor.Selected = other != 0.5 ? -1 : main == 0 ? 0 : main == 0.5 ? 1 : main == 1 ? 2 : -1;
        var p = Plan(); bool go = p is { Changed: true }; _extendGo.IsEnabled = go;
        _extendInfo.Text = p is not { } q ? "Wähle ein Format, dann siehst du die neue Leinwand." : !go ? "Das Bild hat schon dieses Format. Mit „Zusätzlich ringsum“ wird es trotzdem größer." : $"Neue Größe {q.CanvasW} × {q.CanvasH}. Du kannst das Bild in der Vorschau ziehen.";
        if (go && _canvas.Paste == null) { var r = p!.Value; double k = r.ImgW / (double)_layers.Width; _canvas.SetPreview(new Rect(-r.X / k, -r.Y / k, r.CanvasW / k, r.CanvasH / k)); } else _canvas.SetPreview(null);
    }

    private async Task ExtendAsync()
    {
        if (Plan() is not { Changed: true } p) return; var f = Outpaint.Formats[_format]; var file = _layers.File; Say("Leinwand wird erweitert …");
        var (big, mask) = await Task.Run(() => (EditLayers.Extended(file, p), Outpaint.MaskGray(p)));
        _format = -1; _formats.Selected = -1; _fx = _fy = 0.5; _layers.Clear(); _layers.Load(big); _layers.SetSoft(mask, false); _extended = f.Ratio > 0 ? f.Label : "ringsum"; _strength.Value = 20; ShowPlan(); _canvas.ResetView();
        Say("Rot wird neu gezeichnet, mit dem Pinsel kannst du ergänzen. Dann „Neu zeichnen“.");
    }

    // ================================================================= Einfügen

    private readonly StackPanel _pasteBox = new() { Spacing = 14 };
    private readonly TextBlock _pasteInfo = Kit.Text("", "dim");
    private NumberSlider _pasteSize = null!; private Chips _pasteMode = null!; private StackPanel _pasteMore = null!;
    private EditLayers.Cutting? _cutting; private double _pasteFit = 1; private string _pasteName = "", _pasted = "";

    private void FillPaste()
    {
        _pasteSize = new NumberSlider("Größe in %", 10, 400, 100, 300); _pasteSize.ValueChanged += v => { if (_cutting is { } c) _canvas.ResizePaste(c.W * _pasteFit * v / 100, c.H * _pasteFit * v / 100); };
        _pasteMode = new Chips("Einpassen", ["Nur Übergang", "Ganzes Objekt"], 2);
        _pasteMore = new StackPanel { Spacing = 14, IsVisible = false, Children = { _pasteInfo, _pasteSize, Kit.Labeled("Einpassen", _pasteMode), Kit.Text("„Nur Übergang“ zeichnet Rand und Licht neu. „Ganzes Objekt“ zeichnet es im Stil des Bildes nach.", "dim"), Kit.Tiles(2, Kit.Button("Verwerfen", () => { DropPaste(); ShowPlan(); }), Kit.Button("Einsetzen", () => _host.Run(PasteAsync))) } };
        _pasteBox.Children.AddRange([Kit.Text("Figur oder Gegenstand auf das Bild setzen, am besten ein PNG mit durchsichtigem Hintergrund.", "dim"), Kit.Button("Bild wählen …", () => _host.Run(async () => { if (await _host.PickFileAsync("Bild einfügen", FilePickerFileTypes.ImageAll) is { } f) await LayAsync(f.Data, f.Name); })), _pasteMore]);
    }

    private void DropPaste() { _cutting = null; _canvas.SetPaste(null); _pasteMore.IsVisible = false; }

    /// <summary>Bild lose auflegen.</summary>
    internal async Task LayAsync(byte[] file, string name)
    {
        var c = await Task.Run(() => EditLayers.ReadCutting(file)); _cutting = c; _pasteName = Path.GetFileNameWithoutExtension(name); _pasteFit = PasteImage.FitScale(_layers.Width, _layers.Height, c.W, c.H); _pasteInfo.Text = c.Info.Describe(); if (!c.Info.Cutout) _pasteMode.Selected = 0;
        double w = c.W * _pasteFit, h = c.H * _pasteFit; _canvas.SetPreview(null); _canvas.SetPaste(new Bitmap(new MemoryStream(EditLayers.Preview(c))), new Rect((_layers.Width - w) / 2, (_layers.Height - h) / 2, w, h)); _pasteSize.Show(100); _pasteMore.IsVisible = true;
        Say("Schiebe das eingefügte Bild an seinen Platz, dann „Einsetzen“.");
    }

    private async Task PasteAsync()
    {
        if (_cutting is not { } c || _canvas.Paste is not { } r) return; var mode = _pasteMode.Selected == 1 ? PasteImage.Mode.Whole : PasteImage.Mode.Edge; var file = _layers.File;
        var (done, mask) = await Task.Run(() => EditLayers.Pasted(file, c, Math.Max(1, (int)Math.Round(r.Width)), Math.Max(1, (int)Math.Round(r.Height)), (int)Math.Round(r.X), (int)Math.Round(r.Y), mode));
        DropPaste(); _layers.Clear(); _layers.Load(done); _layers.SetSoft(mask, true); _pasted = (mode == PasteImage.Mode.Whole ? "ganzes Objekt" : "Übergang") + (_pasteName == "" ? "" : ", " + _pasteName); _strength.Value = mode == PasteImage.Mode.Whole ? 9 : 12; ShowPlan();
        Say(mode == PasteImage.Mode.Whole ? "Beschreibe kurz, was du eingefügt hast, dann „Neu zeichnen“." : "Rot ist der Übergang, der neu gezeichnet wird. Mit dem Pinsel kannst du z. B. einen Schatten ergänzen.");
    }

    // ================================================================= Schließen

    /// <summary>Nur nachfragen, wenn Gemaltes ohne Auftrag verloren ginge.</summary>
    public async Task<bool> MayCloseAsync() => _layers.Empty && _canvas.Paste == null || _results.Children.Count > 0 || _pending > 0 || await _host.ConfirmAsync("Bearbeiter schließen", "Was du markiert oder eingefügt hast, geht verloren.", "Schließen");
    public bool Shortcut(Avalonia.Input.KeyEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)) return false; bool shift = e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift);
        if (e.Key == Avalonia.Input.Key.Z && !shift) _layers.Undo(); else if (e.Key is Avalonia.Input.Key.Y or Avalonia.Input.Key.Z) _layers.Redo(); else return false;
        return true;
    }

    private async Task CloseAsync() { if (await MayCloseAsync()) _host.Close(null); }
}

/// <summary>Seite, die vor dem Schließen mit Esc oder der Zurück-Taste gefragt werden will.</summary>
internal interface IGuarded
{
    Task<bool> MayCloseAsync();
    /// <summary>Tastenkürzel der Seite; wahr = verarbeitet.</summary>
    bool Shortcut(Avalonia.Input.KeyEventArgs e);
}
