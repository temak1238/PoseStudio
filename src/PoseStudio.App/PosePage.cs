using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.App;

/// <summary>Bereich „Posieren“: 3D-Ansicht mit schwebenden Knöpfen und das Bedienfeld. Die Reiter stehen in den Teildateien.</summary>
internal sealed partial class PosePage : AreaPage
{
    private static readonly string[] Looks = ["Normal", "Cel-Shading", "2D flach", "Strichzeichnung"];

    private readonly Settings _s;
    private readonly IHost _host;
    private readonly List<Group> _groups = new();
    private readonly TabPanel _side;
    private readonly ViewFrame _frame = new();
    private readonly ViewGuides _guides = new();
    private readonly Image _photo = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false };
    private readonly StackPanel _figureChips = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false, Foreground = Brush.Parse("#E8EAF0"), Text = "Figur wird aufgebaut …" };
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly Binder _over;
    private readonly Thumbs _thumbs;
    private readonly PhotoPose _photoPose;
    private readonly Group _joint, _hands, _photoGroup, _figures, _figure, _prop, _cloth, _hair, _set, _back;

    public PosePage(Settings s, IHost host)
    {
        _s = s; _host = host;
        Scene = new Scene(s);
        View = new SceneView(Scene, s);
        Folders = new Folders(s, () => host.Storage);
        Templates = new Templates(s, Folders);
        _thumbs = new Thumbs(s, View);
        _photoPose = new PhotoPose(s.DataFolder ?? Path.Combine(Path.GetTempPath(), "PoseStudio-Neu"));
        _over = new Binder(host, Scene);

        Scene.Changed += () => { Dirty = true; View.Redraw(); if (!_refresh.IsEnabled) _refresh.Start(); };
        Scene.Restructured += () => Dispatcher.UIThread.Post(Restructure);
        Scene.SelectionChanged += () => Dispatcher.UIThread.Post(ShowSelection);
        Scene.Failed += t => Dispatcher.UIThread.Post(() => host.Say(t));
        Scene.History.Changed += () => HistoryChanged?.Invoke();
        View.CameraMoved += () => { Dirty = true; if (!_refresh.IsEnabled) _refresh.Start(); };
        View.Drawn += _ => { if (View.Error is { } e && _message.Text != e) Dispatcher.UIThread.Post(() => _message.Text = e); };
        _refresh.Tick += (_, _) => { _refresh.Stop(); RefreshControls(); };

        Group New(Action<Group> fill) { var g = new Group(() => new Binder(host, Scene), fill); _groups.Add(g); g.Rebuild(); return g; }
        Section Part(string area, string title, Group g) => new(s, area, title, g.Panel);
        _joint = New(FillJoint); _hands = New(FillHands); _photoGroup = New(FillPhoto); _figures = New(FillFigures); _figure = New(FillFigure); _prop = New(FillProp); _cloth = New(FillClothes); _hair = New(FillHair); _set = New(FillSet); _back = New(FillBackground);
        _side = new TabPanel("Werkzeuge", 3, s.PoseTab, t => { s.PoseTab = t; ShowTab(); },
            ("Pose", [Part("Pose", "Vorlagen", New(FillTemplates)), Part("Pose", "Körperteil", _joint), Part("Pose", "Hände", _hands), Part("Pose", "Pose aus Foto", _photoGroup), Part("Pose", "Standort", New(FillPlace)), Part("Pose", "Bedienung", New(FillHandling))]),
            ("Figur", [Part("Figur", "Figuren in der Szene", _figures), Part("Figur", "Aussehen", _figure), Part("Figur", "Proportionen", New(FillProportions)), Part("Figur", "Körperform", New(FillShape)), Part("Figur", "Objekt in der Hand", _prop)]),
            ("Kleidung", [Part("Kleidung", "Kleidung", _cloth)]),
            ("Haare", [Part("Haare", "Frisur", _hair), Part("Haare", "Wind und Schwung", New(FillWind))]),
            ("Szene", [Part("Szene", "Kulisse", _set), Part("Szene", "Darstellung", New(FillLook)), Part("Szene", "Licht", New(FillLight)), Part("Szene", "Schatten", New(FillShadow)), Part("Szene", "Hintergrund", _back)]),
            ("Kamera", [Part("Kamera", "Blickwinkel", New(FillViews)), Part("Kamera", "Einstellungen", New(FillCamera)), Part("Kamera", "Bildausschnitt", New(FillFormat))]));

        // ---- schwebt über der Ansicht
        var bar = new Border { Classes = { "float" }, Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = {
            Kit.Button("Vorne", () => Look(0)), Kit.Button("3/4", () => Look(35)), Kit.Button("Seite", () => Look(90)), Kit.Button("Hinten", () => Look(180)), Kit.Button("Ganz", () => Scene.FitAll(View.Aspect)) } } };
        var look = _over.Combo("Darstellung", Looks, () => LookIndex, i => LookIndex = i); look.Width = 150;
        var format = _over.Combo("Bildformat", FormatNames, () => FormatIndex, i => FormatIndex = i); format.Width = 150;
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Top, Children = { look, format } }; Grid.SetColumn(right, 1);
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = {
            new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = _figureChips, HorizontalAlignment = HorizontalAlignment.Left }, right } };
        Floating = [
            new LayoutTransformControl { Child = bar, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12) },
            new LayoutTransformControl { Child = top, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12) }];
        _guides.Source = GuideData;
        _frame.Children.AddRange([View, _photo, _guides]);
        Main = new Panel { Background = Brush.Parse("#22262F"), ClipToBounds = true, Children = { _frame, _message, Floating[0], Floating[1] } };
        View.SizeChanged += (_, _) => { if (Active && View.Bounds.Height > 0) _aspect = View.Aspect; };
        ShowFormat(); ShowTab(); ShowChips();
        Ready = BuildAsync();
    }

    internal Thumbs ThumbsForTest => _thumbs;
    internal IStorageProvider? StorageForTest => _host.Storage;
    internal async Task UseFolderForTest(IStorageFolder f) => _s.Folder = await f.SaveBookmarkAsync();
    internal Task PhotoForTestAsync() { ShowPhoto(); return PhotoPoseAsync(); }
    public event Action? HistoryChanged;
    public Scene Scene { get; }
    public SceneView View { get; }
    public Folders Folders { get; }
    public Templates Templates { get; }
    public LayoutTransformControl[] Floating { get; }
    public override Control Main { get; }
    public override Control Side => _side;
    public Task Ready { get; }
    /// <summary>Seit dem letzten Speichern hat sich etwas geändert.</summary>
    public bool Dirty { get; set; }
    /// <summary>Breite durch Höhe des Bildausschnitts, auch wenn gerade ein anderer Bereich zu sehen ist.</summary>
    public double SceneAspect => _frame.Aspect > 0 ? _frame.Aspect : _aspect;
    /// <summary>Dieser Bereich ist zu sehen. Die Ansicht selbst bleibt immer aktiv, weil sie auch die Bilder zum Generieren zeichnet.</summary>
    public bool Active { get; set { field = value; foreach (var f in Floating) f.IsVisible = value; _message.IsVisible = value; } } = true;
    private double _aspect = 0.75;
    public string SetName => SetSettings.Types.First(t => t.Type == _s.Set.Type).Name;

    public override void Arrange(bool portrait, double width) => _side.Arrange(width);

    /// <summary>Szene in die Einstellungen übernehmen. Vor dem Aufbau der Figuren bleibt der gespeicherte Stand unberührt.</summary>
    public void Store()
    {
        Dirty = false;
        _s.Camera = Scene.Camera.ToData();
        if (Scene.Figures.Count == 0) return;
        _s.Figures = Scene.Figures.Select(Scene.ToData).ToList(); _s.ActiveFigure = Scene.ActiveIndex;
    }

    private async Task BuildAsync()
    {
        try
        {
            var saved = _s.Figures is { Count: > 0 } f ? f.Select(PoseData.Clone).ToList() : [Default()];
            var built = await Task.Run(() => saved.Select(d => (Scene.Build(d), d.ReferenceImage)).ToList());
            if (_s.DataFolder is { } dir) Images.Prune(dir, saved.Select(d => d.ReferenceImage).Concat([_s.BackgroundImage, _s.SourceImage, _s.Swarm?.InitFile, _s.Swarm?.ControlFile]));
            await LoadBackgroundAsync();
            if (_s.Figures == null) { built[0].Item1.GroundToFloor(); }
            _message.Text = "";
            Scene.Start(built, _s.ActiveFigure);
            Dirty = false;
        }
        catch (Exception ex) { _message.Text = "Die Figuren ließen sich nicht aufbauen: " + ex.Message; }
    }

    private static PoseData Default()
    {
        var p = Presets.All.First(x => x.Name == "Gehen").ToPose();
        p.BodyColor = Scene.Hex(Scene.AnimeSkin); p.HairColor = "#5A3A2A"; p.Prop = new PropSettings();
        p.Figure = new FigureData { Style = FigureStyle.AnimeFemale, Face = FaceKinds.Anime, Proportions = new Proportions { HeightCm = 168 },
            Clothing = new ClothingSettings { Top = "tshirt", Bottom = "rock", Shoes = "schuhe" }, HairStyle = new HairSettings { Style = "schulter" } };
        return p;
    }

    // ================================================================= Nachführen

    private void Restructure()
    {
        foreach (var g in new[] { _figures, _figure, _cloth, _hair, _prop, _photoGroup }) g.Rebuild();
        ShowChips(); ShowPhoto(); RefreshControls();
    }

    private void RefreshControls()
    {
        foreach (var g in _groups) if (g.Panel.IsEffectivelyVisible) g.Bind.Refresh();
        _over.Refresh(); _guides.InvalidateVisual();
    }

    private void ShowTab()
    {
        View.ShowLight = _s.PoseTab == "Szene";
        View.Redraw();
        if (_side != null) Dispatcher.UIThread.Post(RefreshControls, DispatcherPriority.Loaded);
    }

    private void ShowChips()
    {
        _figureChips.Children.Clear();
        for (int i = 0; i < Scene.Figures.Count; i++)
        {
            int k = i; var c = Avalonia.Media.Color.Parse(Scene.Hex(ControlPalette.Figures[i % ControlPalette.Figures.Length]));
            var b = new RadioButton { Classes = { "chip" }, GroupName = "Figuren", IsChecked = i == Scene.ActiveIndex, Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = {
                new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(c), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = $"Figur {i + 1}" } } } };
            Avalonia.Automation.AutomationProperties.SetName(b, $"Figur {i + 1}");
            b.IsCheckedChanged += (_, _) => { if (b.IsChecked == true) Scene.Activate(k); };
            _figureChips.Children.Add(b);
        }
        if (Scene.Figures.Count > 0) _figureChips.Children.Add(Kit.Icon("plus", "Figur hinzufügen", Scene.AddFigure));
    }

    // ================================================================= Darstellung und Format

    private int LookIndex
    {
        get => _s.Light.Toon ? 1 + _s.Light.ToonStyle : 0;
        set { _s.Light.Toon = value > 0; _s.Light.ToonStyle = Math.Max(0, value - 1); View.Governor.Reset(); Scene.Raise(); }
    }

    private static readonly AspectFormat[] Formats = AspectFormat.All.Where(f => !f.IsCustom).ToArray();
    private static readonly string[] FormatNames = ["Ganze Ansicht", .. Formats.Select(f => f.Name)];

    private int FormatIndex { get => 1 + Array.FindIndex(Formats, f => f.Key == _s.Format); set { _s.Format = value <= 0 ? "" : Formats[value - 1].Key; ShowFormat(); Scene.Raise(); } }
    private void ShowFormat() => _frame.Aspect = Formats.FirstOrDefault(f => f.Key == _s.Format)?.Aspect(0, 0) ?? 0;

    private (IReadOnlyList<(string, double)>, bool, double?, Detection.DetectedPose?, Size) GuideData()
    {
        var formats = _s.Guides ? AspectFormat.All.Where(f => _s.Export.Formats.Contains(f.Key) && f.Key != _s.Format)
            .Select(f => (f.IsCustom ? $"{_s.Export.Width}×{_s.Export.Height}" : f.Name.Split(' ')[0], f.Aspect(_s.Export.Width, _s.Export.Height))).ToArray() : [];
        var bg = G.Color.Parse(_s.Background, G.Colors.White);
        return (formats, _s.Set.Type != SetType.None || 0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B > 127, _s.Set.HorizonLine ? SetGeometry.HorizonFraction(Scene.Camera) : null,
            _photo.Source != null && _s.PhotoOpacity > 0 ? Scene.DetectedOf(Scene.Active) : null, _photo.Source is Bitmap b ? new Size(b.PixelSize.Width, b.PixelSize.Height) : default);
    }

    private void Look(double yaw) { Scene.Camera.Yaw = yaw; Scene.Camera.Pitch = 5; Scene.Raise(); }

    // ================================================================= Dateien

    private static readonly FilePickerFileType SceneType = new("Szene (.pose.json)") { Patterns = ["*.pose.json", "*.json"], MimeTypes = ["application/json", "application/octet-stream"] };

    /// <summary>„Speichern“: ohne Nachfrage alles in einen neuen Unterordner, benannt nach der zuletzt gewählten Vorlage.</summary>
    public async Task SaveAsync()
    {
        if (_saving || Scene.Figures.Count == 0) return;
        _saving = true;
        try
        {
            if (await TargetAsync() is not { } folder) return;
            _host.Say("Wird gespeichert …", 60);
            var file = Scene.ToFile(); var (images, info) = await View.RenderAsync(r => Exporter.RenderTemplate(r, Scene, SceneAspect));
            string dir = await SavedScenes.SaveAsync(folder, _s.SceneName, images, info, file);
            _host.Say($"Gespeichert: {dir}", 6);
        }
        catch { _host.Say(""); throw; }
        finally { _saving = false; }
    }

    private bool _saving;

    /// <summary>„Öffnen“: gespeicherte Szenen als Kacheln.</summary>
    public async Task OpenAsync()
    {
        if (await TargetAsync() is not { } folder) return;
        _host.Say("Gespeicherte Szenen werden gesucht …", 60);
        List<SavedScene> list; int older;
        try { (list, older) = await SavedScenes.ListAsync(folder); } finally { _host.Say(""); }
        string hint = older == 0 ? "" : $" {older} ältere Vorlagen enthalten nur Bilder und lassen sich nicht wieder öffnen.";
        if (list.Count == 0) { await _host.MessageAsync("Öffnen", "Hier liegt noch keine gespeicherte Szene. Lege mit „Speichern“ die erste an." + hint); return; }
        var tiles = list.Select(s => new Tile(SavedScenes.Time(s.Folder) is { } t ? $"{s.Name}\n{t:dd.MM.yy HH:mm}" : s.Name, SavedScenes.Time(s.Folder)?.ToString("MMMM yyyy", De) ?? "Ohne Datum", s, _ => SavedScenes.PreviewAsync(s)));
        if (await _host.ShowAsync("Öffnen", new TilePicker(_host, tiles, 160, 160), true, ("Abbrechen", null)) is not SavedScene pick) return;
        Load(await Folders.ReadAsync(pick.Scene), pick.Name); _s.SceneName = pick.Name;
        _host.Say($"„{pick.Name}“ geöffnet. Rückgängig holt die vorigen Figuren zurück." + hint, 7);
    }

    private static readonly System.Globalization.CultureInfo De = System.Globalization.CultureInfo.GetCultureInfo("de-DE");

    private void Load(byte[] data, string name)
    {
        PoseData p;
        try { p = PoseData.FromJson(System.Text.Encoding.UTF8.GetString(data)); }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException) { throw new InvalidDataException($"„{name}“ ist keine Pose-Studio-Szene."); }
        if (p.App != "PoseStudio" || p.Joints.Count == 0 && p.Figures is not { Count: > 0 }) throw new InvalidDataException($"„{name}“ ist keine Pose-Studio-Szene.");
        Scene.FromFile(p); View.Governor.Reset();
    }

    public async Task OpenSceneAsync()
    {
        if (await _host.PickFileAsync("Szene öffnen", SceneType) is not { } f) return;
        Load(f.Data, f.Name);
        _host.Say($"„{f.Name}“ geöffnet. Rückgängig holt die vorigen Figuren zurück.");
    }

    public async Task SaveSceneAsync()
    {
        if (_host.Storage is not { CanSave: true } storage) return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Szene speichern", SuggestedFileName = Folders.SafeName(_s.SceneName) + ".pose.json", DefaultExtension = "json", FileTypeChoices = [SceneType] });
        if (file == null) return;
        await using (var s = await file.OpenWriteAsync()) { if (s.CanSeek) try { s.SetLength(0); } catch (NotSupportedException) { } await s.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Scene.ToFile().ToJson())); }
        _host.Say($"„{file.Name}“ gespeichert.");
    }

    /// <summary>Ordner sicherstellen: am Tablet beim ersten Mal wählen lassen.</summary>
    private async Task<IStorageFolder?> TargetAsync()
    {
        if (Folders.NeedsChoice && !await Folders.ChooseAsync()) return null;
        return await Folders.OpenAsync() ?? throw new IOException("Der gewählte Ordner ist nicht mehr erreichbar. Bitte im Menü neu wählen.");
    }

    public async Task ExportAsync()
    {
        var e = _s.Export;
        if (await _host.ShowAsync("Bild exportieren", Exporter.Panel(_s, e, Folders, _host), true, ("Abbrechen", null), ("Exportieren", true)) is not true) { Scene.Raise(); return; }
        e.Clamp(); Scene.Raise();
        var formats = AspectFormat.All.Where(f => e.Formats.Contains(f.Key)).ToList();
        if (formats.Count == 0 || !(e.Image || e.Pose3D || e.Regions)) throw new InvalidOperationException("Bitte mindestens ein Format und eine Bildart anhaken.");
        if (await TargetAsync() is not { } folder) return;
        string stamp = Exporter.Stamp(); int count = 0;
        foreach (var f in formats)
        {
            _host.Say($"Bild {f.Name} wird erzeugt …", 60);
            foreach (var raw in await View.RenderAsync(r => Exporter.Render(r, Scene, e, f, stamp))) { await Folders.WriteAsync(folder, raw.Name, await Task.Run(() => raw.Encode(e.Quality))); count++; }
        }
        _host.Say($"{count} {(count == 1 ? "Bild" : "Bilder")} gespeichert in: {Folders.Label}", 8);
    }

}
