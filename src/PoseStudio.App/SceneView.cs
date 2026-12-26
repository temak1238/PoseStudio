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
/// verrechnet, damit langsame Schritte nicht nachlaufen. Körperteil antippen = wählen, ziehen = bewegen, Becken ziehen = Figur verschieben,
/// ins Leere ziehen = Kamera drehen, zwei Finger bzw. Mausrad und rechte Maustaste = zoomen und verschieben, Alt + ziehen = Licht.</summary>
public sealed class SceneView : Panel
{
    private readonly Scene _scene;
    private readonly Settings _s;
    private readonly GlSurface _surface;
    private readonly Dictionary<int, Point> _pointers = new();
    private readonly Queue<Action<SceneRenderer>> _jobs = new();
    private double _pdx, _pdy, _px, _py;
    private bool _moved, _multi, _pan, _turn;
    private Point _down, _last;
    private double _lastSpan;
    private Mode _mode;
    private Joint? _joint;
    private G.Vector3D? _ikRel;
    private G.Point3D? _ground;

    private enum Mode { None, Orbit, Joint, Figure, Prop, Light }

    private PoseDragger Drag => _scene.Drag;
    public OrbitCamera Camera => _scene.Camera;
    public Mannequin? Figure => _scene.Active;

    /// <summary>Wird vor jedem Bild aufgerufen (Messlauf); true = gleich noch ein Bild.</summary>
    public Func<bool>? BeforeFrame { get; set; }
    /// <summary>Kamera mit Finger, Maus oder Mausrad bewegt.</summary>
    public event Action? CameraMoved;
    /// <summary>Nach jedem Bild: Zeit zum Zeichnen in ms.</summary>
    public event Action<double>? Drawn;
    public FrameGovernor Governor { get; } = new();
    /// <summary>Sonne mit Strahl zeigen (nie im Export).</summary>
    public bool ShowLight { get; set; }
    public double LastStepMs { get; private set; }
    public string Chip { get; private set; } = "";
    public string? Error { get; private set; }
    public PixelSize Pixels { get; private set; }
    public double Aspect => Bounds.Height > 0 ? Bounds.Width / Bounds.Height : 1;

    public SceneView(Scene scene, Settings settings)
    {
        _scene = scene; _s = settings;
        _rest.Tick += (_, _) => { _rest.Stop(); _moving = false; Redraw(); };
        Background = Brushes.Transparent;   // sonst nicht für Zeiger treffbar
        Focusable = true;
        Children.Add(_surface = new GlSurface(this) { IsHitTestVisible = false });
    }

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private double _lastFrame, _lastCpu;
    private bool _moving;

    /// <summary>Bewegung läuft: bei Bedarf gröber zeichnen, kurz nach der letzten Änderung wieder in voller Schärfe.</summary>
    private void Moving() { _moving = true; _rest.Stop(); _rest.Start(); Redraw(); }

    public void Redraw() => _surface.RequestNextFrameRendering();

    /// <summary>Etwas mit dem Renderer der Ansicht erzeugen (Vorschaubilder, Export); läuft vor dem nächsten Bild.</summary>
    public Task<T> RenderAsync<T>(Func<SceneRenderer, T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _jobs.Enqueue(r => { try { done.TrySetResult(work(r)); } catch (Exception ex) { done.TrySetException(ex); } });
        Redraw();
        return done.Task;
    }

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
            owner.Drag.Width = w; owner.Drag.Height = h;
            if (owner._jobs.TryDequeue(out var job)) job(_renderer);
            try
            {
                bool more = owner.BeforeFrame?.Invoke() == true, moving = more || owner._moving;
                double now = owner._clock.Elapsed.TotalMilliseconds;
                if (moving) owner.Governor.Frame(now - owner._lastFrame, owner._lastCpu);
                owner._lastFrame = now;
                owner.LastStepMs = 0;
                owner.ApplyMove();
                var sw = Stopwatch.StartNew();
                var o = owner._scene.Options(false);
                if (owner.ShowLight && o.Light.ShowSource) o.Extras = owner._scene.LightMarker();
                _renderer.DrawToScreen(owner._scene.Figures, owner.Camera, o, w, h, (uint)fb, moving ? owner.Governor.Quality : 1);
                owner._lastCpu = sw.Elapsed.TotalMilliseconds + owner.LastStepMs;
                owner.Drawn?.Invoke(sw.Elapsed.TotalMilliseconds);
                if (more || owner._jobs.Count > 0) RequestNextFrameRendering();
            }
            catch (Exception ex) { owner.Error = "Zeichnen: " + ex.Message; owner.Drawn?.Invoke(0); }
        }
    }

    // ================================================================= Gesten

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();   // Zahlenfelder übernehmen ihre Eingabe, Tastenkürzel wirken wieder
        var p = e.GetPosition(this); e.Pointer.Capture(this);
        _pointers[e.Pointer.Id] = p;
        if (_pointers.Count > 1) { _multi = true; _mode = Mode.None; _scene.Interact(false); (_last, _lastSpan) = Center(); return; }
        _multi = _moved = false; _down = _last = p; _pdx = _pdy = 0;
        _pan = e.GetCurrentPoint(this).Properties.IsRightButtonPressed;
        _turn = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (_pan) _mode = Mode.None;
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) _mode = Mode.Light;
        else Down(p.X * Scale, p.Y * Scale, e.KeyModifiers.HasFlag(KeyModifiers.Control), e.Pointer.Type == PointerType.Mouse);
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
            if (_lastSpan > 10 && span > 10) _scene.SetDistance(Camera.Distance * _lastSpan / span);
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

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) { base.OnPointerWheelChanged(e); _scene.SetDistance(Camera.Distance * Math.Pow(0.9, e.Delta.Y)); Moving(); CameraMoved?.Invoke(); }

    private void End(IPointer pointer, bool released)
    {
        if (!_pointers.Remove(pointer.Id) || _pointers.Count > 0) return;
        ApplyMove();
        if (released && !_moved && !_multi && !_pan)
        {
            if (_mode == Mode.Prop) _scene.SelectProp();
            else if (_mode is Mode.Joint or Mode.Figure or Mode.Orbit && (_joint == null || Figure?.Joints.Contains(_joint) == true)) _scene.Select(_joint);
        }
        _mode = Mode.None; _scene.Interact(false); _scene.Raise();
    }

    private (Point, double) Center()
    {
        var a = _pointers.Values.ToArray();
        var c = new Point(a.Average(p => p.X), a.Average(p => p.Y));
        return (c, a.Length < 2 ? 0 : Math.Sqrt(Math.Pow(a[0].X - a[1].X, 2) + Math.Pow(a[0].Y - a[1].Y, 2)));
    }

    private void Pan(double dx, double dy)
    {
        double perPx = 2 * Camera.Distance * Math.Tan(Camera.VerticalFov * Math.PI / 360) / Math.Max(1, Pixels.Height);
        Camera.Target = Camera.Target - Camera.Right * (dx * perPx) + Camera.Up * (dy * perPx);
    }

    /// <summary>Zeiger aufgesetzt (Bildpunkte): Objekt, Körperteil oder ins Leere?</summary>
    /// <param name="keep">Strg: ins Leere gezogen bewegt das schon gewählte Körperteil.</param>
    public void Down(double x, double y, bool keep = false, bool mouse = false)
    {
        _ikRel = null; _ground = null; _joint = null; _mode = Mode.Orbit; _pushed = false;
        if (Figure is not { } m) return;
        var hit = Drag.Pick(_s.PickFigures ? _scene.Figures : [m], x, y);
        var fig = hit?.Figure ?? m;
        // Dünne Klingen und Stäbe: auch knapp daneben zählt, mit dem Finger großzügiger als mit der Maus
        bool prop = hit is { IsProp: true } || fig.Prop.Active && Drag.NearProp(fig, x, y, (hit == null ? 24 : 10) * Scale * (mouse ? 0.35 : 1));
        if (!prop && hit?.Joint == null) { if (keep && m.Selected is { } sel) { _joint = sel; _mode = Mode.Joint; } return; }
        if (!ReferenceEquals(fig, m)) _scene.Activate(_scene.Figures.IndexOf(fig));
        if (prop) { _mode = Mode.Prop; return; }
        _joint = hit!.Joint; _mode = _joint!.Id == "pelvis" ? Mode.Figure : Mode.Joint;
        if (_mode == Mode.Figure) _ground = Drag.GroundHit(x, y);
    }

    private bool _pushed;

    /// <summary>Ziehen beenden (Messlauf).</summary>
    public void Release() { _mode = Mode.None; _joint = null; _pdx = _pdy = 0; _scene.Interact(false); }

    /// <summary>Weg des Zeigers vormerken (Messlauf).</summary>
    public void Move(double dx, double dy, double x, double y) { _pdx += dx; _pdy += dy; _px = x; _py = y; }

    private void ApplyMove()
    {
        if (_pdx == 0 && _pdy == 0) return;
        double dx = _pdx, dy = _pdy; _pdx = _pdy = 0;
        switch (_mode)
        {
            case Mode.None: return;
            case Mode.Orbit: Camera.Yaw = Scene.Angle(Camera.Yaw - dx * 0.25); Camera.Pitch = Math.Clamp(Camera.Pitch + dy * 0.25, -85, 85); return;
            case Mode.Light:
                _scene.Light.Azimuth = Scene.Angle(_scene.Light.Azimuth + dx * 0.4);
                _scene.Light.Elevation = Math.Clamp(_scene.Light.Elevation - dy * 0.3, DayLight.MinFor(_scene.Set.Type), 90);
                _scene.Raise(); return;
        }
        if (Figure is not { } m) return;
        var sw = Stopwatch.StartNew();
        if (!_pushed) { _pushed = true; if (BeforeFrame == null) _scene.Push(null); _scene.Interact(true); if (_joint != null && _mode == Mode.Joint && !ReferenceEquals(m.Selected, _joint)) _scene.Select(_joint); }
        bool ok = _scene.Safe(m, () =>
        {
            if (_mode == Mode.Figure) Drag.DragFigure(m, _px, _py, ref _ground);
            else if (_mode == Mode.Prop)
            {
                if (_turn) { var p = m.Prop; p.Yaw = Scene.Angle(p.Yaw + dx * 0.6); p.Pitch = Scene.Angle(p.Pitch + dy * 0.6); p.Clamp(); m.SetProp(p); }
                else Drag.DragProp(m, dx, dy);
            }
            else if (_joint is { } j) { if (PoseDragger.IsLimbEnd(j) && !m.HandHoldsProp(j)) Drag.DragLimbEnd(m, j, dx, dy, ref _ikRel); else Drag.FollowPointer(m, j, dx, dy); }
            m.Update();
            if (_mode == Mode.Joint && _s.AutoGround) m.GroundToFloor();
        });
        if (!ok) _mode = Mode.None;
        LastStepMs = sw.Elapsed.TotalMilliseconds;
        _scene.Raise();
    }

    /// <summary>Bildpunkt eines Gelenks (für den Messlauf).</summary>
    public Point Project(string joint) { var p = Drag.ToScreen(Figure![joint].World.Transform(new G.Point3D(0, 0, 0))); return new Point(p.X, p.Y); }
}
