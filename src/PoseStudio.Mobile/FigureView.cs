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

/// <summary>3D-Ansicht der Figur. Zeichnet mit dem OpenGL-ES-Renderer aus PoseStudio.Render. Alle Änderungen an Figur
/// und Kamera laufen über <see cref="Change"/> im GL-Thread, damit Zeichnen und Ändern sich nicht überschneiden.
/// Gesten: ein Finger dreht die Kamera, zwei Finger zoomen (Spreizen) und verschieben.</summary>
public sealed class FigureView : GLSurfaceView, GLSurfaceView.IRenderer
{
    private SceneRenderer? _renderer;
    private int _w, _h;

    public Mannequin? Figure { get; private set; }
    public OrbitCamera Camera { get; } = new();
    public GlSceneOptions Options { get; } = new() { Background = G.Color.FromRgb(0xEE, 0xEE, 0xEE) };
    /// <summary>Wird im GL-Thread aufgerufen, sobald die Figur bereit ist (einmalig).</summary>
    public event Action? FigureReady;
    /// <summary>Zeit des letzten Bildes in ms und Name des Grafikchips (für die Anzeige).</summary>
    public event Action<double, string>? FrameDrawn;
    public Func<Mannequin>? CreateFigure { get; set; }

    public FigureView(Context context) : base(context)
    {
        SetEGLContextClientVersion(3);
        SetEGLConfigChooser(8, 8, 8, 8, 24, 0);
        PreserveEGLContextOnPause = true;
        SetRenderer(this);
        RenderMode = Rendermode.WhenDirty;
    }

    /// <summary>Änderung im GL-Thread ausführen und neu zeichnen.</summary>
    public void Change(Action<Mannequin> action)
    {
        QueueEvent(() =>
        {
            if (Figure == null) return;
            action(Figure);
            RequestRender();
        });
    }

    /// <summary>Kamera so setzen, dass die ganze Figur ins Bild passt.</summary>
    public void FitCamera(Mannequin m)
    {
        double top = m.ComputeMaxY(), bottom = m.ComputeMinY();
        var pel = m.PelvisWorld;
        Camera.Target = new G.Point3D(pel.X, (top + bottom) / 2, pel.Z);
        double fov = Camera.VerticalFov * Math.PI / 180;
        double aspect = _w > 0 && _h > 0 ? (double)_w / _h : 1;
        double need = (top - bottom) * 0.6 / Math.Tan(fov / 2) / Math.Min(1, aspect);
        Camera.Distance = Math.Clamp(need, OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
    }

    // ================================================================= GL-Thread

    public void OnSurfaceCreated(IGL10? gl, EGLConfig? config)
    {
        // Neuer Kontext (Start oder nach Verlust): alte GL-Objekte sind ungültig, nicht freigeben
        var api = GlLoader.ForAndroid();
        _renderer = new SceneRenderer(api);
        _chip = api.GetStringS(Silk.NET.OpenGLES.StringName.Renderer) ?? "?";
        if (Figure == null && CreateFigure != null)
        {
            Figure = CreateFigure();
            FitCamera(Figure);
            FigureReady?.Invoke();
        }
    }
    private string _chip = "";

    public void OnSurfaceChanged(IGL10? gl, int width, int height)
    {
        bool first = _w == 0;
        _w = width; _h = height;
        if (first && Figure != null) FitCamera(Figure);
    }

    public void OnDrawFrame(IGL10? gl)
    {
        if (_renderer == null || _w == 0) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var figs = Figure != null ? new[] { Figure } : Array.Empty<Mannequin>();
        _renderer.DrawToScreen(figs, Camera, Options, _w, _h);
        FrameDrawn?.Invoke(sw.Elapsed.TotalMilliseconds, _chip);
    }

    // ================================================================= Gesten (UI-Thread → GL-Thread)

    private float _lastX, _lastY, _lastSpan;
    private int _lastCount;

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null) return false;
        int n = e.PointerCount;
        float x = 0, y = 0;
        for (int i = 0; i < n; i++) { x += e.GetX(i); y += e.GetY(i); }
        x /= n; y /= n;
        float span = n >= 2 ? MathF.Sqrt(MathF.Pow(e.GetX(0) - e.GetX(1), 2) + MathF.Pow(e.GetY(0) - e.GetY(1), 2)) : 0;

        var action = e.ActionMasked;
        if (action == MotionEventActions.Move && n == _lastCount)
        {
            float dx = x - _lastX, dy = y - _lastY;
            float spanNow = span, spanBefore = _lastSpan;
            QueueEvent(() =>
            {
                if (n == 1)
                {
                    Camera.Yaw -= dx * 0.25;
                    Camera.Pitch = Math.Clamp(Camera.Pitch + dy * 0.25, -85, 85);
                }
                else
                {
                    if (spanBefore > 10 && spanNow > 10)
                        Camera.Distance = Math.Clamp(Camera.Distance * spanBefore / spanNow, OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
                    // Verschieben: Pixel → Meter in Blickpunktentfernung
                    double perPx = 2 * Camera.Distance * Math.Tan(Camera.VerticalFov * Math.PI / 360) / Math.Max(1, _h);
                    Camera.Target = Camera.Target - Camera.Right * (dx * perPx) + Camera.Up * (dy * perPx);
                }
                RequestRender();
            });
        }
        _lastX = x; _lastY = y; _lastSpan = span;
        // Beim Anheben eines Fingers zählt der Zeiger in diesem Ereignis noch mit
        _lastCount = action is MotionEventActions.PointerUp ? n - 1 : action is MotionEventActions.Up or MotionEventActions.Cancel ? 0 : n;
        if (action is MotionEventActions.PointerUp or MotionEventActions.PointerDown) _lastCount = -1; // nächste Bewegung nur Startpunkt
        return true;
    }
}
