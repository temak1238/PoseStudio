using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PoseStudio.Model;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.App;

/// <summary>Bereich „Posieren“. Stufe 1: 3D-Ansicht, Szene und Kamera; Pose, Figur, Kleidung und Haare folgen in Stufe 2.</summary>
internal sealed class PosePage : AreaPage
{
    private static readonly (string Name, double Yaw)[] Views = { ("Vorne", 0), ("3/4", 35), ("Seite", 90), ("Hinten", 180) };

    private readonly Settings _s;
    private readonly History<PoseData> _history = new();
    private readonly TabPanel _side;
    private readonly ComboBox _set;
    private readonly NumberSlider _sun, _direction, _distance, _focal, _pitch;
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };

    public PosePage(Settings s)
    {
        _s = s;
        if (s.Camera is { } cam) Scene.Camera.FromData(cam); else { Scene.Camera.Yaw = 25; Scene.Camera.Pitch = 6; }
        Scene.PoseChanging += (_, before) => _history.Push(before);
        Scene.CameraMoved += ShowCamera;
        Scene.Drawn += _ => { if (Scene.Error is { } e && _error.Text != e) Dispatcher.UIThread.Post(() => _error.Text = e); };
        _history.Changed += () => HistoryChanged?.Invoke();

        // ---- Szene
        var l = s.Light;
        _set = new ComboBox { ItemsSource = SetSettings.Types.Select(t => t.Name).ToArray(), SelectedIndex = Math.Max(0, Array.FindIndex(SetSettings.Types, t => t.Type == s.Set.Type)) };
        Avalonia.Automation.AutomationProperties.SetName(_set, "Kulisse");
        var furnished = Kit.Switch("Innenraum eingerichtet", s.Set.Furnished, v => { s.Set.Furnished = v; Apply(); });
        furnished.IsVisible = s.Set.Type == SetType.Room;
        _set.SelectionChanged += (_, _) => { if (_set.SelectedIndex >= 0) { s.Set.Type = SetSettings.Types[_set.SelectedIndex].Type; furnished.IsVisible = s.Set.Type == SetType.Room; Scene.Governor.Reset(); Apply(); } };
        var look = new Chips("Darstellung", ["Normal", "Cel-Shading", "2D flach", "Strichzeichnung"], 2, l.Toon ? 1 + l.ToonStyle : 0);
        look.Picked += i => { l.Toon = i > 0; l.ToonStyle = Math.Max(0, i - 1); Apply(); };
        var outline = new NumberSlider("Konturstärke", 0, 80, (int)Math.Round(l.OutlineWidth * 10));
        outline.ValueChanged += v => { l.OutlineWidth = v / 10.0; Apply(); };
        var time = new Chips("Tageszeit", DayLight.Times.Select(t => t.Name).ToArray(), 3, DayLight.TimeIndex(l.Elevation));
        _sun = new NumberSlider("Sonnenhöhe in Grad (unter 0 = Nacht)", (int)DayLight.MinElevation, 90, (int)l.Elevation);
        _direction = new NumberSlider("Richtung in Grad", -180, 180, (int)l.Azimuth);
        _sun.ValueChanged += v => { l.Elevation = v; time.Selected = DayLight.TimeIndex(v); Apply(); };
        _direction.ValueChanged += v => { l.Azimuth = v; Apply(); };
        time.Picked += i => { DayLight.SetTime(l, i, s.Set.Type); _sun.Show(l.Elevation); _direction.Show(l.Azimuth); Apply(); };
        NumberSlider Percent(string name, double value, int max, Action<int> set) { var n = new NumberSlider(name, 0, max, (int)value); n.ValueChanged += v => { set(v); Apply(); }; return n; }

        // ---- Kamera
        _distance = new NumberSlider("Abstand in cm", (int)(OrbitCamera.MinDistance * 100), (int)(OrbitCamera.MaxDistance * 100), (int)(Scene.Camera.Distance * 100), 1000);
        _pitch = new NumberSlider("Neigung in Grad", -85, 85, (int)Scene.Camera.Pitch);
        _focal = new NumberSlider("Brennweite in mm", 14, 200, (int)Scene.Camera.FocalLength);
        _distance.ValueChanged += v => { Scene.Camera.Distance = v / 100.0; Scene.Redraw(); };
        _pitch.ValueChanged += v => { Scene.Camera.Pitch = v; Scene.Redraw(); };
        _focal.ValueChanged += v =>
        {
            // Abstand mitführen, damit die Figur gleich groß bleibt
            double before = Math.Tan(Scene.Camera.VerticalFov * Math.PI / 360);
            Scene.Camera.FocalLength = v;
            Scene.Camera.Distance = Math.Clamp(Scene.Camera.Distance * before / Math.Tan(Scene.Camera.VerticalFov * Math.PI / 360), OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
            ShowCamera(); Scene.Redraw();
        };

        Control[] Soon(string text) => [Kit.Text(text + " kommt in Stufe 2.", "dim")];
        _side = new TabPanel("Werkzeuge", 3, s.PoseTab, t => s.PoseTab = t,
            ("Pose", Soon("Die Auswahl der Vorlagen, Hände und Gelenk-Regler")),
            ("Figur", Soon("Die Auswahl von Figur, Körperform und Farben")),
            ("Kleidung", Soon("Die Kleidung")),
            ("Haare", Soon("Die Auswahl der Frisuren")),
            ("Szene", [
                new Section(s, "Szene", "Kulisse", _set, furnished),
                new Section(s, "Szene", "Darstellung", look, outline),
                new Section(s, "Szene", "Licht", time, _sun, _direction, Percent("Helligkeit in %", l.Intensity, 200, v => l.Intensity = v), Percent("Grundhelligkeit in %", l.Ambient, 100, v => l.Ambient = v)),
                new Section(s, "Szene", "Schatten", Kit.Switch("Schatten der Figur", l.CastShadow, v => { l.CastShadow = v; Apply(); }), Percent("Stärke in %", l.ShadowStrength, 100, v => l.ShadowStrength = v), Percent("Weichheit in %", l.Softness, 100, v => l.Softness = v))]),
            ("Kamera", [new Section(s, "Kamera", "Blickwinkel", ViewButtons(2)), new Section(s, "Kamera", "Einstellungen", _distance, _pitch, _focal)]));

        // ---- schwebt über der Ansicht
        var bar = new Border { Classes = { "float" }, Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 } };
        foreach (var (name, yaw) in Views) ((StackPanel)bar.Child).Children.Add(Kit.Button(name, () => Look(yaw)));
        ((StackPanel)bar.Child).Children.Add(Kit.Button("Ganz", Fit));
        Floating = [new LayoutTransformControl { Child = bar, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12) }];
        Main = new Panel { Background = Brush.Parse("#22262F"), Children = { Scene, _error, Floating[0] } };
        _error.Foreground = Brush.Parse("#E8EAF0"); _error.Text = "Figur wird aufgebaut …";
        Apply();
        Ready = BuildAsync();
    }

    public event Action? HistoryChanged;
    public SceneView Scene { get; } = new();
    public LayoutTransformControl[] Floating { get; }
    public override Control Main { get; }
    public override Control Side => _side;
    public Task Ready { get; }
    public string SetName => SetSettings.Types[Math.Max(0, _set.SelectedIndex)].Name;
    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;

    public override void Arrange(bool portrait, double width) => _side.Arrange(width);

    public void UseSet(SetType type) => _set.SelectedIndex = Array.FindIndex(SetSettings.Types, t => t.Type == type);

    /// <summary>Kamera in die Einstellungen übernehmen (Licht und Kulisse stehen dort schon).</summary>
    public void Store() => _s.Camera = Scene.Camera.ToData();

    public void Undo() => Step(_history.Undo);
    public void Redo() => Step(_history.Redo);

    private void Step(Func<PoseData, PoseData?> step)
    {
        if (Scene.Figure is not { } f || step(f.GetPose()) is not { } pose) return;
        f.SetPose(pose);
        Scene.Redraw();
    }

    private UniformGrid ViewButtons(int columns) => Kit.Tiles(columns, [.. Views.Select(v => Kit.Button(v.Name, () => Look(v.Yaw))), Kit.Button("Ganze Figur", Fit)]);

    private void Look(double yaw) { Scene.Camera.Yaw = yaw; Scene.Camera.Pitch = 6; ShowCamera(); Scene.Redraw(); }

    /// <summary>Kamera so setzen, dass die ganze Figur ins Bild passt.</summary>
    private void Fit()
    {
        if (Scene.Figure is not { } f || Scene.Pixels.Height == 0) return;
        double top = f.ComputeMaxY(), bottom = f.ComputeMinY(), aspect = (double)Scene.Pixels.Width / Scene.Pixels.Height;
        Scene.Camera.Target = new G.Point3D(f.PelvisWorld.X, (top + bottom) / 2, f.PelvisWorld.Z);
        Scene.Camera.Distance = Math.Clamp((top - bottom) * 0.6 / Math.Tan(Scene.Camera.VerticalFov * Math.PI / 360) / Math.Min(1, aspect), OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
        ShowCamera(); Scene.Redraw();
    }

    private void ShowCamera() { _distance.Show(Scene.Camera.Distance * 100); _pitch.Show(Scene.Camera.Pitch); _focal.Show(Scene.Camera.FocalLength); }

    private void Apply()
    {
        Scene.Options.Set = _s.Set.Clone(); Scene.Options.Light = _s.Light.Clone();
        Scene.Redraw();
    }

    private async Task BuildAsync()
    {
        try
        {
            var m = await Task.Run(() =>
            {
                var f = new Mannequin();
                f.SetFace(FaceKinds.Anime);
                f.SetFigure(FigureStyle.AnimeFemale, true, new Proportions());
                f.BodyColor = G.Color.FromRgb(0xF2, 0xD4, 0xC2); f.HairColor = G.Color.FromRgb(0x5A, 0x3A, 0x2A);
                f.SetClothing(new ClothingSettings { Top = "tshirt", Bottom = "rock", Shoes = "schuhe" });
                f.SetHair(new HairSettings { Style = "schulter" });
                f.SetPose(Presets.All.First(p => p.Name == "Gehen").ToPose()); f.GroundToFloor();
                return f;
            });
            Scene.Figures.Add(m); _error.Text = "";
            Scene.Redraw();
        }
        catch (Exception ex) { _error.Text = "Die Figur ließ sich nicht aufbauen: " + ex.Message; }
    }
}
