using Android.Content;
using Android.Opengl;
using Android.Views;
using Javax.Microedition.Khronos.Opengles;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using EGLConfig = Javax.Microedition.Khronos.Egl.EGLConfig;
using G = PoseStudio.Geometry;

namespace PoseStudio.Mobile;

/// <summary>Achse eines Gelenks für die Regler (Schnappschuss aus dem GL-Thread).</summary>
public sealed record AxisUi(string Key, string Label, double Min, double Max, double Value);

/// <summary>Ausgewähltes Gelenk für die Seitenleiste.</summary>
public sealed record JointUi(string Id, string Name, IReadOnlyList<AxisUi> Axes, bool Limb);

/// <summary>3D-Ansicht der Figur mit dem OpenGL-ES-Renderer. Figur, Kamera und Auswahl gehören dem GL-Thread:
/// Änderungen laufen über <see cref="Change"/>, Rückmeldungen an die Oberfläche über Ereignisse (im GL-Thread
/// ausgelöst, der Empfänger wechselt selbst in den UI-Thread).
/// Gesten: Körperteil antippen = auswählen; am Körper ziehen = Gelenk bewegen (Hand/Fuß per IK, Becken verschiebt die
/// Figur); ins Leere ziehen = Kamera drehen; zwei Finger = zoomen und verschieben.</summary>
public sealed class FigureView : GLSurfaceView, GLSurfaceView.IRenderer
{
    private SceneRenderer? _renderer;
    private int _w, _h;
    private string _chip = "";
    private readonly PoseDragger _drag;
    private readonly List<(Mannequin Fig, PoseData Pose)> _undo = new(), _redo = new();

    /// <summary>Alle Figuren der Szene; bearbeitet wird die aktive (<see cref="Figure"/>). Nur im GL-Thread ändern.</summary>
    public List<Mannequin> Figures { get; } = new();
    public int ActiveIndex { get; private set; }
    public Mannequin? Figure => Figures.Count > 0 ? Figures[Math.Clamp(ActiveIndex, 0, Figures.Count - 1)] : null;
    /// <summary>Andere Figur ist aktiv geworden (GL-Thread).</summary>
    public event Action<int>? ActiveChanged;
    /// <summary>Startfiguren (beim ersten GL-Kontext erzeugt) und die anfangs aktive.</summary>
    public Func<List<Mannequin>>? CreateFigures { get; set; }
    public int StartActive { get; set; }

    /// <summary>Figur aktiv machen (GL-Thread): Auswahl der bisherigen Figur aufheben.</summary>
    public void SetActive(int i)
    {
        if (Figures.Count == 0) return;
        i = Math.Clamp(i, 0, Figures.Count - 1);
        if (i == ActiveIndex) return;
        Figure?.Select(null); Figure?.SelectProp(false);
        ActiveIndex = i;
        ActiveChanged?.Invoke(i);
        NotifySelection();
        RequestRender();
    }

    /// <summary>Figur hinzufügen (neben die anderen gestellt) und aktiv machen.</summary>
    public void AddFigure(Func<Mannequin> make) => QueueEvent(() =>
    {
        Safe(() =>
        {
            var m = make();
            if (Figures.Count > 0)
            {
                double maxX = Figures.Max(f => f.PelvisWorld.X);
                m.RootPosition = new G.Vector3D(maxX + 0.75, m.RootPosition.Y, Figure!.RootPosition.Z);
                m.Update(); m.GroundToFloor();
            }
            Figure?.Select(null);
            Figures.Add(m);
            ActiveIndex = Figures.Count - 1;
            ActiveChanged?.Invoke(ActiveIndex);
        });
        NotifySelection(); RaiseState(); RequestRender();
    });

    /// <summary>Aktive Figur entfernen (die letzte bleibt).</summary>
    public void RemoveActive() => QueueEvent(() =>
    {
        if (Figures.Count <= 1) return;
        var gone = Figure!;
        Figures.RemoveAt(ActiveIndex);
        _undo.RemoveAll(u => ReferenceEquals(u.Fig, gone)); _redo.RemoveAll(u => ReferenceEquals(u.Fig, gone));
        ActiveIndex = Math.Max(0, ActiveIndex - 1);
        ActiveChanged?.Invoke(ActiveIndex);
        NotifySelection(); RaiseState(); RequestRender();
    });
    /// <summary>Selbstkollision beim Ziehen (Arme/Beine gleiten am Körper entlang).</summary>
    public bool Collision
    {
        get => _drag.Collision;
        set => QueueEvent(() => _drag.Collision = value);
    }
    /// <summary>Dauer des letzten Zieh-Schritts (Pose + Figur neu berechnen) in ms.</summary>
    public double LastStepMs { get; private set; }
    public OrbitCamera Camera { get; } = new();
    public GlSceneOptions Options { get; } = new() { Background = G.Color.FromRgb(0xEE, 0xEE, 0xEE) };
    /// <summary>Objekt wurde in der Ansicht verschoben (GL-Thread).</summary>
    public event Action? PropMoved;

    /// <summary>Kamera-Ansicht: Drehung (Grad) und Neigung; NaN = unverändert. GL-Thread über QueueEvent.</summary>
    public void CameraPreset(double yaw, double pitch) => QueueEvent(() =>
    {
        if (!double.IsNaN(yaw)) Camera.Yaw = yaw;
        if (!double.IsNaN(pitch)) Camera.Pitch = pitch;
        RaiseState(); RequestRender();
    });

    /// <summary>Ganze Figur einpassen bzw. Porträt (Kopf und Schultern).</summary>
    public void CameraFit(bool portrait) => QueueEvent(() =>
    {
        if (Figure == null) return;
        if (portrait)
        {
            var head = Figure["head"].World.Transform(new G.Point3D(0, 0.05, 0));
            Camera.Target = new G.Point3D(head.X, head.Y - 0.12, head.Z);
            Camera.Distance = Math.Clamp(0.42 / Math.Tan(Camera.VerticalFov * Math.PI / 360), OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
            Camera.Pitch = 0;
        }
        else { FitCamera(Figures); Camera.Pitch = 5; }
        RaiseState(); RequestRender();
    });

    /// <summary>Brennweite in mm; der Abstand wird so angepasst, dass die Figur gleich groß bleibt.</summary>
    public void SetFocalLength(double mm, bool keepSize) => QueueEvent(() =>
    {
        double before = Math.Tan(Camera.VerticalFov * Math.PI / 360);
        Camera.FocalLength = Math.Clamp(mm, 14, 200);
        if (keepSize) Camera.Distance = Math.Clamp(Camera.Distance * before / Math.Tan(Camera.VerticalFov * Math.PI / 360), OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
        RaiseState(); RequestRender();
    });

    /// <summary>Gelbe Sonne mit Strahl zeigt, woher das Licht kommt (nur in der Ansicht, nie im Export). GL-Thread.</summary>
    public bool ShowLightMarker { get; set; }

    /// <summary>Figur fertig aufgebaut (einmalig).</summary>
    public event Action? FigureReady;
    /// <summary>Zeit des letzten Bildes in ms und Name des Grafikchips.</summary>
    public event Action<double, string>? FrameDrawn;
    /// <summary>Auswahl oder Werte des gewählten Gelenks haben sich geändert (null = nichts gewählt).</summary>
    public event Action<JointUi?>? SelectionChanged;
    /// <summary>Rückgängig/Wiederholen möglich.</summary>
    public event Action<bool, bool>? UndoChanged;
    /// <summary>Pose oder Kamera haben sich geändert (GL-Thread; zum Speichern des Zustands).</summary>
    public event Action<List<PoseData>, int, CameraData>? StateChanged;
    private void RaiseState() { if (Figures.Count > 0) StateChanged?.Invoke(Figures.Select(f => f.GetPose()).ToList(), ActiveIndex, Camera.ToData()); }
    /// <summary>Gespeicherte Kamera, die nach dem Aufbau der Figur übernommen wird.</summary>
    public CameraData? StartCamera { get; set; }

    /// <summary>Fehler im GL-Thread (abgefangen, Pose zurückgesetzt).</summary>
    public event Action<Exception>? Error;

    /// <summary>Arbeit im GL-Thread mit Fehlerschutz: bei Ausnahme oder ungültigen Werten (NaN) zurück zur Pose davor.</summary>
    private void Safe(Action work)
    {
        var before = Figure?.GetPose();
        try
        {
            work();
            if (Figure != null && before != null && Broken(Figure)) { Figure.SetPose(before); Figure.GroundToFloor(); throw new InvalidOperationException("Ungültige Gelenkwerte – Schritt verworfen."); }
        }
        catch (Exception ex)
        {
            try { if (Figure != null && before != null && Broken(Figure)) Figure.SetPose(before); } catch { }
            _mode = Mode.None;
            Error?.Invoke(ex);
        }
    }

    private static bool Broken(Mannequin m)
    {
        foreach (var j in m.Joints)
        {
            if (!double.IsFinite(j.BendValue + j.SideValue + j.TwistValue)) return true;
            var w = j.World;
            if (!double.IsFinite(w.M11 + w.M22 + w.M33 + w.OffsetX + w.OffsetY + w.OffsetZ)) return true;
        }
        return !double.IsFinite(m.RootPosition.X + m.RootPosition.Y + m.RootPosition.Z);
    }

    public FigureView(Context context) : base(context)
    {
        _drag = new PoseDragger { Camera = Camera };
        SetEGLContextClientVersion(3);
        SetEGLConfigChooser(8, 8, 8, 8, 24, 0);
        PreserveEGLContextOnPause = true;
        SetRenderer(this);
        RenderMode = Rendermode.WhenDirty;
    }

    /// <summary>Änderung im GL-Thread ausführen und neu zeichnen.</summary>
    public void Change(Action<Mannequin> action, bool notify = true)
    {
        QueueEvent(() =>
        {
            if (Figure == null) return;
            Safe(() => action(Figure));
            if (notify) NotifySelection();
            RaiseState();
            RequestRender();
        });
    }

    /// <summary>Regler: Gelenkwert setzen (mit Kollision); wurde er begrenzt, meldet die Ansicht den echten Wert zurück.</summary>
    public void SetAxis(string jointId, int axis, double value) => QueueEvent(() =>
    {
        if (Figure == null || Figure.Joints.FirstOrDefault(j => j.Id == jointId) is not { } jj) return;
        Safe(() =>
        {
            _drag.SetAxis(Figure, jj, axis, value);
            Figure.Update(); Figure.GroundToFloor();
        });
        double now = axis == 0 ? jj.BendValue : axis == 1 ? jj.SideValue : jj.TwistValue;
        if (Math.Abs(now - value) > 0.05) NotifySelection();
        RaiseState();
        RequestRender();
    });

    /// <summary>Ellbogen/Knie schwenken (mit Kollision).</summary>
    public void Swivel(string jointId, double degrees) => QueueEvent(() =>
    {
        if (Figure == null || Figure.Joints.FirstOrDefault(j => j.Id == jointId) is not { } jj) return;
        Safe(() => { _drag.Swivel(Figure, jj, degrees); Figure.Update(); Figure.GroundToFloor(); });
        NotifySelection();
        RaiseState();
        RequestRender();
    });

    /// <summary>Laufende Geste abbrechen (z. B. nach neuem Figurenstil: Gelenke sind dann neue Objekte). GL-Thread.</summary>
    public void CancelGesture() { _mode = Mode.None; _pressJoint = null; }

    /// <summary>Kamera so setzen, dass die ganze Figur ins Bild passt.</summary>
    public void FitCamera(Mannequin m) => FitCamera(new[] { m });

    /// <summary>Kamera so setzen, dass alle Figuren ins Bild passen.</summary>
    public void FitCamera(IReadOnlyList<Mannequin> figs)
    {
        if (figs.Count == 0) return;
        double top = figs.Max(f => f.ComputeMaxY()), bottom = figs.Min(f => f.ComputeMinY());
        double minX = figs.Min(f => f.PelvisWorld.X), maxX = figs.Max(f => f.PelvisWorld.X);
        var pel = new G.Point3D((minX + maxX) / 2, 0, figs.Average(f => f.PelvisWorld.Z));
        Camera.Target = new G.Point3D(pel.X, (top + bottom) / 2, pel.Z);
        double span = Math.Max(top - bottom, (maxX - minX + 0.8) * (_w > 0 && _h > 0 ? (double)_h / _w : 1));
        double fov = Camera.VerticalFov * Math.PI / 180;
        double aspect = _w > 0 && _h > 0 ? (double)_w / _h : 1;
        double need = span * 0.6 / Math.Tan(fov / 2) / Math.Min(1, aspect);
        Camera.Distance = Math.Clamp(need, OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
    }

    // ================================================================= Rückgängig (GL-Thread)

    /// <summary>Aktuelle Pose für „Rückgängig“ merken (vor einer Änderung aufrufen, im GL-Thread).</summary>
    public void PushUndo()
    {
        if (Figure == null) return;
        _undo.Add((Figure, Figure.GetPose()));
        if (_undo.Count > 60) _undo.RemoveAt(0);
        _redo.Clear();
        UndoChanged?.Invoke(true, false);
    }

    public void Undo() => Change(_ =>
    {
        if (_undo.Count == 0) return;
        var (fig, p) = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
        _redo.Add((fig, fig.GetPose()));
        fig.SetPose(p);
        UndoChanged?.Invoke(_undo.Count > 0, true);
    });

    public void Redo() => Change(_ =>
    {
        if (_redo.Count == 0) return;
        var (fig, p) = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
        _undo.Add((fig, fig.GetPose()));
        fig.SetPose(p);
        UndoChanged?.Invoke(true, _redo.Count > 0);
    });

    /// <summary>Gelenk über die Liste wählen (statt Antippen im Bild).</summary>
    public void SelectJoint(string id) => QueueEvent(() =>
    {
        var m = Figure; var j = m?.Joints.FirstOrDefault(x => x.Id == id);
        if (m == null || j == null) return;
        m.Select(j);
        NotifySelection(); RequestRender();
    });

    /// <summary>Werte des gewählten Gelenks an die Oberfläche melden (GL-Thread).</summary>
    public void NotifySelection()
    {
        var j = Figure?.Selected;
        if (j == null) { SelectionChanged?.Invoke(null); return; }
        var axes = new List<AxisUi>();
        if (j.Bend != null) axes.Add(new AxisUi("bend", j.Bend.Label, j.Bend.Min, j.Bend.Max, j.BendValue));
        if (j.Side != null) axes.Add(new AxisUi("side", j.Side.Label, j.Side.Min, j.Side.Max, j.SideValue));
        if (j.Twist != null) axes.Add(new AxisUi("twist", j.Twist.Label, j.Twist.Min, j.Twist.Max, j.TwistValue));
        SelectionChanged?.Invoke(new JointUi(j.Id, j.Name, axes, Figure!.IsLimbJoint(j)));
    }

    // ================================================================= Export (GL-Thread)

    /// <summary>Bilder der Tablet-Vorlage rendern (Init in allen Darstellungen, ControlNet, Maske, Horizont).
    /// Die Kamera zeigt genau den sichtbaren Ausschnitt, das Format kommt vom Seitenverhältnis der Ansicht.</summary>
    public void RenderTemplate(int w, int h, Action<TemplateImages?, Exception?> done)
    {
        QueueEvent(() =>
        {
            try
            {
                if (Figure == null || _renderer == null) throw new InvalidOperationException("Figur noch nicht bereit.");
                var figs = Figures.ToArray();
                var sel = Figure.Selected; bool propSel = Figure.PropSelected;
                foreach (var f in figs) { f.Select(null); f.SelectProp(false); }   // keine orangefarbene Hervorhebung im Bild
                var looks = new byte[4][];
                for (int look = 0; look < 4; look++)
                {
                    var l = Options.Light.Clone();
                    l.Toon = look > 0; l.ToonStyle = Math.Max(0, look - 1);
                    var o = new GlSceneOptions { Background = Options.Background, Floor = Options.Floor, Shadow = Options.Shadow, Light = l, Set = Options.Set,
                        BackgroundImage = Options.BackgroundImage, BackgroundStretch = Options.BackgroundStretch };
                    looks[look] = _renderer.RenderImage(figs, Camera, o, w, h);
                }
                var pose = _renderer.RenderControl(figs, Camera, false, w, h);
                var regions = _renderer.RenderControl(figs, Camera, true, w, h);
                var mask = _renderer.RenderMask(figs, Camera, Options.Light, w, h);
                Figure.Select(sel); Figure.SelectProp(propSel);
                double elev = Math.Asin(Math.Clamp(Camera.LookDirection.Y, -1, 1)) * 180 / Math.PI;
                double horizon = PoseStudio.Swarm.NoiseMixer.HorizonRow(h, elev, Camera.VerticalFov) / h;
                RequestRender();
                done(new TemplateImages(w, h, looks, pose, regions, mask, horizon, PoseStudio.Rendering.ViewTags.Of(figs, Camera)), null);
            }
            catch (Exception ex) { done(null, ex); }
        });
    }

    /// <summary>Vorschaubild der aktiven Figur für eine eigene Vorlage (3/4-Ansicht, eingepasst, ohne Boden), RGBA.</summary>
    public void RenderThumb(int w, int h, Action<PoseData?, byte[]?> done) => QueueEvent(() =>
    {
        try
        {
            var m = Figure; if (m == null || _renderer == null) { done(null, null); return; }
            var pose = m.GetPose();
            var sel = m.Selected; m.Select(null);
            double min = m.ComputeMinY(), max = m.ComputeMaxY();
            var pel = m.PelvisWorld;
            var cam = new OrbitCamera { Yaw = 30, Pitch = 6, Target = new G.Point3D(pel.X, (min + max) / 2, pel.Z) };
            cam.Distance = Math.Clamp((max - min) / 2 * 1.15 / Math.Tan(cam.VerticalFov * Math.PI / 360), OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
            var o = new GlSceneOptions { Background = G.Color.FromRgb(0xEC, 0xEC, 0xEC), Floor = false, Shadow = false, Light = new LightSettings { CastShadow = false } };
            var px = _renderer.RenderImage(new[] { m }, cam, o, w, h);
            m.Select(sel);
            pose.RootPosition = new double[3];
            done(pose, px);
        }
        catch { done(null, null); }
    });

    // ================================================================= GL-Thread

    public void OnSurfaceCreated(IGL10? gl, EGLConfig? config)
    {
        // Neuer Kontext (Start oder nach Verlust): alte GL-Objekte sind ungültig, nicht freigeben
        var api = GlLoader.ForAndroid();
        _renderer = new SceneRenderer(api);
        _chip = api.GetStringS(Silk.NET.OpenGLES.StringName.Renderer) ?? "?";
        if (Figures.Count == 0 && CreateFigures != null)
        {
            Figures.AddRange(CreateFigures());
            ActiveIndex = Math.Clamp(StartActive, 0, Math.Max(0, Figures.Count - 1));
            FitCamera(Figures);
            if (StartCamera != null) Camera.FromData(StartCamera);
            FigureReady?.Invoke();
        }
    }

    public void OnSurfaceChanged(IGL10? gl, int width, int height)
    {
        bool first = _w == 0;
        _w = width; _h = height;
        _drag.Width = width; _drag.Height = height;
        if (first && Figures.Count > 0 && StartCamera == null) FitCamera(Figures);
    }

    public void OnDrawFrame(IGL10? gl)
    {
        if (_renderer == null || _w == 0) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var figs = Figures;
        Options.Extras = ShowLightMarker && Figure != null ? LightMarker(Figure) : Array.Empty<(G.MeshGeometry3D, G.Color)>();
        _renderer.DrawToScreen(figs, Camera, Options, _w, _h);
        FrameDrawn?.Invoke(sw.Elapsed.TotalMilliseconds, _chip);
    }

    private (G.MeshGeometry3D, G.Color)[] LightMarker(Mannequin m)
    {
        var from = Options.Light.FromDirection(Camera);
        var pel = m.PelvisWorld;
        var center = new G.Point3D(pel.X, Math.Max(0.5, pel.Y), pel.Z);
        var sun = center + from * 1.05;
        var glow = G.Color.FromRgb(0xFF, 0xD2, 0x30);
        return new[] { (MeshFactory.Sphere(sun, 0.06), glow), (MeshFactory.Tube(sun - from * 0.08, center + from * 0.45, 0.009, 0.004), glow) };
    }

    // ================================================================= Gesten

    private enum Mode { None, Orbit, Joint, Figure, Prop }
    // GL-Thread-Zustand einer Geste
    private Mode _mode;
    private Joint? _pressJoint;
    private bool _dragStarted;
    private G.Vector3D? _ikRel;
    private G.Point3D? _ground;
    // UI-Thread-Zustand
    private float _downX, _downY, _lastX, _lastY, _lastSpan;
    private int _lastCount;
    private bool _beyondSlop, _multi;
    // Zusammengefasste Bewegung: solange ein Schritt im GL-Thread läuft, sammeln sich die Fingerwege
    private readonly object _moveLock = new();
    private float _pdx, _pdy, _px, _py;
    private bool _moveQueued;

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null) return false;
        int n = e.PointerCount;
        float x = 0, y = 0;
        for (int i = 0; i < n; i++) { x += e.GetX(i); y += e.GetY(i); }
        x /= n; y /= n;
        float span = n >= 2 ? MathF.Sqrt(MathF.Pow(e.GetX(0) - e.GetX(1), 2) + MathF.Pow(e.GetY(0) - e.GetY(1), 2)) : 0;
        var action = e.ActionMasked;
        float slop = 10 * (Resources?.DisplayMetrics?.Density ?? 1);

        switch (action)
        {
            case MotionEventActions.Down:
                _downX = x; _downY = y; _beyondSlop = false; _multi = false;
                float px = x, py = y;
                lock (_moveLock) { _pdx = _pdy = 0; }
                QueueEvent(() => Safe(() => GestureDown(px, py)));
                break;
            case MotionEventActions.PointerDown:
                _multi = true;
                QueueEvent(() => _mode = Mode.None);       // zweiter Finger: Gelenk/Drehen abbrechen
                break;
            case MotionEventActions.Move when n == _lastCount:
            {
                float dx = x - _lastX, dy = y - _lastY, sNow = span, sBefore = _lastSpan, cx = x, cy = y;
                if (n == 1)
                {
                    if (!_beyondSlop && MathF.Abs(x - _downX) + MathF.Abs(y - _downY) > slop) _beyondSlop = true;
                    if (_beyondSlop) QueueMove(dx, dy, cx, cy);
                }
                else
                    QueueEvent(() =>
                    {
                        if (sBefore > 10 && sNow > 10)
                            Camera.Distance = Math.Clamp(Camera.Distance * sBefore / sNow, OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
                        double perPx = 2 * Camera.Distance * Math.Tan(Camera.VerticalFov * Math.PI / 360) / Math.Max(1, _h);
                        Camera.Target = Camera.Target - Camera.Right * (dx * perPx) + Camera.Up * (dy * perPx);
                        RequestRender();
                    });
                break;
            }
            case MotionEventActions.Up:
                bool tap = !_beyondSlop && !_multi;
                bool multi = _multi;
                QueueEvent(() => { GestureUp(tap); if (multi) RaiseState(); });
                break;
            case MotionEventActions.Cancel:
                QueueEvent(() => _mode = Mode.None);
                break;
        }
        _lastX = x; _lastY = y; _lastSpan = span;
        _lastCount = action is MotionEventActions.PointerUp or MotionEventActions.PointerDown ? -1   // nächste Bewegung nur Startpunkt
            : action is MotionEventActions.Up or MotionEventActions.Cancel ? 0 : n;
        if (action == MotionEventActions.Up) _lastCount = 0;
        return true;
    }

    private void QueueMove(float dx, float dy, float x, float y)
    {
        lock (_moveLock)
        {
            _pdx += dx; _pdy += dy; _px = x; _py = y;
            if (_moveQueued) return;
            _moveQueued = true;
        }
        QueueEvent(() =>
        {
            float mx, my, ax, ay;
            lock (_moveLock) { mx = _pdx; my = _pdy; ax = _px; ay = _py; _pdx = _pdy = 0; _moveQueued = false; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Safe(() => GestureMove(mx, my, ax, ay));
            LastStepMs = sw.Elapsed.TotalMilliseconds;
        });
    }

    private void GestureDown(float x, float y)
    {
        _dragStarted = false; _ikRel = null; _ground = null; _pressJoint = null;
        if (Figure == null) { _mode = Mode.Orbit; return; }
        var hit = _drag.Pick(Figures, x, y);
        if (hit != null && !ReferenceEquals(hit.Figure, Figure)) SetActive(Figures.IndexOf(hit.Figure));   // andere Figur antippen = aktiv
        // Objekt: direkter Treffer oder in Fingernähe (dünne Klingen/Stäbe) – wenn nicht direkt der Körper getroffen wurde,
        // bzw. sehr nahe am Objekt auch über dem Körper (die Hand verdeckt den Griff)
        float dens = Resources?.DisplayMetrics?.Density ?? 1;
        var propFig = hit?.Figure ?? Figure;
        if (hit is { IsProp: true } ||
            (propFig != null && _drag.NearProp(propFig, x, y, (hit == null ? 24 : 10) * dens)))
        {
            if (!ReferenceEquals(propFig, Figure)) SetActive(Figures.IndexOf(propFig!));
            _mode = Mode.Prop; return;
        }
        if (hit == null || hit.Joint == null) { _mode = Mode.Orbit; return; }
        _pressJoint = hit.Joint;
        _mode = hit.Joint.Id == "pelvis" ? Mode.Figure : Mode.Joint;
        if (_mode == Mode.Figure) _ground = _drag.GroundHit(x, y);
    }

    private void GestureMove(float dx, float dy, float x, float y)
    {
        var m = Figure;
        switch (_mode)
        {
            case Mode.Orbit:
                Camera.Yaw -= dx * 0.25;
                Camera.Pitch = Math.Clamp(Camera.Pitch + dy * 0.25, -85, 85);
                break;
            case Mode.Joint when m != null && _pressJoint is { } j:
                if (!m.Joints.Contains(j)) { _mode = Mode.None; return; }
                if (!_dragStarted)
                {
                    _dragStarted = true;
                    PushUndo();
                    if (!ReferenceEquals(m.Selected, j)) m.Select(j);
                }
                if (PoseDragger.IsLimbEnd(j) && !m.HandHoldsProp(j)) _drag.DragLimbEnd(m, j, dx, dy, ref _ikRel);
                else _drag.FollowPointer(m, j, dx, dy);
                m.Update();
                m.GroundToFloor();
                NotifySelection();
                break;
            case Mode.Prop when m != null:
                if (!_dragStarted) { _dragStarted = true; PushUndo(); }
                _drag.DragProp(m, dx, dy);
                m.Update();
                PropMoved?.Invoke();
                break;
            case Mode.Figure when m != null:
                if (!_dragStarted) { _dragStarted = true; PushUndo(); }
                _drag.DragFigure(m, x, y, ref _ground);
                m.Update();
                break;
            default:
                return;
        }
        RequestRender();
    }

    private void GestureUp(bool tap)
    {
        if (tap && Figure != null && _mode == Mode.Prop)
        {
            Figure.Select(null); Figure.SelectProp(true);   // Objekt antippen = Objekt markieren
            NotifySelection(); RequestRender();
        }
        else if (tap && Figure != null && (_pressJoint == null || Figure.Joints.Contains(_pressJoint)))
        {
            Figure.SelectProp(false);
            Figure.Select(_pressJoint);   // Körperteil antippen = auswählen, ins Leere = Auswahl aufheben
            NotifySelection();
            RequestRender();
        }
        if (_mode != Mode.None) RaiseState();   // nach Ziehen/Drehen: Pose und Kamera merken
        _mode = Mode.None;
    }
}

/// <summary>Gerenderte Bilder einer Tablet-Vorlage (RGBA, Zeile 0 oben).</summary>
public sealed record TemplateImages(int W, int H, byte[][] Looks, byte[] Pose, byte[] Regions, byte[] Mask, double Horizon, List<string>? Views = null);
