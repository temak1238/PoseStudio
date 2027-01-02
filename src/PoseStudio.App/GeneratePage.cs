using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Bereich „Generieren“: links das neueste Bild mit Fortschritt, rechts die Einstellungen, unten fest „Generieren“. Die Reiter stehen in den Teildateien.</summary>
internal sealed partial class GeneratePage : AreaPage
{
    private readonly SwarmHub _hub;
    private readonly IHost _host;
    private readonly Settings _all;
    private readonly List<Group> _groups = new();
    private readonly TabPanel _tabs;
    private readonly ImageViewer _view = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis }, _empty = Kit.Text("Hier erscheint dein Bild.\nStelle rechts Prompt und Modell ein und drücke „Generieren“.", "dim");
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Height = 6, MinHeight = 6 };
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Button _go, _cancel, _clear;
    private readonly Control _busy;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly Group _figures, _profiles, _model, _loras, _params, _source, _init, _control, _segments, _refine;
    private readonly Section? _figureSection;
    private ResultItem? _shown; private byte[]? _shownPreview;

    private SwarmSettings S => _hub.S;

    public GeneratePage(SwarmHub hub)
    {
        _hub = hub; _host = hub.Host; _all = hub.All;
        Group New(Action<Group> fill) { var g = new Group(() => new Binder(_host, null), fill); _groups.Add(g); g.Rebuild(); return g; }
        Section Part(string area, string title, Group g) => new(_all, "Gen/" + area, title, g.Panel);
        _figures = New(FillFigures); _profiles = New(FillProfiles); _model = New(FillModel); _loras = New(FillLoras); _params = New(FillParams); _source = New(FillSource); _init = New(FillInit); _control = New(FillControl); _segments = New(FillSegments); _refine = New(FillRefine);
        _tabs = new TabPanel("Einstellungen zum Generieren", 2, _all.GenerateTab, t => { _all.GenerateTab = t; Later(); },
            ("Prompt", [Part("Prompt", "Prompt", New(FillPrompt)), Part("Prompt", "Charakter und Stil", New(FillCharacter)), Part("Prompt", "Negativ-Prompt", New(FillNegative)), _figureSection = Part("Prompt", "Prompt je Figur", _figures), Part("Prompt", "Profile und Übernahme", _profiles)]),
            ("Modell", [Part("Modell", "Modell", _model), Part("Modell", "LoRAs", _loras), Part("Modell", "Werte", _params)]),
            ("Vorlage", [Part("Vorlage", "Quelle", _source), Part("Vorlage", "Init-Bild", _init), Part("Vorlage", "ControlNet", _control)]),
            ("Feinschliff", [Part("Feinschliff", "Gesicht, Hände und mehr", _segments), Part("Feinschliff", "Nachbessern", _refine)]));

        _figures.Rebuild();

        var count = new NumericUpDown { Minimum = 1, Maximum = 16, Value = Math.Clamp(S.Count, 1, 16), FormatString = "0", Width = 110, MinHeight = 44, ShowButtonSpinner = true, VerticalContentAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(count, "Anzahl Bilder"); ToolTip.SetTip(count, "Anzahl Bilder");
        count.ValueChanged += (_, e) => { if (e.NewValue is { } v) { S.Count = (int)v; _hub.Touch(); } };
        _hub.Replaced += () => count.Value = Math.Clamp(S.Count, 1, 16);
        _go = Kit.Button("Generieren", () => { if (!_hub.Queue.Running) _follow = true; _host.Run(_hub.GenerateAsync); }, "go"); _cancel = Kit.Button("Abbrechen", () => _host.Run(_hub.Queue.CancelAsync)); _clear = Kit.Button("", _hub.Queue.ClearWaiting);
        ToolTip.SetTip(_clear, "Wartende Aufträge verwerfen, der laufende läuft weiter");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Children = { count, _go } }; Grid.SetColumn(_go, 1);
        // Eigene Zeile, sonst bleibt neben beiden Knöpfen kein Platz für „Einreihen“
        _busy = Kit.Tiles(2, _cancel, _clear);
        var foot = new Border { Padding = new Thickness(14, 10), BorderThickness = new Thickness(0, 1, 0, 0), Child = new StackPanel { Spacing = 8, Children = { _busy, row } } };
        foot[!Border.BackgroundProperty] = Res("Bar"); foot[!Border.BorderBrushProperty] = Res("Line");
        DockPanel.SetDock(foot, Dock.Bottom);
        Side = new DockPanel { Children = { foot, _tabs } };

        _view.Tapped1 += () => { if (_shown is { Done: true } r) _host.Run(() => Open?.Invoke(r) ?? Task.CompletedTask); };
        // Das Rad blättert; der Fokus wandert mit, damit danach auch die Pfeiltasten hier ankommen statt im Prompt
        _view.Focusable = true; _view.Wheeled += n => { _view.Focus(); Step(n); };
        // Ohne neues Bild (das laufende hat noch keine Vorschau) rutscht das alte zurück an seinen Platz
        _view.CanSwipe = by => Target(by) != null; _view.Swiped += by => { var old = _shown; Step(by); if (ReferenceEquals(old, _shown)) _view.Show(_view.Image, true); };
        LayoutTransformControl Arrow(Button b, int by, HorizontalAlignment side) { b.Width = b.Height = 48; b.CornerRadius = new CornerRadius(24); b.Opacity = 0.8; b.Focusable = false; b.Click += (_, _) => Step(by); return new LayoutTransformControl { Child = b, HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Center }; }
        var before = Arrow(_before, -1, HorizontalAlignment.Left); var after = Arrow(_after, 1, HorizontalAlignment.Right);
        _empty.TextAlignment = TextAlignment.Center; _empty.HorizontalAlignment = HorizontalAlignment.Center; _empty.VerticalAlignment = VerticalAlignment.Center; _empty.IsHitTestVisible = false;
        _statusBox = new LayoutTransformControl { Child = new Border { Padding = new Thickness(14, 8), Child = new StackPanel { Spacing = 6, Children = { _progress, _status } } } };
        _stripBox = new LayoutTransformControl { Child = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Padding = new Thickness(14, 0, 14, 10), Content = _strip } };
        _captionBox = new LayoutTransformControl { Child = _caption, IsVisible = false }; DockPanel.SetDock(_captionBox, Dock.Top); DockPanel.SetDock(_stripBox, Dock.Bottom); DockPanel.SetDock(_statusBox, Dock.Bottom);
        var main = new DockPanel { Children = { _captionBox, _stripBox, _statusBox, new Panel { Margin = new Thickness(12), Children = { _view, _empty, before, after } } } };
        main[!Panel.BackgroundProperty] = Res("Ground");
        Main = main; Floating = [_captionBox, _statusBox, _stripBox, before, after];

        _refresh.Tick += (_, _) => { _refresh.Stop(); foreach (var g in _groups) if (g.Panel.IsEffectivelyVisible) g.Bind.Refresh(); ShowQueue(); };
        _hub.Replaced += () => { Rebuild(_figures, _profiles, _model, _loras, _params, _source, _init, _control, _segments, _refine); Later(); };
        _hub.Link.Changed += () => Dispatcher.UIThread.Post(() => { if (_hub.Link.Status == SwarmLink.State.Ready) Rebuild(_model, _loras, _control, _segments, _figures); Later(); });
        _hub.Queue.Changed += Later; _hub.Results.Changed += () => { ShowStrip(); Later(); }; _hub.Results.Finished += r => { if (_follow) Show(r); ShowStrip(); };
        _hub.Scene.Restructured += () => Dispatcher.UIThread.Post(() => _figures.Rebuild());
        BuildActions(); ShowStrip(); if (_hub.Results.Done.FirstOrDefault() is { } last) Show(last); ShowQueue();
    }

    private readonly LayoutTransformControl _statusBox, _stripBox, _captionBox;
    /// <summary>Angaben über dem Bild, wie in der Großansicht. Eine Zeile, damit das Bild beim Blättern nicht springt.</summary>
    private readonly TextBlock _caption = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, Margin = new Thickness(14, 10, 14, 0) };
    internal string CaptionText => _captionBox.IsVisible ? _caption.Text ?? "" : "";
    /// <summary>Wird mit der Größe der Bedienung skaliert.</summary>
    public LayoutTransformControl[] Floating { get; }
    /// <summary>Bild groß zeigen (Bereich Ergebnisse).</summary>
    public Func<ResultItem, Task>? Open { get; set; }
    public override Control Main { get; }
    public override Control Side { get; }
    /// <summary>Quer sitzt rechts in der Mitte schon der Knopf zum Ausblenden des Bedienfelds, der Pfeil rückt daneben.</summary>
    public override void Arrange(bool portrait, double width) { _tabs.Arrange(width); _after.Margin = new Thickness(0, 0, portrait ? 0 : 54, 0); }
    private readonly Button _before = Kit.Icon("left", "Neueres Bild"), _after = Kit.Icon("right", "Älteres Bild");
    internal Button GoButton => _go;

    // ---- Kürzel in der Kopfleiste, bezogen auf das groß gezeigte Bild
    private readonly Button _star = Kit.Button("☆", () => { }), _editNow = Kit.Button("Bearbeiten", () => { }), _refineNow = Kit.Button("Nachbessern", () => { });
    /// <summary>Stern, Bearbeiten und Nachbessern für die Kopfleiste.</summary>
    public StackPanel Actions { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    internal Button StarButton => _star;
    internal Button EditButton => _editNow;
    internal Button RefineButton => _refineNow;

    private void BuildActions()
    {
        _star.Classes.Add("icon"); _star.FontSize = 20;
        foreach (var (b, name) in new[] { (_editNow, "Gezeigtes Bild bearbeiten"), (_refineNow, "Gezeigtes Bild nachbessern") }) { b.Padding = new Thickness(18, 0); Avalonia.Automation.AutomationProperties.SetName(b, name); ToolTip.SetTip(b, name); }
        _editNow.Click += (_, _) => { if (_shown is { Done: true, IsVideo: false } r) _host.Run(() => _hub.EditAsync(r)); };
        _star.Click += (_, _) => { if (_shown is { Done: true } r) _host.Run(async () => { await _hub.ToggleStarAsync(r); ShowActions(); }); };
        _refineNow.Click += (_, _) => { if (_shown is { Done: true } r) _host.Run(async () => { await _hub.RefineAsync(r); _host.Say("Nachbessern ist eingereiht."); }); };
        Actions.Children.AddRange([_star, _editNow, _refineNow]); ShowActions();
    }

    /// <summary>Schmale Fenster: nur das Symbol.</summary>
    public void SetNarrow(bool on)
    {
        if (on == _refineNow.Content is StrokeIcon) return;
        foreach (var (b, icon, text) in new[] { (_editNow, "edit", "Bearbeiten"), (_refineNow, "refine", "Nachbessern") }) { b.Content = on ? new StrokeIcon { Kind = icon } : text; b.Padding = new Thickness(on ? 0 : 18, 0); b.Width = on ? 44 : double.NaN; }
    }

    private void ShowActions()
    {
        bool ready = _shown is { Done: true }, on = _shown?.Starred == true; _star.IsEnabled = ready && _shown!.ServerPath != null; _editNow.IsEnabled = _refineNow.IsEnabled = ready && !_shown!.IsVideo; _star.Content = on ? "★" : "☆";
        _before.IsVisible = Target(-1) != null; _after.IsVisible = Target(1) != null;
        _captionBox.IsVisible = _shown != null; string text = "";
        if (_shown is { Done: true } r) { var done = _hub.Results.Done.ToList(); text = $"{done.IndexOf(r) + 1} / {done.Count}   {r.Caption}"; } else if (_shown != null) text = "Bild entsteht …";
        if (_caption.Text != text) { _caption.Text = text; ToolTip.SetTip(_caption, text); }
        string name = on ? "Stern entfernen" : "Stern setzen"; ToolTip.SetTip(_star, name); Avalonia.Automation.AutomationProperties.SetName(_star, name);
    }

    private static Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension Res(string key) => new(key);
    private static void Rebuild(params Group[] groups) { foreach (var g in groups) g.Rebuild(); }
    private void Later() { if (!_refresh.IsEnabled) _refresh.Start(); }
    /// <summary>Einstellung ändern: merken und abhängige Felder nachführen.</summary>
    private void Set(Action change) { change(); _hub.Touch(); Later(); }

    /// <summary>Beim ersten Öffnen verbinden.</summary>
    public void Shown() { Later(); if (_hub.Link.Status == SwarmLink.State.Off) _ = ConnectAsync(false); }

    private async Task ConnectAsync(bool refresh) { if (await _hub.Link.ConnectAsync(refresh)) await _hub.SyncStarsAsync(); }

    /// <summary>Reiter „Feinschliff“ mit offenem Abschnitt „Nachbessern“ zeigen.</summary>
    public void ShowRefine() { _tabs.Select("Feinschliff"); foreach (var s in ((Control)_refine.Panel.Parent!).GetSelfAndLogicalAncestors().OfType<Section>()) s.Open(); }

    // ================================================================= Bild und Warteschlange

    private void ShowQueue()
    {
        var q = _hub.Queue; int n = q.Waiting;
        _go.Content = q.Paused && n > 0 ? $"Fortsetzen ({n})" : q.Running ? "Einreihen" : "Generieren";
        _cancel.IsEnabled = q.Running; _clear.IsEnabled = n > 0; _busy.IsVisible = q.Running || n > 0; _clear.Content = n == 0 ? "Nichts wartet" : $"Verwerfen ({n})";
        _progress.IsVisible = q.Running; _progress.Value = q.Progress;
        string text = q.Status != "" ? q.Status : _hub.Link.Status == SwarmLink.State.Ready ? "" : _hub.Link.Text;
        _status.Text = text; ((Control)_statusBox.Child!).IsVisible = text != "" || q.Running;
        if (!ReferenceEquals(q.Current, _current)) ShowStrip();
        if (_follow && q.Current is { Preview: not null } now && !ReferenceEquals(now.Preview, _shownPreview)) { Show(now); Mark(); }
        // Entferntes Bild nicht weiter anbieten; Sterne können auch in SwarmUI wechseln
        if (_shown is { Done: true } gone && !_hub.Results.Items.Contains(gone)) { _shown = null; _follow = true; _view.Show(null); if (_hub.Results.Done.FirstOrDefault() is { } next) Show(next); }
        if (_shown == null && !q.Running && _hub.Results.Done.FirstOrDefault() is { } first) Show(first);
        ShowActions(); _empty.IsVisible = _shown == null;
    }

    private async void Show(ResultItem r)
    {
        bool same = ReferenceEquals(_shown, r); _shown = r; _shownPreview = r.Preview; _empty.IsVisible = false; ShowActions();
        try
        {
            if (r.Done) await _hub.Results.NeedAsync(r); if (!ReferenceEquals(_shown, r)) return;
            string? file = r.File is { } f ? r.IsVideo ? ResultStore.PosterOf(f) : f : null; var preview = r.Preview;
            var b = await Task.Run(() => !ReferenceEquals(_shown, r) ? null : r.Done && file != null && File.Exists(file) ? new Bitmap(file) : preview != null ? new Bitmap(new MemoryStream(preview)) : null);
            if (!ReferenceEquals(_shown, r)) b?.Dispose(); else if (b != null) _view.Show(b, same); else _view.Show(_view.Image, true);
        }
        catch (Exception) { if (ReferenceEquals(_shown, r)) _view.Show(_view.Image, true); }   // unlesbare Vorschau: das nächste Bild kommt gleich
    }

    /// <summary>Das entstehende Bild zeigen, sobald es sich ändert. Aus, solange ein anderes Bild gewählt ist.</summary>
    private bool _follow = true;
    private ResultItem? _current;
    private readonly List<(ResultItem Item, Action Update)> _live = new();
    private readonly List<(ResultItem Item, Button Tile)> _stripTiles = new();
    internal IReadOnlyList<(ResultItem Item, Button Tile)> Strip => _stripTiles;
    internal ResultItem? ShownItem => _shown;

    private void Choose(ResultItem r)
    {
        // Das laufende oder ein wartendes Bild antippen heißt: wieder mitlaufen
        _follow = !r.Done; if (r.Done) Show(r); else if (_hub.Queue.Current is { Preview: not null } now) Show(now); Mark(); ShowActions();
    }

    /// <summary>Blättern wie in der Leiste: +1 zum älteren Bild, −1 zum neueren; vor dem neuesten steht das gerade entstehende.</summary>
    public void Step(int by)
    {
        if (Target(by) is not { } found) return; var (list, to) = found;
        Choose(list[to]);
        // Die Leiste wächst mit, sonst fehlt das gezeigte Bild darin
        int done = list.Take(to + 1).Count(i => i.Done); if (done > _stripCount) { _stripCount = done + 11; ShowStrip(); }
        foreach (var (r, b) in _stripTiles) if (ReferenceEquals(r, list[to])) Dispatcher.UIThread.Post(() => b.BringIntoView(), DispatcherPriority.Background);
    }

    /// <summary>Wohin ein Schritt führt; null = dort ist kein Bild mehr.</summary>
    private (List<ResultItem> List, int To)? Target(int by)
    {
        var list = _hub.Results.Done.ToList(); if (_hub.Queue.Current is { Done: false } now) list.Insert(0, now); if (list.Count == 0) return null;
        int at = _follow && _hub.Queue.Current is { Done: false } ? 0 : _shown == null ? -1 : list.IndexOf(_shown), to = Math.Clamp(at + by, 0, list.Count - 1); return to == at ? null : (list, to);
    }

    private int _stripCount = 12;

    private void Mark()
    {
        foreach (var (r, b) in _stripTiles) { bool on = ReferenceEquals(r, _shown) || _follow && ReferenceEquals(r, _hub.Queue.Current); b.BorderThickness = new Thickness(on ? 3 : 1); b[!Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty] = Res(on ? "Acc" : "Edge"); }
    }

    /// <summary>Leiste unter dem Bild: zuerst das laufende, dann wartende, dann die neuesten fertigen Bilder.</summary>
    private void ShowStrip()
    {
        if (_follow) _stripCount = 12;
        foreach (var (item, update) in _live) item.Changed -= update;
        _live.Clear(); foreach (var (_, old) in _stripTiles) Free(old); _stripTiles.Clear(); _strip.Children.Clear(); _current = _hub.Queue.Current;
        var waiting = _hub.Results.Items.Where(i => !i.Done && !ReferenceEquals(i, _current)).Reverse().Take(5);
        foreach (var r in (_current == null ? [] : new[] { _current }).Concat(waiting).Concat(_hub.Results.Done.Take(_stripCount)))
        {
            var img = new Image { Width = 62, Height = 78, Stretch = Stretch.UniformToFill }; var b = Kit.Button("", () => Choose(r)); b.Padding = new Thickness(0); b.ClipToBounds = true; b.Content = img;
            if (r.Done) { if (r.Refined) b.Content = new Panel { Width = 62, Height = 78, Children = { img, new RefinedMark(22, 4) } }; Avalonia.Automation.AutomationProperties.SetName(b, r.Caption); ToolTip.SetTip(b, r.Caption); _ = LoadAsync(img, _hub.ThumbAsync(r)); }
            else
            {
                bool now = ReferenceEquals(r, _current); var text = new TextBlock { Text = now ? "läuft" : "wartet", FontSize = 12, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2) }; Avalonia.Automation.AutomationProperties.SetName(b, now ? "Laufendes Bild" : "Wartendes Bild");
                b.Content = new Panel { Width = 62, Height = 78, Children = { img, new Border { Background = new SolidColorBrush(0xB0000000), VerticalAlignment = VerticalAlignment.Bottom, Child = text } } };
                byte[]? seen = null;
                void Update() { if (now && r.Progress > 0) text.Text = $"{r.Progress * 100:0} %"; if (r.Preview is { } p && !ReferenceEquals(p, seen)) { seen = p; _ = LoadAsync(img, Task.FromResult<byte[]?>(p)); } }
                Update(); r.Changed += Update; _live.Add((r, Update));
            }
            _stripTiles.Add((r, b)); _strip.Children.Add(b);
        }
        Mark(); ((Control)_stripBox.Child!).IsVisible = _strip.Children.Count > 0;
    }

    internal static async Task LoadAsync(Image image, Task<byte[]?> from)
    {
        try { if (await from is { } data) { var b = await Task.Run(() => new Bitmap(new MemoryStream(data))); var old = image.Source as Bitmap; image.Source = b; old?.Dispose(); } } catch (Exception) { }   // ohne Bild bleibt die Kachel leer
    }

    /// <summary>Bilder einer entfernten Kachel sofort freigeben. Der Speicher liegt außerhalb von .NET, die Speicherbereinigung bemerkt ihn nicht und käme zu spät.</summary>
    internal static void Free(Control tile)
    {
        foreach (var i in tile.GetSelfAndLogicalDescendants().OfType<Image>()) if (i.Source is Bitmap b) { i.Source = null; b.Dispose(); }
    }
}
