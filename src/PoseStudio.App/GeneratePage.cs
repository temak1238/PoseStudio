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
        _go = Kit.Button("Generieren", () => _host.Run(_hub.GenerateAsync), "go"); _cancel = Kit.Button("Abbrechen", () => _host.Run(_hub.Queue.CancelAsync)); _clear = Kit.Button("", _hub.Queue.ClearWaiting);
        ToolTip.SetTip(_clear, "Wartende Aufträge verwerfen, der laufende läuft weiter");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 8, Children = { count, _cancel, _go, _clear } }; Grid.SetColumn(_cancel, 1); Grid.SetColumn(_go, 2); Grid.SetColumn(_clear, 3);
        var foot = new Border { Padding = new Thickness(14, 10), BorderThickness = new Thickness(0, 1, 0, 0), Child = row };
        foot[!Border.BackgroundProperty] = Res("Bar"); foot[!Border.BorderBrushProperty] = Res("Line");
        DockPanel.SetDock(foot, Dock.Bottom);
        Side = new DockPanel { Children = { foot, _tabs } };

        _view.Tapped1 += () => { if (_shown is { Done: true } r) _host.Run(() => Open?.Invoke(r) ?? Task.CompletedTask); };
        _empty.TextAlignment = TextAlignment.Center; _empty.HorizontalAlignment = HorizontalAlignment.Center; _empty.VerticalAlignment = VerticalAlignment.Center; _empty.IsHitTestVisible = false;
        _statusBox = new LayoutTransformControl { Child = new Border { Padding = new Thickness(14, 8), Child = new StackPanel { Spacing = 6, Children = { _progress, _status } } } };
        _stripBox = new LayoutTransformControl { Child = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Padding = new Thickness(14, 0, 14, 10), Content = _strip } };
        DockPanel.SetDock(_stripBox, Dock.Bottom); DockPanel.SetDock(_statusBox, Dock.Bottom);
        var main = new DockPanel { Children = { _stripBox, _statusBox, new Panel { Margin = new Thickness(12), Children = { _view, _empty } } } };
        main[!Panel.BackgroundProperty] = Res("Ground");
        Main = main; Floating = [_statusBox, _stripBox];

        _refresh.Tick += (_, _) => { _refresh.Stop(); foreach (var g in _groups) if (g.Panel.IsEffectivelyVisible) g.Bind.Refresh(); ShowQueue(); };
        _hub.Replaced += () => { Rebuild(_figures, _profiles, _model, _loras, _params, _source, _init, _control, _segments, _refine); Later(); };
        _hub.Link.Changed += () => Dispatcher.UIThread.Post(() => { if (_hub.Link.Status == SwarmLink.State.Ready) Rebuild(_model, _loras, _control, _segments, _figures); Later(); });
        _hub.Queue.Changed += Later; _hub.Results.Changed += () => { ShowStrip(); Later(); }; _hub.Results.Finished += r => { Show(r); ShowStrip(); };
        _hub.Scene.Restructured += () => Dispatcher.UIThread.Post(() => _figures.Rebuild());
        ShowStrip(); if (_hub.Results.Done.FirstOrDefault() is { } last) Show(last); ShowQueue();
    }

    private readonly LayoutTransformControl _statusBox, _stripBox;
    /// <summary>Wird mit der Größe der Bedienung skaliert.</summary>
    public LayoutTransformControl[] Floating { get; }
    /// <summary>Bild groß zeigen (Bereich Ergebnisse).</summary>
    public Func<ResultItem, Task>? Open { get; set; }
    public override Control Main { get; }
    public override Control Side { get; }
    public override void Arrange(bool portrait, double width) => _tabs.Arrange(width);
    internal Button GoButton => _go;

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
        _cancel.IsVisible = q.Running; _clear.IsVisible = n > 0; _clear.Content = $"{n} warten ✕";
        _progress.IsVisible = q.Running; _progress.Value = q.Progress;
        string text = q.Status != "" ? q.Status : _hub.Link.Status == SwarmLink.State.Ready ? "" : _hub.Link.Text;
        _status.Text = text; ((Control)_statusBox.Child!).IsVisible = text != "" || q.Running;
        if (q.Running && _hub.Results.Items.FirstOrDefault(i => !i.Done && i.Preview != null) is { } now && !ReferenceEquals(now.Preview, _shownPreview)) Show(now);
        _empty.IsVisible = _shown == null;
    }

    private async void Show(ResultItem r)
    {
        bool same = ReferenceEquals(_shown, r); _shown = r; _shownPreview = r.Preview; _empty.IsVisible = false;
        try
        {
            string? file = r.File is { } f ? r.IsVideo ? ResultStore.PosterOf(f) : f : null; var preview = r.Preview;
            var b = await Task.Run(() => r.Done && file != null && File.Exists(file) ? new Bitmap(file) : preview != null ? new Bitmap(new MemoryStream(preview)) : null);
            if (ReferenceEquals(_shown, r) && b != null) _view.Show(b, same);
        }
        catch (Exception) { }   // unlesbare Vorschau: das nächste Bild kommt gleich
    }

    private void ShowStrip()
    {
        _strip.Children.Clear();
        foreach (var r in _hub.Results.Done.Take(12))
        {
            var img = new Image { Width = 62, Height = 78, Stretch = Stretch.UniformToFill };
            var b = Kit.Button("", () => Show(r)); b.Content = img; b.Padding = new Thickness(0); b.ClipToBounds = true; Avalonia.Automation.AutomationProperties.SetName(b, r.Caption); _strip.Children.Add(b);
            _ = LoadAsync(img, _hub.ThumbAsync(r));
        }
        ((Control)_stripBox.Child!).IsVisible = _strip.Children.Count > 0;
    }

    internal static async Task LoadAsync(Image image, Task<byte[]?> from)
    {
        try { if (await from is { } data) image.Source = await Task.Run(() => new Bitmap(new MemoryStream(data))); } catch (Exception) { }   // ohne Bild bleibt die Kachel leer
    }
}
