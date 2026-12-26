using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using Silk.NET.OpenGLES;
using G = PoseStudio.Geometry;

namespace PoseStudio.App;

/// <summary>3D-Ansicht der Szene mit Gesten. Alles läuft im Oberflächen-Thread: Zeigerwege werden gesammelt und einmal je Bild
/// verrechnet, damit langsame Schritte nicht nachlaufen. Körperteil antippen = wählen, ziehen = bewegen, ins Leere ziehen = drehen,
/// zwei Finger bzw. Mausrad und rechte Maustaste = zoomen und verschieben.</summary>
public sealed class SceneView : Panel
{
    private readonly GlSurface _surface;
    private readonly PoseDragger _drag;
    private readonly Dictionary<int, Point> _pointers = new();
    private double _pdx, _pdy, _px, _py;
    private bool _moved, _multi, _pan;
    private Point _down, _last;
    private double _lastSpan;
    private Mode _mode;
    private Joint? _joint;
    private G.Vector3D? _ikRel;
    private G.Point3D? _ground;

    private enum Mode { None, Orbit, Joint, Figure }

    public List<Mannequin> Figures { get; } = new();
    public OrbitCamera Camera { get; } = new() { Yaw = 25, Pitch = 6, Distance = 5.2, Target = new G.Point3D(0, 0.95, 0) };
    public GlSceneOptions Options { get; } = new() { Floor = false };
    public Mannequin? Figure => Figures.Count > 0 ? Figures[0] : null;

    /// <summary>Wird vor jedem Bild aufgerufen (Messlauf); true = gleich noch ein Bild.</summary>
    public Func<bool>? BeforeFrame { get; set; }
    /// <summary>Pose, bevor das Ziehen eines Körperteils beginnt (für „Rückgängig“).</summary>
    public event Action<Mannequin, PoseData>? PoseChanging;
    /// <summary>Kamera mit Finger, Maus oder Mausrad bewegt.</summary>
    public event Action? CameraMoved;
    public FrameGovernor Governor { get; } = new();
    /// <summary>Nach jedem Bild: Zeit zum Zeichnen in ms.</summary>
    public event Action<double>? Drawn;
    public event Action<string>? Selected;
    public double LastStepMs { get; private set; }
    public string Chip { get; private set; } = "";
    public string? Error { get; private set; }
    public PixelSize Pixels { get; private set; }

    public SceneView()
    {
        _drag = new PoseDragger { Camera = Camera };
        _rest.Tick += (_, _) => { _rest.Stop(); _moving = false; Redraw(); };
        Background = Brushes.Transparent;   // sonst nicht für Zeiger treffbar
        Children.Add(_surface = new GlSurface(this) { IsHitTestVisible = false });
    }

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private double _lastFrame, _lastCpu;
    private bool _moving, _pushed;

    /// <summary>Bewegung läuft: bei Bedarf gröber zeichnen, kurz nach der letzten Änderung wieder in voller Schärfe.</summary>
    private void Moving() { _moving = true; _rest.Stop(); _rest.Start(); Redraw(); }

    public void Redraw() => _surface.RequestNextFrameRendering();

    private double Scale => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    // ================================================================= Zeichnen

    private sealed class GlSurface(SceneView owner) : OpenGlControlBase
    {
        private SceneRenderer? _renderer;

        protected override void OnOpenGlInit(GlInterface gl)
        {
            try
            {
                var api = OperatingSystem.IsAndroid() ? GlLoader.ForAndroid() : GL.GetApi(n => gl.GetProcAddress(n));
                _renderer = new SceneRenderer(api);
                owner.Chip = $"{gl.Renderer}, {GlVersion.Type} {GlVersion.Major}.{GlVersion.Minor}";
                owner.Error = null;
            }
            catch (Exception ex) { owner.Error = "OpenGL: " + ex.Message; }
        }

        protected override void OnOpenGlDeinit(GlInterface gl) { try { _renderer?.Dispose(); } catch { } _renderer = null; }

        /// <summary>Kontext verloren (z. B. App im Hintergrund): alte Objekte sind ungültig, nicht freigeben.</summary>
        protected override void OnOpenGlLost() { _renderer = null; base.OnOpenGlLost(); }

        protected override void OnOpenGlRender(GlInterface gl, int fb)
        {
            if (_renderer == null) return;
            double s = owner.Scale;
            int w = Math.Max(1, (int)(Bounds.Width * s)), h = Math.Max(1, (int)(Bounds.Height * s));
            owner.Pixels = new PixelSize(w, h);
            owner._drag.Width = w; owner._drag.Height = h;
            try
            {
                bool more = owner.BeforeFrame?.Invoke() == true, moving = more || owner._moving;
                double now = owner._clock.Elapsed.TotalMilliseconds;
                if (moving) owner.Governor.Frame(now - owner._lastFrame, owner._lastCpu);
                owner._lastFrame = now;
                owner.LastStepMs = 0;
                owner.ApplyMove();
                var sw = Stopwatch.StartNew();
                _renderer.DrawToScreen(owner.Figures, owner.Camera, owner.Options, w, h, (uint)fb, moving ? owner.Governor.Quality : 1);
                owner._lastCpu = sw.Elapsed.TotalMilliseconds + owner.LastStepMs;
                owner.Drawn?.Invoke(sw.Elapsed.TotalMilliseconds);
                if (more) RequestNextFrameRendering();
            }
            catch (Exception ex) { owner.Error = "Zeichnen: " + ex.Message; owner.Drawn?.Invoke(0); }
        }
    }

    // ================================================================= Gesten

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this); e.Pointer.Capture(this);
        _pointers[e.Pointer.Id] = p;
        if (_pointers.Count > 1) { _multi = true; _mode = Mode.None; (_last, _lastSpan) = Center(); return; }
        _multi = _moved = false; _down = _last = p; _pdx = _pdy = 0;
        _pan = e.GetCurrentPoint(this).Properties.IsRightButtonPressed;
        if (!_pan) Down(p.X * Scale, p.Y * Scale); else _mode = Mode.None;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_pointers.ContainsKey(e.Pointer.Id)) return;
        var p = e.GetPosition(this); _pointers[e.Pointer.Id] = p;
        double s = Scale;
        if (_multi)
        {
            if (_pointers.Count < 2) return;
            var (c, span) = Center();
            if (_lastSpan > 10 && span > 10) Zoom(_lastSpan / span);
            Pan((c.X - _last.X) * s, (c.Y - _last.Y) * s);
            (_last, _lastSpan) = (c, span);
        }
        else
        {
            if (!_moved && Math.Abs(p.X - _down.X) + Math.Abs(p.Y - _down.Y) > (e.Pointer.Type == PointerType.Mouse ? 3 : 10)) _moved = true;
            if (_moved && _pan) Pan((p.X - _last.X) * s, (p.Y - _last.Y) * s);
            else if (_moved) { _pdx += (p.X - _last.X) * s; _pdy += (p.Y - _last.Y) * s; _px = p.X * s; _py = p.Y * s; }
            _last = p;
        }
        Moving();
        if (_multi || _pan || _mode == Mode.Orbit) CameraMoved?.Invoke();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); End(e.Pointer, true); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); End(e.Pointer, false); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) { base.OnPointerWheelChanged(e); Zoom(Math.Pow(0.9, e.Delta.Y)); Moving(); CameraMoved?.Invoke(); }

    private void End(IPointer pointer, bool released)
    {
        if (!_pointers.Remove(pointer.Id) || _pointers.Count > 0) return;
        if (released && !_moved && !_multi && !_pan && Figure is { } m && (_joint == null || m.Joints.Contains(_joint)))
        {
            m.Select(_joint);
            Selected?.Invoke(_joint?.Name ?? "Nichts gewählt");
        }
        ApplyMove(); _mode = Mode.None; Redraw();
    }

    private (Point, double) Center()
    {
        var a = _pointers.Values.ToArray();
        var c = new Point(a.Average(p => p.X), a.Average(p => p.Y));
        return (c, a.Length < 2 ? 0 : Math.Sqrt(Math.Pow(a[0].X - a[1].X, 2) + Math.Pow(a[0].Y - a[1].Y, 2)));
    }

    private void Zoom(double f) => Camera.Distance = Math.Clamp(Camera.Distance * f, OrbitCamera.MinDistance, OrbitCamera.MaxDistance);

    private void Pan(double dx, double dy)
    {
        double perPx = 2 * Camera.Distance * Math.Tan(Camera.VerticalFov * Math.PI / 360) / Math.Max(1, Pixels.Height);
        Camera.Target = Camera.Target - Camera.Right * (dx * perPx) + Camera.Up * (dy * perPx);
    }

    /// <summary>Zeiger aufgesetzt (Bildpunkte): Körperteil getroffen oder ins Leere?</summary>
    public void Down(double x, double y)
    {
        _ikRel = null; _ground = null; _joint = null; _mode = Mode.Orbit;
        if (Figure == null || _drag.Pick(Figures, x, y)?.Joint is not { } j) return;
        _pushed = false; _joint = j; _mode = j.Id == "pelvis" ? Mode.Figure : Mode.Joint;
        if (_mode == Mode.Figure) _ground = _drag.GroundHit(x, y);
    }

    /// <summary>Ziehen beenden (Messlauf).</summary>
    public void Release() { _mode = Mode.None; _joint = null; _pdx = _pdy = 0; }

    /// <summary>Weg des Zeigers vormerken (Messlauf).</summary>
    public void Move(double dx, double dy, double x, double y) { _pdx += dx; _pdy += dy; _px = x; _py = y; }

    private void ApplyMove()
    {
        if (_pdx == 0 && _pdy == 0) return;
        double dx = _pdx, dy = _pdy; _pdx = _pdy = 0;
        if (_mode == Mode.Orbit) { Camera.Yaw -= dx * 0.25; Camera.Pitch = Math.Clamp(Camera.Pitch + dy * 0.25, -85, 85); return; }
        if (_mode == Mode.None || Figure is not { } m) return;
        var sw = Stopwatch.StartNew(); var before = m.GetPose();
        if (!_pushed && BeforeFrame == null) PoseChanging?.Invoke(m, before);
        _pushed = true;
        try
        {
            if (_mode == Mode.Figure) _drag.DragFigure(m, _px, _py, ref _ground);
            else if (_joint is { } j)
            {
                if (!ReferenceEquals(m.Selected, j)) { m.Select(j); Selected?.Invoke(j.Name); }
                if (PoseDragger.IsLimbEnd(j)) _drag.DragLimbEnd(m, j, dx, dy, ref _ikRel); else _drag.FollowPointer(m, j, dx, dy);
            }
            m.Update();
            if (_mode == Mode.Joint) m.GroundToFloor();
        }
        catch (Exception ex) { m.SetPose(before); _mode = Mode.None; Error = "Ziehen: " + ex.Message; }
        LastStepMs = sw.Elapsed.TotalMilliseconds;
    }

    /// <summary>Bildpunkt eines Gelenks (für den Messlauf).</summary>
    public Point Project(string joint) { var p = _drag.ToScreen(Figure![joint].World.Transform(new G.Point3D(0, 0, 0))); return new Point(p.X, p.Y); }
}
