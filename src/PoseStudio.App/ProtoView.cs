using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PoseStudio.Model;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.App;

/// <summary>Stufe 0: Probiert die 3D-Ansicht in Avalonia aus – mit schwebendem Bedienfeld, Größe der Bedienung ohne Neustart und Messlauf.</summary>
public sealed class ProtoView : UserControl
{
    private static readonly IBrush Surface = Brush.Parse("#E6161920"), Line = Brush.Parse("#2E3442"), Soft = Brush.Parse("#C9CED8");
    private readonly SceneView _scene = new();
    private readonly TextBlock _info = new() { Foreground = Brush.Parse("#E8EAF0"), FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _result = new() { Foreground = Brush.Parse("#E8EAF0"), FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly LayoutTransformControl _scaler = new();
    private readonly ComboBox _set = new() { HorizontalAlignment = HorizontalAlignment.Stretch }, _look = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Slider _sun = new() { Minimum = -60, Maximum = 90, Value = 45 };
    private readonly Button _run = new() { Content = "Messlauf starten (10 Sekunden)", HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private string _selected = "Nichts gewählt";
    private double _lastFrame, _lastInfo, _gapSum, _drawSum; private int _gaps;
    private TaskCompletionSource<string>? _measure;

    public static string Runtime => Type.GetType("Mono.Runtime") != null ? "Mono" : "CoreCLR";

    public ProtoView()
    {
        Background = Brush.Parse("#22262F");
        _set.ItemsSource = SetSettings.Types.Select(t => t.Name).ToList();
        _look.ItemsSource = new[] { "Normal", "Cel-Shading", "2D flach", "Strichzeichnung" };
        _set.SelectedIndex = Array.FindIndex(SetSettings.Types, t => t.Type == SetType.Forest); _look.SelectedIndex = 0;
        _set.SelectionChanged += (_, _) => Apply(); _look.SelectionChanged += (_, _) => Apply(); _sun.ValueChanged += (_, _) => Apply();

        var size = new Slider { Minimum = 60, Maximum = 130, Value = 100, TickFrequency = 5, IsSnapToTickEnabled = true };
        var sizeText = Label("Größe der Bedienung: 100 %");
        size.ValueChanged += (_, e) =>
        {
            sizeText.Text = $"Größe der Bedienung: {e.NewValue:0} %";
            _scaler.LayoutTransform = Math.Abs(e.NewValue - 100) < 0.1 ? null : new ScaleTransform(e.NewValue / 100, e.NewValue / 100);
        };
        var cams = new UniformGrid { Columns = 4 };
        foreach (var (name, yaw) in new[] { ("Vorne", 0.0), ("3/4", 35.0), ("Seite", 90.0), ("Hinten", 180.0) })
        {
            var b = new Button { Content = name, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, MinHeight = 44, Margin = new Thickness(2) };
            b.Click += (_, _) => { _scene.Camera.Yaw = yaw; _scene.Camera.Pitch = 6; _scene.Redraw(); };
            cams.Children.Add(b);
        }
        _run.Click += async (_, _) => { _run.IsEnabled = false; _result.Text = await MeasureAsync(); _result.IsVisible = true; _run.IsEnabled = true; };

        var body = new StackPanel { Spacing = 8, Children = { Label("Kulisse"), _set, Label("Darstellung"), _look, Label("Sonnenhöhe (unter 0 = Nacht)"), _sun, sizeText, size, cams, _run, _result } };
        var fold = new ToggleButton { Content = "Bedienfeld", IsChecked = true, MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        fold.IsCheckedChanged += (_, _) => body.IsVisible = fold.IsChecked == true;
        // schwebt über der 3D-Ansicht: prüft, ob Bedienelemente darüber sauber gezeichnet werden
        _scaler.Child = new Border { Width = 320, Background = Surface, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(14),
            Child = new StackPanel { Spacing = 10, Children = { fold, new ScrollViewer { Content = body, MaxHeight = 620 } } } };
        _scaler.HorizontalAlignment = HorizontalAlignment.Right; _scaler.VerticalAlignment = VerticalAlignment.Top; _scaler.Margin = new Thickness(14);
        Content = new Grid { Children = { _scene, _scaler,
            new Border { Child = _info, IsHitTestVisible = false, Background = Surface, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8), Margin = new Thickness(14), MaxWidth = 420,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom } } };
        _scene.Selected += n => { _selected = n; Dispatcher.UIThread.Post(ShowInfo); };
        _scene.Drawn += OnDrawn;
        _info.Text = "Figur wird aufgebaut …";
        Apply();
        _scene.Note("Oberfläche angelegt");
        Ready = BuildAsync();
    }

    public Task Ready { get; }

    private static TextBlock Label(string t) => new() { Text = t, Foreground = Soft, FontSize = 13 };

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
            _scene.Note("Figur fertig"); _scene.Figures.Add(m); _scene.Redraw(); ShowInfo();
        }
        catch (Exception ex) { _info.Text = "Figur: " + ex; }
    }

    private void Apply()
    {
        _scene.Options.Set = new SetSettings { Type = SetSettings.Types[Math.Max(0, _set.SelectedIndex)].Type };
        _scene.Options.Light = new LightSettings { Azimuth = 50, Elevation = _sun.Value, Toon = _look.SelectedIndex > 0, ToonStyle = Math.Max(0, _look.SelectedIndex - 1) };
        _scene.Redraw();
    }

    private void OnDrawn(double ms)
    {
        double now = _clock.Elapsed.TotalMilliseconds, gap = now - _lastFrame; _lastFrame = now;
        if (gap < 250) { _gapSum += gap; _drawSum += ms; _gaps++; }
        if (now - _lastInfo > 500) { _lastInfo = now; Dispatcher.UIThread.Post(ShowInfo); }
    }

    private void ShowInfo()
    {
        var px = _scene.Pixels;
        string speed = _gaps > 0 ? $"{1000 * _gaps / Math.Max(1, _gapSum):0} Bilder/s, Zeichnen {_drawSum / _gaps:0.0} ms, Zieh-Schritt {_scene.LastStepMs:0} ms" : "";
        _gapSum = _drawSum = 0; _gaps = 0;
        _info.Text = $"{_selected}\n{speed}\n{px.Width} × {px.Height}, {Runtime}\n{_scene.Chip}" + (_scene.Error is { } e ? "\nFEHLER " + e : "");
    }

    /// <summary>5 s Kamera drehen, 5 s Hand im Kreis ziehen; meldet Bilder je Sekunde und die langsamsten Bilder.</summary>
    public Task<string> MeasureAsync()
    {
        if (_scene.Figure is not { } fig) return Task.FromResult("Figur noch nicht bereit.");
        _measure = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pose = fig.GetPose(); double yaw = _scene.Camera.Yaw, start = _clock.Elapsed.TotalMilliseconds, last = start;
        var turn = new List<double>(); var drag = new List<double>(); var steps = new List<double>(); var draws = new List<double>(); int phase = 0; Point at = default; double angle = 0;
        void Took(double ms) => draws.Add(ms);
        _scene.Drawn += Took;
        _scene.BeforeFrame = () =>
        {
            double now = _clock.Elapsed.TotalMilliseconds, gap = now - last, t = now - start; last = now;
            if (t < 5000) { if (t > 500) turn.Add(gap); _scene.Camera.Yaw = yaw + t * 0.036; return true; }
            if (phase == 0) { phase = 1; _scene.Camera.Yaw = yaw; at = _scene.Project("wrist_l"); _scene.Down(at.X, at.Y); return true; }
            if (t < 10000)
            {
                if (t > 5500) { drag.Add(gap); steps.Add(_scene.LastStepMs); }
                double r = _scene.Pixels.Height * 0.06, a = angle; angle += gap * 0.004;
                double dx = r * (Math.Cos(angle) - Math.Cos(a)), dy = r * (Math.Sin(angle) - Math.Sin(a));
                at = new Point(at.X + dx, at.Y + dy); _scene.Move(dx, dy, at.X, at.Y);
                return true;
            }
            _scene.BeforeFrame = null; _scene.Drawn -= Took; _scene.Down(-1, -1); fig.SetPose(pose); fig.GroundToFloor(); fig.Select(null);
            string Line(string n, List<double> g) => g.Count == 0 ? $"{n}: keine Bilder" : $"{n}: {1000 / g.Average():0} Bilder/s, langsamste {g.OrderDescending().Take(Math.Max(1, g.Count / 50)).Average():0} ms";
            string text = $"{Line("Drehen", turn)}\n{Line("Hand ziehen", drag)}\nZieh-Schritt {(steps.Count > 0 ? steps.Average() : 0):0.0} ms, Zeichnen {draws.DefaultIfEmpty().Average():0.0} ms\n{SetSettings.Types[_set.SelectedIndex].Name}, {_scene.Pixels.Width} × {_scene.Pixels.Height}, {Runtime}"
                + (_scene.Error is { } e ? "\nFEHLER " + e : "");
            _measure?.TrySetResult(text);
            return true;
        };
        _scene.Redraw();
        return _measure.Task;
    }

    /// <summary>Testmodus am PC.</summary>
    public async Task ShotAsync(Window w, string file, string? set)
    {
        await Ready;
        if (set != null) _set.SelectedIndex = Array.FindIndex(SetSettings.Types, t => t.Type == Enum.Parse<SetType>(set));
        await Task.Delay(1500);
        string text = await MeasureAsync();
        _result.Text = text; _result.IsVisible = true; await Task.Delay(1200);
        File.WriteAllText(file + ".txt", text + "\n" + _info.Text);
        w.CaptureRenderedFrameTo(file);
    }
}

internal static class WindowShot
{
    /// <summary>Fensterinhalt als PNG (ohne die OpenGL-Fläche, falls Avalonia sie nicht mitzeichnet).</summary>
    public static void CaptureRenderedFrameTo(this Window w, string file)
    {
        using var b = new RenderTargetBitmap(new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height));
        b.Render(w); b.Save(file);
    }
}
