using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PoseStudio.App;

/// <summary>Rahmen der App: Kopfleiste mit den drei Bereichen und Menü, darunter die Ansicht und das Bedienfeld.
/// Quer steht das Bedienfeld rechts, hochkant unten. Die 3D-Ansicht wird von der Größe der Bedienung nicht mitskaliert und bleibt scharf.</summary>
public sealed partial class MainView : UserControl, IHost
{
    private const double SideWidth = 372;

    private readonly Settings _settings;
    private readonly List<LayoutTransformControl> _scaled = new();
    private readonly PosePage _pose;
    private readonly SwarmHub _hub;
    private readonly GeneratePage _generate;
    private readonly ResultsPage _results;
    private readonly AreaPage[] _pages;
    private readonly Grid _body = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("*,Auto") };
    private readonly Panel _main = new() { ClipToBounds = true };
    private readonly Border _side = new();
    private readonly LayoutTransformControl _sideScale;
    private readonly Button _fold = Kit.Icon("right", "Bedienfeld ausblenden");
    private readonly Button _undo, _redo, _menu, _save;
    private readonly Chips _areas;
    private readonly LayoutTransformControl _menuScale = new();
    private readonly NumberSlider _scale;
    private readonly Border _pill;
    private readonly Panel _layers = new();
    private readonly List<(Border Shade, LayoutTransformControl Scale, Border Box, bool Large, TaskCompletionSource<object?> Done)> _dialogs = new();
    private readonly DispatcherTimer _autoSave = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _look = new() { Interval = TimeSpan.FromSeconds(OperatingSystem.IsAndroid() ? 45 : 15) };
    private readonly TextBlock _pillText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _pillTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private double _zoom = 1;
    /// <summary>Höhe der Bildschirmtastatur; der Inhalt rückt darüber.</summary>
    private double _keyboard;
    private readonly Panel _root;

    public MainView() : this(new Settings()) { }

    public MainView(Settings settings)
    {
        _settings = settings;
        if (Application.Current is { } app) app.RequestedThemeVariant = App.ThemeOf(settings.Dark);
        this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Ground");
        this[!ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Text");

        _pose = new PosePage(settings, this);
        _hub = new SwarmHub(settings, this, _pose); _generate = new GeneratePage(_hub); _results = new ResultsPage(_hub);
        _generate.Open = r => _results.OpenAsync(r); _results.ToGenerate = then => { GoTo(Area.Generate); then(_generate); };
        _pages = [_pose, _generate, _results];

        // ---- Kopfleiste
        _menu = Kit.Icon("menu", "Menü");
        _areas = new Chips("Bereiche", ["Posieren", "Generieren", "Ergebnisse"], 3, (int)settings.Area, "area");
        _areas.Picked += i => GoTo((Area)i);
        _undo = Kit.Icon("undo", "Rückgängig (Strg+Z)", _pose.Scene.Undo);
        _redo = Kit.Icon("redo", "Wiederholen (Strg+Y)", _pose.Scene.Redo);
        _save = Kit.Button("Speichern", () => Do(_pose.SaveAsync), "go");
        ToolTip.SetTip(_save, "Alle Bilder und die Szene in einen neuen Unterordner speichern (Strg+S)"); AutomationProperties.SetName(_save, "Speichern");
        _pose.HistoryChanged += UpdateUndo;
        var areaBox = new Border { Padding = new Thickness(4), CornerRadius = new CornerRadius(13), Child = _areas };
        Paint(areaBox, Border.BackgroundProperty, "Field");
        var bar = new Border { Padding = new Thickness(12, 7), BorderThickness = new Thickness(0, 0, 0, 1), Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _menu, areaBox, _undo, _redo } }, _save, _generate.Actions } } };
        Grid.SetColumn(_save, 2); Grid.SetColumn(_generate.Actions, 2);
        Paint(bar, Border.BackgroundProperty, "Bar"); Paint(bar, Border.BorderBrushProperty, "Line");

        // ---- Menü
        var design = new Chips("Design", ["Automatisch", "Hell", "Dunkel"], 3, settings.Dark switch { false => 1, true => 2, _ => 0 });
        design.Picked += i => { _settings.Dark = i switch { 1 => false, 2 => true, _ => null }; if (Application.Current is { } a) a.RequestedThemeVariant = App.ThemeOf(_settings.Dark); };
        _scale = new NumberSlider("Größe der Bedienung in %", Settings.MinScale, Settings.MaxScale, settings.Scale);
        _scale.ValueChanged += SetScale;
        Button Item(string text, Func<Task> work) => Kit.Button(text, () => { _menu.Flyout?.Hide(); Do(work); }, "menu");
        // Ohne Wechsel in den Bereich Posieren
        Button Here(string text, Func<Task> work) => Kit.Button(text, () => { _menu.Flyout?.Hide(); ((IHost)this).Run(work); }, "menu");
        Control Exits() => Device.Exits != null ? Here("Letzte Abbrüche der App …", ShowExitsAsync) : new Panel { IsVisible = false };
        var folder = Kit.Text(_pose.Folders.Label, "dim");
        var test = Kit.Button("Messlauf der 3D-Ansicht (10 Sekunden)", async () => await MeasureAsync(), "menu");
        _menuScale.Child = new ScrollViewer
        {
            // Rechts Platz für die Bildlaufleiste, sonst liegt sie auf den Knöpfen
            Content = new StackPanel { Width = 340, Spacing = 12, Margin = new Thickness(4, 4, 18, 4), Children = {
                Kit.Tiles(1, Item("Öffnen …", _pose.OpenAsync), Item("Bild exportieren …", _pose.ExportAsync), Item("Szene aus Datei öffnen …", _pose.OpenSceneAsync), Item("Szene als Datei speichern …", _pose.SaveSceneAsync), Item("Ordner für Bilder und Vorlagen …", async () => await _pose.Folders.ChooseAsync())), folder,
                Kit.Tiles(1, Here("Modelle und LoRAs neu einlesen", _generate.ReloadAsync), Here("SwarmUI-Server …", _generate.ShowServerAsync), Here("Standardwerte …", _generate.ShowDefaultsAsync), Here("Sprachmodell …", _generate.ShowModelSetupAsync)),
                Kit.Labeled("Design", design), _scale, test, Exits(),
                Kit.Tiles(1, Here("Nach Updates suchen", () => CheckUpdateAsync(true))), Kit.Switch("Beim Start nach Updates sehen", settings.CheckUpdates, v => _settings.CheckUpdates = v),
                Kit.Text(Edition.Final ? "" : "Testversion der neuen gemeinsamen App. Deine heutigen Apps und ihre Daten bleiben unberührt.", "dim"),
                Kit.Text("Version " + Version, "dim") } },
        };
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft, Content = _menuScale };
        // Erst beim Öffnen anpassen: Der Regler würde sonst unter dem Finger wegrutschen
        flyout.Opening += (_, _) => { folder.Text = _pose.Folders.Label; _menuScale.LayoutTransform = Kit.Zoom(_zoom); _menuScale.MaxHeight = Math.Max(200, Bounds.Height - 70 * _zoom - 30); };
        flyout.Closed += (_, _) => SaveState();
        _menu.Flyout = flyout;

        // ---- Ansicht und Bedienfeld
        foreach (var p in _pages) _main.Children.Add(p.Main);
        foreach (var c in _pose.Floating.Concat(_generate.Floating).Concat(_results.Floating)) Register(c);
        _fold.Click += (_, _) => { _settings.PanelHidden = !_settings.PanelHidden; Arrange(); };
        var sides = new Panel(); foreach (var p in _pages) sides.Children.Add(p.Side);
        _side.Child = sides;
        Paint(_side, Border.BackgroundProperty, "Panel"); Paint(_side, Border.BorderBrushProperty, "Line");
        _sideScale = Scaled(_side);
        var foldScale = Scaled(_fold); foldScale.Margin = new Thickness(10);
        _main.Children.Add(foldScale);
        _body.Children.AddRange([_main, _sideScale, _grip]);
        double from = 0; _grip.Grabbed += () => from = IsPortrait ? Share : _side.Width; _grip.Dropped += SaveState; _grip.Reset += () => { if (IsPortrait) _settings.PanelShare = 0; else _settings.PanelWidth = 0; Arrange(); };
        _grip.Dragged += d => { if (IsPortrait) _settings.PanelShare = Math.Clamp(from + d / Math.Max(1, _body.Bounds.Height), 0.2, 0.85); else _settings.PanelWidth = Math.Clamp(from + d / _zoom, 300, Math.Max(300, (Bounds.Width - 220) / _zoom)); Arrange(); };
        var barScale = Scaled(bar);
        Grid.SetRow(_body, 1);

        // ---- Hinweis und Dialog
        _pill = new Border { Classes = { "float" }, Padding = new Thickness(16, 10), Margin = new Thickness(20, 0, 20, 78), MaxWidth = 460, IsVisible = false, IsHitTestVisible = false, Child = _pillText };
        var pillScale = Scaled(_pill); pillScale.HorizontalAlignment = HorizontalAlignment.Center; pillScale.VerticalAlignment = VerticalAlignment.Bottom; pillScale.IsHitTestVisible = false;
        _pillTimer.Tick += (_, _) => { _pillTimer.Stop(); _pill.IsVisible = false; };
        _autoSave.Tick += (_, _) => { if (_pose.Dirty) SaveState(); };
        if (settings.DataFolder != null) _autoSave.Start();
        // Bilder vom anderen Gerät tauchen von selbst auf, solange die App zu sehen ist
        _look.Tick += (_, _) => _ = _hub.SyncAsync();

        Content = _root = new Panel { Children = { new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { barScale, _body } }, _layers, pillScale } };
        ActualThemeVariantChanged += (_, _) => ShowTheme();
        SetScale(settings.Scale);
        GoTo(settings.Area);
        UpdateUndo();
    }

    public Area Area => _settings.Area;
    public SceneView View => _pose.View;
    internal PosePage Pose => _pose;
    internal SwarmHub Hub => _hub;
    internal GeneratePage Generate => _generate;
    internal ResultsPage Results => _results;
    /// <summary>Offener Dialog (für Tests).</summary>
    internal Control? Dialog => _dialogs.Count > 0 ? _dialogs[^1].Box : null;
    public Task Ready => _pose.Ready;
    /// <summary>Bedienfeld steht unten statt rechts.</summary>
    public bool IsPortrait { get; private set; }
    public double Zoom => _zoom;
    internal Control Side => _side;
    internal Chips Areas => _areas;
    internal NumberSlider ScaleInput => _scale;
    internal Button FoldButton => _fold;
    internal Button UndoButton => _undo;
    internal Button SaveButton => _save;

    public static string Version => typeof(MainView).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    // ------------------------------------------------------------------ Anordnung

    private static void Paint(Control c, AvaloniaProperty p, string key) => c[!p] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(key);

    private LayoutTransformControl Scaled(Control c) { var l = new LayoutTransformControl { Child = c }; Register(l); return l; }
    private void Register(LayoutTransformControl l) => _scaled.Add(l);

    public void GoTo(Area area)
    {
        _settings.Area = area;
        _areas.Selected = (int)area;
        _pose.Active = area == Area.Pose;
        // Die 3D-Ansicht bleibt unter den anderen Bereichen bestehen: Sie zeichnet auch die Bilder zum Generieren
        for (int i = 0; i < _pages.Length; i++) { _pages[i].Side.IsVisible = i == (int)area; _pages[i].Main.IsVisible = i == 0 || i == (int)area; }
        _results.SetVisible(area == Area.Results); if (area == Area.Generate) _generate.Shown();
        _undo.IsVisible = _redo.IsVisible = _save.IsVisible = area == Area.Pose; _generate.Actions.IsVisible = area == Area.Generate;
        Arrange();
    }

    private void SetScale(int percent)
    {
        _settings.Scale = percent;
        _zoom = percent / 100.0;
        foreach (var l in _scaled) l.LayoutTransform = Kit.Zoom(_zoom);
        Later();
    }

    /// <summary>Datei-Aktion im Bereich Posieren ausführen, sobald die Figuren bereit sind; Fehler werden gezeigt.</summary>
    private void Do(Func<Task> work) { GoTo(Area.Pose); ((IHost)this).Run(async () => { await Ready; await work(); }); }

    private void Later() => Dispatcher.UIThread.Post(Arrange, DispatcherPriority.Loaded);

    private readonly PaneGrip _grip = new();
    internal PaneGrip Grip => _grip;
    internal void OpenMenu() => _menu.Flyout!.ShowAt(_menu);
    internal Control MenuContent => _menuScale;
    private double Share => _settings.PanelShare > 0 ? Math.Clamp(_settings.PanelShare, 0.2, 0.85) : 0.46;

    private void Arrange()
    {
        double w = Bounds.Width, h = _body.Bounds.Height > 0 ? _body.Bounds.Height : Bounds.Height;
        bool portrait = IsPortrait = w > 0 && w < Bounds.Height;
        bool open = !_settings.PanelHidden;
        _sideScale.IsVisible = open;
        Grid.SetColumn(_sideScale, portrait ? 0 : 1); Grid.SetRow(_sideScale, portrait ? 1 : 0);
        Grid.SetRowSpan(_main, 1); Grid.SetColumnSpan(_main, 1);
        // Maße des Bedienfelds vor dem Skalieren. Auf schmalen Fenstern bleibt der Ansicht mindestens die Hälfte.
        double width = portrait ? w / _zoom : _settings.PanelWidth > 0 ? Math.Clamp(_settings.PanelWidth, Math.Min(300, w * 0.5 / _zoom), Math.Max(300, (w - 220) / _zoom)) : Math.Min(SideWidth, w * 0.5 / _zoom);
        _side.Width = w > 0 ? width : SideWidth;
        _side.Height = portrait ? (_keyboard > 0 ? h : h * Share) / _zoom : double.NaN;
        _side.BorderThickness = portrait ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
        ((StrokeIcon)_fold.Content!).Kind = (portrait, open) switch { (true, true) => "down", (true, false) => "up", (false, true) => "right", _ => "left" };
        _grip.Portrait = portrait; _grip.IsVisible = open && _keyboard == 0; Grid.SetColumn(_grip, portrait ? 0 : 1); Grid.SetRow(_grip, portrait ? 1 : 0);
        string name = open ? "Bedienfeld ausblenden" : "Bedienfeld einblenden";
        ToolTip.SetTip(_fold, name); AutomationProperties.SetName(_fold, name);
        var fold = (Control)_fold.Parent!;
        fold.HorizontalAlignment = HorizontalAlignment.Right;
        fold.VerticalAlignment = portrait ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        // Schmal reicht der Platz nur für das Symbol
        bool narrow = w / _zoom < 690;
        _generate.SetNarrow(w / _zoom < 780); _results.SetNarrow(w / _zoom < 600);
        if (narrow != _save.Content is StrokeIcon) { _save.Content = narrow ? new StrokeIcon { Kind = "save" } : "Speichern"; _save.Padding = new Thickness(narrow ? 0 : 18, 0); _save.Width = narrow ? 44 : double.NaN; }
        foreach (var p in _pages) p.Arrange(portrait, width);
        foreach (var d in _dialogs) Fit(d.Box, d.Large);
    }

    // ---- Nach der Rückkehr in die App stand das Bedienfeld auf Android manchmal fast ganz außerhalb: Das Gitter kannte seine Breite nicht mehr, bis man es antippte.

    private int _repairs;

    /// <summary>Bekommt das Bedienfeld den Platz, den es braucht?</summary>
    private bool SideFits()
    {
        if (!_sideScale.IsVisible || Bounds.Width <= 0 || Bounds.Height <= 0) return true;
        return Math.Abs(IsPortrait ? _sideScale.Bounds.Height - _side.Height * _zoom : _sideScale.Bounds.Width - _side.Width * _zoom) <= 2;
    }

    /// <summary>Ist ein sichtbarer Teil der Bedienung auf nichts geschrumpft? So fehlten nach einer Pause Bildleiste, Angaben und Pfeile im Bereich Generieren.</summary>
    private bool NothingLost() => Bounds.Width <= 0 || Bounds.Height <= 0 || !_scaled.Any(l => l.Child is { IsVisible: true } && (l.Bounds.Width <= 0 || l.Bounds.Height <= 0) && l.IsAttachedToVisualTree() && l.IsEffectivelyVisible);

    internal bool Fits() => SideFits() && NothingLost();

    private void CheckLayout()
    {
        if (Fits()) { _repairs = 0; return; }
        if (_repairs >= 3) return;   // in winzigen Fenstern passt es nie
        _repairs++; Dispatcher.UIThread.Post(() => { if (!Fits()) Remeasure(); }, DispatcherPriority.Background);
    }

    /// <summary>Anordnung von Grund auf neu berechnen. Alle Teile einzeln: Was dieselbe Größe angeboten bekommt wie zuvor, rechnet sonst nicht neu und behält seinen Fehler.</summary>
    private void Remeasure() { Arrange(); foreach (var c in this.GetSelfAndVisualDescendants().Concat(this.GetVisualAncestors()).OfType<Avalonia.Layout.Layoutable>().ToList()) { c.InvalidateMeasure(); c.InvalidateArrange(); } }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        // Erst nach diesem Layoutdurchgang: Änderungen mittendrin übergeht Avalonia, z. B. beim Drehen des Tablets
        Later();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is { } top) { top.BackRequested += OnBack; top.KeyDown += Keys; }
        if (TopLevel.GetTopLevel(this)?.InputPane is { } keys) keys.StateChanged += (_, _) => { _keyboard = keys.State == Avalonia.Controls.Platform.InputPaneState.Open ? keys.OccludedRect.Height : 0; _root.Margin = new Thickness(0, 0, 0, _keyboard); Later(); };
        ShowTheme(); LayoutUpdated += Laid; _repairs = 0; Dispatcher.UIThread.Post(Remeasure, DispatcherPriority.Loaded);
    }

    private void Laid(object? sender, EventArgs e) => CheckLayout();

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } top) { top.BackRequested -= OnBack; top.KeyDown -= Keys; }
        LayoutUpdated -= Laid; base.OnDetachedFromVisualTree(e);
    }

    private void ShowTheme()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        App.ReportTheme(ActualThemeVariant != ThemeVariant.Light);
        // Auf Android liegt dieser Grund unter der Statusleiste
        if (this.TryFindResource("Bar", ActualThemeVariant, out var brush) && brush is IBrush b) top.Background = b;
    }

    // ------------------------------------------------------------------ Tasten, Hinweise, Zustand

    private void UpdateUndo() { _undo.IsEnabled = _pose.Scene.History.CanUndo; _redo.IsEnabled = _pose.Scene.History.CanRedo; }

    /// <summary>Am Fenster, nicht am Inhalt: Ohne Fokus kämen Tasten sonst nirgends an.</summary>
    private void Keys(object? sender, KeyEventArgs e)
    {
        // In Eingabefeldern gehört Strg+Z dem Text
        if (e.Handled || _dialogs.Count > 0 || e.Source is Visual v && v.FindAncestorOfType<TextBox>(true) != null) { if (e.Key == Key.Escape && _dialogs.Count > 0) { ((IHost)this).Run(LeaveAsync); e.Handled = true; } else if (!e.Handled && _dialogs.Count > 0 && _dialogs[^1].Scale.Child is IGuarded page && e.Source is not TextBox) e.Handled = page.Shortcut(e); return; }
        if (Area == Area.Generate && e.KeyModifiers == KeyModifiers.None && e.Key is (Key.Left or Key.Right)) { _generate.Step(e.Key == Key.Right ? 1 : -1); e.Handled = true; return; }
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || Area != Area.Pose) return;
        if (e.Key == Key.Z && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { _pose.Scene.Undo(); e.Handled = true; }
        else if (e.Key is Key.Y or Key.Z) { _pose.Scene.Redo(); e.Handled = true; }
        else if (e.Key == Key.S) { Do(_pose.SaveAsync); e.Handled = true; }
        else if (e.Key == Key.O) { Do(_pose.OpenAsync); e.Handled = true; }
    }

    private void OnBack(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (_dialogs.Count > 0) { ((IHost)this).Run(LeaveAsync); e.Handled = true; } }

    public void Say(string text, double seconds = 5)
    {
        if (text.Length == 0) { _pill.IsVisible = false; return; }
        _pillText.Text = text; _pill.IsVisible = true; _pillTimer.Stop(); _pillTimer.Interval = TimeSpan.FromSeconds(seconds); _pillTimer.Start();
    }

    IStorageProvider? IHost.Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    public Task<object?> ShowFullAsync(Control body)
    {
        var done = new TaskCompletionSource<object?>(); var scale = new LayoutTransformControl { Child = body, LayoutTransform = Kit.Zoom(_zoom) }; var shade = new Border { Background = Brushes.Black, Child = scale };
        Register(scale); _layers.Children.Add(shade); _dialogs.Add((shade, scale, new Border(), false, done));
        return done.Task;
    }

    public Task<object?> ShowAsync(string title, Control body, bool large = false, params (string Text, object? Result)[] buttons)
    {
        var done = new TaskCompletionSource<object?>();
        var row = new Avalonia.Controls.Primitives.UniformGrid { Rows = 1, ColumnSpacing = 10, Margin = new Thickness(0, 16, 0, 0) };
        for (int i = 0; i < buttons.Length; i++) { var (text, result) = buttons[i]; row.Children.Add(Kit.Button(text, () => Close(result), i == buttons.Length - 1 && result != null ? "go" : null)); }
        var head = Kit.Text(title, "title"); head.Margin = new Thickness(0, 0, 0, 14);
        DockPanel.SetDock(head, Dock.Top); DockPanel.SetDock(row, Dock.Bottom);
        var box = new Border { Padding = new Thickness(20), CornerRadius = new CornerRadius(16), Child = new DockPanel { Children = { head, row, body is ScrollViewer or DockPanel ? body : new ScrollViewer { Name = "Rolle", Padding = new Thickness(0, 0, 12, 0), Content = body } } } };
        Paint(box, Border.BackgroundProperty, "Panel");
        var scale = new LayoutTransformControl { Child = box, LayoutTransform = Kit.Zoom(_zoom), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var shade = new Border { Background = new SolidColorBrush(0xA0000000), Child = scale };
        Register(scale); Fit(box, large);
        _layers.Children.Add(shade); _dialogs.Add((shade, scale, box, large, done));
        return done.Task;
    }

    private void Fit(Border box, bool large)
    {
        double w = Math.Max(200, Bounds.Width / _zoom - 32), h = Math.Max(200, Bounds.Height / _zoom - 40);
        box.Width = Math.Min(large ? 900 : 440, w); box.MaxHeight = h; box.Height = large ? h : double.NaN;
    }

    /// <summary>Esc oder Zurück: obersten Dialog schließen; eine Seite darf vorher nachfragen.</summary>
    private async Task LeaveAsync()
    {
        var top = _dialogs[^1]; if (top.Scale.Child is IGuarded page && !await page.MayCloseAsync()) return;
        if (_dialogs.Count > 0 && ReferenceEquals(_dialogs[^1].Shade, top.Shade)) Close(null);
    }

    public void Close(object? result)
    {
        if (_dialogs.Count == 0) return;
        var d = _dialogs[^1]; _dialogs.RemoveAt(_dialogs.Count - 1);
        _layers.Children.Remove(d.Shade); _scaled.Remove(d.Scale);
        // Inhalt freigeben, damit derselbe Dialog noch einmal gezeigt werden kann
        if (d.Box.Child is DockPanel p) { foreach (var s in p.Children.OfType<ScrollViewer>()) if (s.Name == "Rolle") s.Content = null; p.Children.Clear(); }
        d.Done.TrySetResult(result);
    }

    private async Task MeasureAsync()
    {
        _menu.Flyout?.Hide();
        GoTo(Area.Pose);
        Say("Messlauf: 5 Sekunden drehen, 5 Sekunden Hand ziehen. Bitte so lange nichts antippen.", 10);
        await Ready;
        string text = await Benchmark.RunAsync(_pose.Scene, View, _pose.SetName);
        _pill.IsVisible = false;
        await this.MessageAsync("Ergebnis des Messlaufs", text);
    }

    /// <summary>App kommt nach vorne: Warteschlange fortsetzen und fehlende Bilder nachholen.</summary>
    public void Resumed() { StartLooking(); _repairs = 0; Dispatcher.UIThread.Post(Remeasure, DispatcherPriority.Loaded); if (_hub.Queue.Paused || _hub.Queue.Recovering > 0) _hub.Queue.Resume(); }

    /// <summary>Beim Start: Aufträge, die beim letzten Mal offen blieben.</summary>
    public async Task RestoreQueueAsync()
    {
        if (GenQueue.Pending(_hub.QueueFile) is not { } open || GenQueue.CountOf(open) is 0 and var _) return;
        bool go = await this.ConfirmAsync("Warteschlange", $"Beim letzten Mal waren noch {GenQueue.CountOf(open)} Aufträge offen. Fertige Bilder holt Pose Studio in jedem Fall vom Server. Den Rest auch noch generieren?", "Generieren");
        _hub.Queue.Restore(open, go);
    }

    public void SaveState() { _pose.Store(); _settings.Save(); }

    /// <summary>Programmende am PC: auf die Warteschlange warten, sie wird im Hintergrund geschrieben.</summary>
    public void Finish() { SaveState(); _look.Stop(); _hub.Queue.Saved.Wait(TimeSpan.FromSeconds(10)); _hub.Results.Remember(); _hub.Results.Saved.Wait(TimeSpan.FromSeconds(5)); }

    private void StartLooking() { _look.Start(); _ = _hub.SyncAsync(); }

    /// <summary>App nicht mehr zu sehen: sichern und Speicher zurückgeben.</summary>
    public void Hidden() { _look.Stop(); SaveState(); _hub.Trim(); _ = Task.Run(() => GC.Collect(2, GCCollectionMode.Aggressive, true, true)); }

    private async Task ShowExitsAsync()
    {
        string text = await Task.Run(Device.Exits!); var box = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        if (await ((IHost)this).ShowAsync("Letzte Abbrüche der App", new ScrollViewer { Content = box }, true, ("Kopieren", "copy"), ("Schließen", null)) is "copy" && TopLevel.GetTopLevel(this)?.Clipboard is { } c) { await c.SetTextAsync(text); Say("Kopiert."); }
    }

    /// <summary>Testmodus am PC: Messlauf in einer Kulisse, danach Fensterbild und Zahlen.</summary>
    internal async Task ShotAsync(Window w, string file, string? set)
    {
        await Ready;
        if (set != null) _pose.UseSet(Enum.Parse<Rendering.SetType>(set));
        await Task.Delay(1500);
        string text = await Benchmark.RunAsync(_pose.Scene, View, _pose.SetName);
        await Task.Delay(500);
        File.WriteAllText(file + ".txt", text);
        using var b = new RenderTargetBitmap(new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height));
        b.Render(w); b.Save(file, new PngBitmapEncoderOptions());
    }
}
