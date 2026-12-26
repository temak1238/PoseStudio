using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PoseStudio.Model;
using PoseStudio.Render;

namespace PoseStudio.Rendering;

/// <summary>Ein OpenGL-ES-Kontext (ANGLE: Direct3D 11, ohne Grafikkarte WARP) für Ansicht und Export des Windows-Programms.
/// Wird nur im UI-Thread benutzt. Lässt sich OpenGL nicht starten, bleibt <see cref="Renderer"/> null und das Programm
/// rendert wie früher mit WPF.</summary>
public static class GlHost
{
    private static EglOffscreen? _egl;
    private static SceneRenderer? _renderer;
    private static bool _tried;
    private static readonly ConditionalWeakTable<BitmapSource, GlImage> Images = new();

    /// <summary>Fehlermeldung, falls OpenGL nicht verfügbar ist.</summary>
    public static string? Error { get; private set; }
    /// <summary>Grafikchip laut OpenGL.</summary>
    public static string Chip => _egl?.Renderer ?? "";
    /// <summary>Zum Abschalten (Vergleichstests): dann rendert SceneFactory mit WPF.</summary>
    public static bool Disabled { get; set; }

    public static SceneRenderer? Renderer
    {
        get
        {
            if (Disabled) return null;
            if (!_tried)
            {
                _tried = true;
                try { _egl = EglOffscreen.Create(); _renderer = new SceneRenderer(_egl.Gl); }
                catch (Exception ex) { Error = ex.Message; _egl?.Dispose(); _egl = null; _renderer = null; }
            }
            _egl?.MakeCurrent();
            return _renderer;
        }
    }

    /// <summary>WPF-Exportoptionen → Renderer-Optionen.</summary>
    public static GlSceneOptions Convert(SceneOptions o) => new()
    {
        Background = o.Background.ToCore(),
        FloorBase = o.FloorBase?.ToCore(),
        Floor = o.Floor,
        Shadow = o.Shadow,
        Light = o.Light,
        Set = o.Set,
        Transparent = o.Transparent,
        BackgroundImage = o.BackgroundImage is BitmapSource b ? Image(b) : null,
        BackgroundStretch = o.BackgroundStretch switch
        {
            Stretch.Fill => ImageStretch.Fill, Stretch.Uniform => ImageStretch.Uniform, Stretch.None => ImageStretch.None, _ => ImageStretch.UniformToFill
        },
    };

    /// <summary>WPF-Bild als RGBA (einmal je Bild umgewandelt).</summary>
    public static GlImage Image(BitmapSource src) => Images.GetValue(src, s =>
    {
        var conv = new FormatConvertedBitmap(s, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var px = new byte[w * h * 4];
        conv.CopyPixels(px, w * 4, 0);
        for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
        return new GlImage { Width = w, Height = h, Rgba = px };
    });

    /// <summary>BGRA-Puffer → eingefrorenes WPF-Bild.</summary>
    public static BitmapSource Bitmap(byte[] bgra, int w, int h, bool premultiplied = false)
    {
        var bmp = BitmapSource.Create(w, h, 96, 96, premultiplied ? PixelFormats.Pbgra32 : PixelFormats.Bgra32, null, bgra, w * 4);
        bmp.Freeze();
        return bmp;
    }
}

/// <summary>3D-Ansicht des Hauptfensters mit dem OpenGL-Renderer. Zeichnet die Szene durchsichtig über den
/// WPF-Hintergrund (Farbe, Himmel, Hintergrundbild) und nur dann neu, wenn sich etwas geändert hat
/// (Kamera, Licht, Optionen, Figuren – geprüft je Bildschirmbild).</summary>
public sealed class GlViewport : FrameworkElement
{
    private WriteableBitmap? _bmp;
    private bool _dirty = true;
    private long _lastSig;
    private int _lastW, _lastH;

    /// <summary>Liefert die aktuelle Szene (wird je Bildschirmbild abgefragt).</summary>
    public Func<(IReadOnlyList<Mannequin> Figures, OrbitCamera Camera, GlSceneOptions Options)>? Scene { get; set; }
    /// <summary>Dauer des letzten Bildes in ms.</summary>
    public double LastMs { get; private set; }
    /// <summary>Wird nach jedem neu gezeichneten Bild ausgelöst.</summary>
    public event Action? Rendered;

    public GlViewport()
    {
        Loaded += (_, _) => CompositionTarget.Rendering += OnFrame;
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
    }

    /// <summary>Beim nächsten Bildschirmbild neu zeichnen.</summary>
    public void Invalidate() => _dirty = true;

    /// <summary>Sofort zeichnen (z. B. in Tests ohne laufende Anzeige).</summary>
    public void RenderNow() { _dirty = true; OnFrame(null, EventArgs.Empty); }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (Scene == null || ActualWidth < 2 || ActualHeight < 2) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = Math.Max(2, (int)Math.Round(ActualWidth * dpi.DpiScaleX)), h = Math.Max(2, (int)Math.Round(ActualHeight * dpi.DpiScaleY));
        var (figs, cam, o) = Scene();
        long sig = Signature(figs, cam, o);
        if (!_dirty && sig == _lastSig && w == _lastW && h == _lastH) return;
        var r = GlHost.Renderer;
        if (r == null) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        o.Transparent = o.Set.Type == SetType.None;   // Farbe/Bild zeichnet WPF darunter; Himmel und Kulisse kommen ganz von hier
        var px = r.RenderBgra(figs, cam, o, w, h, premultiplied: true);
        if (_bmp == null || _bmp.PixelWidth != w || _bmp.PixelHeight != h)
            _bmp = new WriteableBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32, null);
        _bmp.WritePixels(new Int32Rect(0, 0, w, h), px, w * 4, 0);
        LastMs = sw.Elapsed.TotalMilliseconds;
        _dirty = false; _lastSig = sig; _lastW = w; _lastH = h;
        InvalidateVisual();
        Rendered?.Invoke();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_bmp != null) dc.DrawImage(_bmp, new Rect(RenderSize));
        else dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));   // trotzdem für die Maus treffbar
    }

    private static readonly MaterialKind[] Kinds = Enum.GetValues<MaterialKind>();
    private static int Argb(PoseStudio.Geometry.Color c) => (c.A << 24) | (c.R << 16) | (c.G << 8) | c.B;

    /// <summary>Prüfsumme über alles, was das Bild beeinflusst.</summary>
    private static long Signature(IReadOnlyList<Mannequin> figs, OrbitCamera c, GlSceneOptions o)
    {
        var h = new HashCode();
        h.Add(c.Yaw); h.Add(c.Pitch); h.Add(c.Distance); h.Add(c.FocalLength); h.Add(c.Target.X); h.Add(c.Target.Y); h.Add(c.Target.Z);
        var l = o.Light;
        h.Add(l.Azimuth); h.Add(l.Elevation); h.Add(l.Intensity); h.Add(l.Ambient); h.Add(l.FollowCamera); h.Add(l.CastShadow);
        h.Add(l.ShadowStrength); h.Add(l.Softness); h.Add(l.Toon); h.Add(l.ToonStyle); h.Add(l.OutlineWidth);
        h.Add(Argb(o.Background)); h.Add(o.FloorBase is { } fb ? Argb(fb) : -1); h.Add(o.Floor); h.Add(o.Shadow); h.Add(o.Set.CacheKey);
        foreach (var (mesh, color) in o.Extras) { h.Add(RuntimeHelpers.GetHashCode(mesh)); h.Add(mesh.ShapeVersion); h.Add(Argb(color)); }
        foreach (var f in figs)
        {
            h.Add(RuntimeHelpers.GetHashCode(f)); h.Add(f.PartsVersion); h.Add(f.Selected?.Id); h.Add(f.PropSelected);
            foreach (var k in Kinds) h.Add(Argb(f.ColorOf(k)));
            foreach (var p in f.Parts)
            {
                h.Add(p.Mesh.ShapeVersion); h.Add(p.Mesh.IndexVersion);
                var t = p.Transform; h.Add(t.OffsetX); h.Add(t.OffsetY); h.Add(t.OffsetZ); h.Add(t.M11); h.Add(t.M12); h.Add(t.M21);
            }
        }
        return h.ToHashCode();
    }
}
