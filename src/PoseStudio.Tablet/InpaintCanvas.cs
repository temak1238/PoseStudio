using Microsoft.Maui.Graphics.Platform;
using PoseStudio.Swarm;
using ABitmap = Android.Graphics.Bitmap;
using ABitmapFactory = Android.Graphics.BitmapFactory;
using ACanvas = Android.Graphics.Canvas;
using APaint = Android.Graphics.Paint;

namespace PoseStudio.Tablet;

/// <summary>Malfläche fürs Inpaint: Bild anzeigen, mit einem Finger Maske / Farbskizze malen oder radieren,
/// mit zwei Fingern zoomen und verschieben (Werkzeug Hand: ein Finger verschiebt). Maske und Farbe liegen als Android-Bitmaps in Arbeitsauflösung
/// (lange Seite höchstens 2048 px) und werden beim Rückgängig aus der Strichliste neu gezeichnet.</summary>
public sealed class InpaintCanvas : GraphicsView, IDrawable
{
    public enum Tool { Mask, Color, Erase, Pan }
    private sealed record Stroke(Tool Tool, int Argb, float Width, List<(float X, float Y)> Points);

    private const int MaxWork = 2048;
    private const int MaskArgb = unchecked((int)0xFFFF4D6D);
    private ABitmap? _base, _mask, _color, _extendOverlay;
    private PlatformImage? _baseImg, _maskImg, _colorImg, _extendImg;
    /// <summary>Maske des erweiterten Randes in Bildgröße (Graustufen mit Verlauf), null = nicht erweitert.</summary>
    private byte[]? _extendGray;
    private float _work = 1;   // Arbeitsauflösung / Bildauflösung
    private readonly List<Stroke> _strokes = new(), _redo = new();
    private Stroke? _cur;

    public Tool Mode { get; set; } = Tool.Mask;
    public Color PaintColor { get; set; } = Color.FromArgb("#E53935");
    /// <summary>Pinselgröße in Bildpixeln.</summary>
    public float BrushSize { get; set; } = 64;
    /// <summary>Umgebungsfaktor, nur für den gestrichelten Ausschnitt.</summary>
    public double Context { get; set; } = 2;
    public int ImageWidth { get; private set; }
    public int ImageHeight { get; private set; }
    public string? ImagePath { get; private set; }
    /// <summary>Gemalter Bereich in Bildpixeln (Maske und Farbe zusammen), null = nichts gemalt.</summary>
    public (int X, int Y, int W, int H)? Box { get; private set; }
    public bool HasColor => _strokes.Any(s => s.Tool == Tool.Color);
    public bool CanUndo => _strokes.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool HasStrokes => _strokes.Count > 0 || _extendGray != null;
    /// <summary>Wurde die Leinwand erweitert (Rand ist Maske)?</summary>
    public bool Extended => _extendGray != null && !_softPasted;
    /// <summary>Weiche Maske stammt vom Einfügen eines Bildes.</summary>
    public bool PastedMask => _extendGray != null && _softPasted;
    private bool _softPasted;

    // Einfügen: Bild als verschiebbare Ebene (Bildkoordinaten), ein Finger verschiebt sie, solange sie aktiv ist
    private ABitmap? _pasteBmp;
    private PlatformImage? _pasteImg;
    public bool PasteActive => _pasteBmp != null;
    public float PasteX { get; set; }
    public float PasteY { get; set; }
    public float PasteW { get; private set; }
    public float PasteH { get; private set; }
    private float _p0X, _p0Y;

    /// <summary>Ebene setzen (null = entfernen); Größe in Bildpixeln, Lage oben links.</summary>
    public void SetPaste(ABitmap? bmp, float w = 0, float h = 0)
    {
        _pasteBmp = bmp;
        _pasteImg = bmp != null ? new PlatformImage(bmp) : null;
        PasteW = w; PasteH = h;
        Invalidate();
    }

    /// <summary>Größe ändern, Mitte bleibt.</summary>
    public void ResizePaste(float w, float h)
    {
        float cx = PasteX + PasteW / 2, cy = PasteY + PasteH / 2;
        PasteW = w; PasteH = h;
        PasteX = cx - w / 2; PasteY = cy - h / 2;
        Invalidate();
    }
    /// <summary>Nach jedem Strich, Rückgängig, Leeren.</summary>
    public event Action? Changed;

    // Ansicht: Bildpunkt → Ansicht = p * scale + offset; scale = fit * zoom, offset = zentriert + pan
    private float _zoom = 1, _panX, _panY;
    // Gesten
    private enum Mode2 { None, Draw, Gesture, Pan, MovePaste, MovePreview }
    private Mode2 _mode;
    private float _g0Zoom, _g0PanX, _g0PanY, _g0Dist;
    private PointF _g0Center;
    private PointF? _finger;

    public InpaintCanvas()
    {
        Drawable = this;
        BackgroundColor = Ui.Viewport;
        StartInteraction += (_, e) => OnTouch(e.Touches, 0);
        DragInteraction += (_, e) => OnTouch(e.Touches, 1);
        EndInteraction += (_, e) => OnTouch(e.Touches, 2);
        CancelInteraction += (_, _) => { if (_mode == Mode2.Draw) DiscardCurrent(); _mode = Mode2.None; _finger = null; Invalidate(); };
    }

    /// <summary>Bild laden. Hat das neue Bild dieselbe Größe, bleiben Maske und Farbe stehen (auf einem Ergebnis weiterarbeiten).</summary>
    public void Load(string path)
    {
        var bmp = ABitmapFactory.DecodeFile(path) ?? throw new InvalidOperationException("Bild lässt sich nicht lesen: " + Path.GetFileName(path));
        bool same = _base != null && bmp.Width == ImageWidth && bmp.Height == ImageHeight;
        _base = bmp;
        _baseImg = new PlatformImage(bmp);
        ImagePath = path;
        if (!same)
        {
            ClearExtend();
            // gleiches Format, nur größer/kleiner (vergrößertes Ergebnis): Maske und Skizze mitwachsen lassen
            float k = ImageWidth > 0 ? bmp.Width / (float)ImageWidth : 0;
            bool scaled = k > 0 && Math.Abs(bmp.Height - ImageHeight * k) <= 2;
            ImageWidth = bmp.Width; ImageHeight = bmp.Height;
            _work = Math.Min(1f, MaxWork / (float)Math.Max(ImageWidth, ImageHeight));
            if (scaled)
                foreach (var list in new[] { _strokes, _redo })
                    for (int i = 0; i < list.Count; i++) list[i] = list[i] with { Width = list[i].Width * k, Points = list[i].Points.Select(p => (p.X * k, p.Y * k)).ToList() };
            else { _strokes.Clear(); _redo.Clear(); }
            Replay();
            ResetView();
        }
        Invalidate();
    }

    public void ResetView() { _zoom = 1; _panX = _panY = 0; Invalidate(); }

    public void Undo() { if (_strokes.Count == 0) return; _redo.Add(_strokes[^1]); _strokes.RemoveAt(_strokes.Count - 1); Replay(); }
    public void Redo() { if (_redo.Count == 0) return; _strokes.Add(_redo[^1]); _redo.RemoveAt(_redo.Count - 1); Replay(); }
    public void ClearAll() { if (_strokes.Count == 0 && _extendGray == null) return; ClearExtend(); _strokes.Clear(); _redo.Clear(); Replay(); }

    private void ClearExtend() { _extendGray = null; _extendOverlay = null; _extendImg = null; _softPasted = false; }

    /// <summary>Nach dem Erweitern (Bild ist schon geladen): Rand als Maske setzen.</summary>
    public void SetExtend(Outpaint.Plan plan)
    {
        if (plan.CanvasW != ImageWidth || plan.CanvasH != ImageHeight) throw new InvalidOperationException("Leinwand passt nicht zum Bild.");
        SetSoftMask(Outpaint.MaskGray(plan), false);
    }

    /// <summary>Weiche Maske in Bildgröße (255 = neu zeichnen) setzen, z. B. nach dem Einfügen.</summary>
    public void SetSoftMask(byte[] gray, bool pasted)
    {
        if (gray.Length != ImageWidth * ImageHeight) throw new InvalidOperationException("Maske passt nicht zum Bild.");
        _extendGray = gray;
        _softPasted = pasted;
        // Anzeige in Arbeitsauflösung, Farbe wie die Maske, Deckung nach Grauwert
        int w = Math.Max(1, (int)Math.Round(ImageWidth * _work)), h = Math.Max(1, (int)Math.Round(ImageHeight * _work));
        var px = new int[w * h];
        for (int y = 0; y < h; y++)
        {
            int sy = Math.Min(ImageHeight - 1, (int)(y / _work)) * ImageWidth;
            for (int x = 0; x < w; x++)
            {
                byte g = _extendGray[sy + Math.Min(ImageWidth - 1, (int)(x / _work))];
                px[y * w + x] = g == 0 ? 0 : g << 24 | (MaskArgb & 0xFFFFFF);
            }
        }
        _extendOverlay = ABitmap.CreateBitmap(px, w, h, ABitmap.Config.Argb8888!)!;
        _extendImg = new PlatformImage(_extendOverlay);
        UpdateBox();
        Invalidate();
        Changed?.Invoke();
    }

    /// <summary>Grauwert der Randmaske an einer Stelle in Arbeitsauflösung.</summary>
    private byte ExtendAt(int x, int y) =>
        _extendGray![Math.Min(ImageHeight - 1, (int)(y / _work)) * ImageWidth + Math.Min(ImageWidth - 1, (int)(x / _work))];

    // ------------------------------------------------------------------ Ansicht

    // Vorschau beim Erweitern: Leinwand (Bildeinheiten) mit dem Bild an (OX, OY); ein Finger zieht das Bild
    private (float W, float H, float OX, float OY)? _preview;
    /// <summary>Bild in der Vorschau gezogen (Verschiebung in Bildpixeln) bzw. losgelassen.</summary>
    public event Action<float, float>? PreviewDragged;
    public event Action? PreviewDragEnded;
    public bool PreviewActive => _preview != null;
    private float _lastX, _lastY;

    public void SetPreview(float w, float h, float ox, float oy)
    {
        bool was = _preview != null;
        _preview = (w, h, ox, oy);
        if (!was) { _zoom = 1; _panX = _panY = 0; }
        Invalidate();
    }

    public void ClearPreview()
    {
        if (_preview == null) return;
        _preview = null;
        _zoom = 1; _panX = _panY = 0;
        Invalidate();
    }

    private float ContentW => _preview?.W ?? ImageWidth;
    private float ContentH => _preview?.H ?? ImageHeight;
    private float Fit => ImageWidth <= 0 || Width <= 0 ? 1 : (float)Math.Min(Width / ContentW, Height / ContentH);
    private float Scale => Fit * _zoom;
    /// <summary>Linke obere Ecke des Inhalts (Bild bzw. Vorschau-Leinwand) in der Ansicht.</summary>
    private float CX => (float)(Width - ContentW * Scale) / 2 + _panX;
    private float CY => (float)(Height - ContentH * Scale) / 2 + _panY;
    /// <summary>Linke obere Ecke des Bildes in der Ansicht.</summary>
    private float OffX => CX + (_preview?.OX ?? 0) * Scale;
    private float OffY => CY + (_preview?.OY ?? 0) * Scale;
    /// <summary>Das Bild nicht ganz aus der Ansicht schieben: seine Mitte bleibt innerhalb von Bild bzw. Ansicht.</summary>
    private void ClampPan()
    {
        float mx = (float)Math.Max(ContentW * Scale, Width) / 2, my = (float)Math.Max(ContentH * Scale, Height) / 2;
        _panX = Math.Clamp(_panX, -mx, mx); _panY = Math.Clamp(_panY, -my, my);
    }

    private (float X, float Y) ToImage(PointF v) => ((v.X - OffX) / Scale, (v.Y - OffY) / Scale);

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        if (_baseImg == null || ImageWidth <= 0) return;
        float s = Scale, ox = OffX, oy = OffY, w = ImageWidth * s, h = ImageHeight * s;
        if (_preview is { } pv)
        {
            canvas.FillColor = Color.FromRgba(128, 136, 144, 64);
            canvas.FillRectangle(CX, CY, pv.W * s, pv.H * s);
            canvas.StrokeColor = Colors.White;
            canvas.StrokeSize = 1.5f;
            canvas.StrokeDashPattern = new float[] { 6, 4 };
            canvas.DrawRectangle(CX, CY, pv.W * s, pv.H * s);
            canvas.StrokeDashPattern = null;
            canvas.DrawImage(_baseImg, ox, oy, w, h);
            return;
        }
        canvas.DrawImage(_baseImg, ox, oy, w, h);
        if (_colorImg != null) canvas.DrawImage(_colorImg, ox, oy, w, h);
        if (_maskImg != null || _extendImg != null)
        {
            canvas.SaveState();
            canvas.Alpha = 0.55f;
            if (_extendImg != null) canvas.DrawImage(_extendImg, ox, oy, w, h);
            if (_maskImg != null) canvas.DrawImage(_maskImg, ox, oy, w, h);
            canvas.RestoreState();
        }
        if (_pasteImg != null)
        {
            float px = ox + PasteX * s, py = oy + PasteY * s, pw = PasteW * s, ph = PasteH * s;
            canvas.DrawImage(_pasteImg, px, py, pw, ph);
            canvas.StrokeColor = Colors.White;
            canvas.StrokeSize = 1.5f;
            canvas.StrokeDashPattern = new float[] { 5, 3 };
            canvas.DrawRectangle(px, py, pw, ph);
            canvas.StrokeDashPattern = null;
        }
        if (Box is { } b)
        {
            int g = Inpaint.ContextGrow(b.W, b.H, Context);
            float x0 = Math.Max(0, b.X - g), y0 = Math.Max(0, b.Y - g);
            float x1 = Math.Min(ImageWidth, b.X + b.W + g), y1 = Math.Min(ImageHeight, b.Y + b.H + g);
            canvas.StrokeColor = Colors.White;
            canvas.StrokeSize = 1.5f;
            canvas.StrokeDashPattern = new float[] { 6, 4 };
            canvas.DrawRectangle(ox + x0 * s, oy + y0 * s, (x1 - x0) * s, (y1 - y0) * s);
            canvas.StrokeDashPattern = null;
            canvas.FontColor = Colors.White;
            canvas.FontSize = 12;
            canvas.DrawString($"Ausschnitt fürs Modell · {Context.ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))}×",
                ox + x0 * s + 6, Math.Max(14, oy + y0 * s - 6), HorizontalAlignment.Left);
        }
        if (_finger is { } f && _mode == Mode2.Draw)
        {
            canvas.StrokeColor = Colors.White;
            canvas.StrokeSize = 1.5f;
            canvas.DrawCircle(f.X, f.Y, Math.Max(3, BrushSize * s / 2));
        }
    }

    // ------------------------------------------------------------------ Berührung

    private void OnTouch(PointF[] t, int phase)
    {
        if (_base == null) return;
        if (phase == 2)
        {
            if (_mode == Mode2.Draw) CommitCurrent();
            if (_mode == Mode2.MovePreview) PreviewDragEnded?.Invoke();
            _mode = Mode2.None; _finger = null;
            Invalidate();
            return;
        }
        if (t.Length >= 2)
        {
            if (_mode == Mode2.Draw) DiscardCurrent();
            var c = new PointF((t[0].X + t[1].X) / 2, (t[0].Y + t[1].Y) / 2);
            float d = Math.Max(10, t[0].Distance(t[1]));
            if (_mode != Mode2.Gesture)
            {
                _mode = Mode2.Gesture; _finger = null;
                _g0Zoom = _zoom; _g0PanX = _panX; _g0PanY = _panY; _g0Center = c; _g0Dist = d;
            }
            else
            {
                // Bildpunkt unter der Fingermitte bei Gestenbeginn wandert mit der Mitte mit
                float s0 = Fit * _g0Zoom;
                float ox0 = (float)(Width - ContentW * s0) / 2 + _g0PanX, oy0 = (float)(Height - ContentH * s0) / 2 + _g0PanY;
                float ix = (_g0Center.X - ox0) / s0, iy = (_g0Center.Y - oy0) / s0;
                _zoom = Math.Clamp(_g0Zoom * d / _g0Dist, 1, 12);
                float s1 = Fit * _zoom;
                _panX = c.X - ix * s1 - (float)(Width - ContentW * s1) / 2;
                _panY = c.Y - iy * s1 - (float)(Height - ContentH * s1) / 2;
                ClampPan();
            }
            Invalidate();
            return;
        }
        if (t.Length == 0) return;
        if (_mode == Mode2.Gesture) return;   // ein Finger bleibt nach dem Zoomen liegen: nichts malen
        if (_mode == Mode2.None && phase != 0) return;   // Restfinger nach einer Geste malt erst nach neuem Aufsetzen
        if (_mode == Mode2.MovePreview || _mode == Mode2.None && PreviewActive && Mode != Tool.Pan)
        {
            if (_mode == Mode2.None) { _mode = Mode2.MovePreview; _lastX = t[0].X; _lastY = t[0].Y; }
            else { PreviewDragged?.Invoke((t[0].X - _lastX) / Scale, (t[0].Y - _lastY) / Scale); _lastX = t[0].X; _lastY = t[0].Y; }
            return;
        }
        if (_mode == Mode2.MovePaste || _mode == Mode2.None && PasteActive && Mode != Tool.Pan)
        {
            if (_mode == Mode2.None) { _mode = Mode2.MovePaste; _p0X = PasteX; _p0Y = PasteY; _g0Center = t[0]; }
            else { PasteX = _p0X + (t[0].X - _g0Center.X) / Scale; PasteY = _p0Y + (t[0].Y - _g0Center.Y) / Scale; }
            Invalidate();
            return;
        }
        if (_mode == Mode2.Pan || _mode == Mode2.None && Mode == Tool.Pan)
        {
            if (_mode == Mode2.None) { _mode = Mode2.Pan; _g0PanX = _panX; _g0PanY = _panY; _g0Center = t[0]; }
            else { _panX = _g0PanX + t[0].X - _g0Center.X; _panY = _g0PanY + t[0].Y - _g0Center.Y; ClampPan(); }
            Invalidate();
            return;
        }
        var (x, y) = ToImage(t[0]);
        _finger = t[0];
        if (_mode == Mode2.None)
        {
            _mode = Mode2.Draw;
            _cur = new Stroke(Mode, Mode == Tool.Color ? ToArgb(PaintColor) : MaskArgb, BrushSize, new() { (x, y) });
            _redo.Clear();
            PaintSegment(_cur, x, y, x, y);
        }
        else if (_cur != null)
        {
            var (px, py) = _cur.Points[^1];
            if (Math.Abs(px - x) + Math.Abs(py - y) < 0.5f) return;
            _cur.Points.Add((x, y));
            PaintSegment(_cur, px, py, x, y);
        }
        Invalidate();
    }

    private static int ToArgb(Color c) => (int)((uint)(c.Alpha * 255) << 24 | (uint)(c.Red * 255) << 16 | (uint)(c.Green * 255) << 8 | (uint)(c.Blue * 255));

    private void CommitCurrent()
    {
        if (_cur == null) return;
        _strokes.Add(_cur);
        _cur = null;
        UpdateBox();
        Changed?.Invoke();
    }

    private void DiscardCurrent()
    {
        _cur = null;
        Replay(raise: false);
    }

    // ------------------------------------------------------------------ Zeichnen in die Arbeitsbitmaps

    private void EnsureBitmaps(bool color)
    {
        int w = Math.Max(1, (int)Math.Round(ImageWidth * _work)), h = Math.Max(1, (int)Math.Round(ImageHeight * _work));
        if (_mask == null || _mask.Width != w || _mask.Height != h)
        {
            _color = null; _colorImg = null;
            _mask = ABitmap.CreateBitmap(w, h, ABitmap.Config.Argb8888!)!;
            _maskImg = new PlatformImage(_mask);
        }
        if (color && _color == null)
        {
            _color = ABitmap.CreateBitmap(w, h, ABitmap.Config.Argb8888!)!;
            _colorImg = new PlatformImage(_color);
        }
    }

    private void PaintSegment(Stroke st, float x0, float y0, float x1, float y1)
    {
        EnsureBitmaps(st.Tool == Tool.Color);
        using var p = new APaint { AntiAlias = true, StrokeWidth = Math.Max(1, st.Width * _work) };
        p.StrokeCap = APaint.Cap.Round!;
        p.StrokeJoin = APaint.Join.Round!;
        p.SetStyle(APaint.Style.Stroke);
        void Line(ABitmap? bmp)
        {
            if (bmp == null) return;
            using var c = new ACanvas(bmp);
            if (x0 == x1 && y0 == y1)
            {
                using var dot = new APaint { AntiAlias = true, Color = p.Color };
                if (st.Tool == Tool.Erase) dot.SetXfermode(new Android.Graphics.PorterDuffXfermode(Android.Graphics.PorterDuff.Mode.Clear!));
                c.DrawCircle(x0 * _work, y0 * _work, p.StrokeWidth / 2, dot);
            }
            else c.DrawLine(x0 * _work, y0 * _work, x1 * _work, y1 * _work, p);
        }
        if (st.Tool == Tool.Erase)
        {
            p.SetXfermode(new Android.Graphics.PorterDuffXfermode(Android.Graphics.PorterDuff.Mode.Clear!));
            Line(_mask); Line(_color);
        }
        else
        {
            p.Color = new Android.Graphics.Color(st.Argb);
            Line(st.Tool == Tool.Color ? _color : _mask);
        }
    }

    /// <summary>Maske und Farbe aus der Strichliste neu aufbauen.</summary>
    private void Replay(bool raise = true)
    {
        if (ImageWidth <= 0) return;
        EnsureBitmaps(false);
        _mask!.EraseColor(0);
        _color?.EraseColor(0);
        foreach (var st in _strokes)
        {
            var pts = st.Points;
            PaintSegment(st, pts[0].X, pts[0].Y, pts[0].X, pts[0].Y);
            for (int i = 1; i < pts.Count; i++) PaintSegment(st, pts[i - 1].X, pts[i - 1].Y, pts[i].X, pts[i].Y);
        }
        UpdateBox();
        Invalidate();
        if (raise) Changed?.Invoke();
    }

    /// <summary>Gemalte Deckung je Pixel (Maske oder Farbe) in Arbeitsauflösung.</summary>
    private byte[] Coverage(out int w, out int h, bool withExtend = true)
    {
        w = _mask?.Width ?? 0; h = _mask?.Height ?? 0;
        var gray = new byte[w * h];
        if (_mask == null) return gray;
        var px = new int[w * h];
        _mask.GetPixels(px, 0, w, 0, 0, w, h);
        for (int i = 0; i < px.Length; i++) gray[i] = (byte)((uint)px[i] >> 24);
        if (_color != null)
        {
            _color.GetPixels(px, 0, w, 0, 0, w, h);
            for (int i = 0; i < px.Length; i++) { byte a = (byte)((uint)px[i] >> 24); if (a > gray[i]) gray[i] = a; }
        }
        if (withExtend && _extendGray != null)
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { byte e = ExtendAt(x, y); if (e > gray[y * w + x]) gray[y * w + x] = e; }
        return gray;
    }

    private void UpdateBox()
    {
        if (_extendGray == null && _strokes.All(s => s.Tool == Tool.Erase)) { Box = null; return; }
        var gray = Coverage(out int w, out int h);
        if (Inpaint.MaskBox(gray, w, h) is not { } b) { Box = null; return; }
        int x = (int)Math.Floor(b.X / _work), y = (int)Math.Floor(b.Y / _work);
        int x1 = Math.Min(ImageWidth, (int)Math.Ceiling((b.X + b.W) / _work)), y1 = Math.Min(ImageHeight, (int)Math.Ceiling((b.Y + b.H) / _work));
        Box = (x, y, x1 - x, y1 - y);
    }

    // ------------------------------------------------------------------ Ausgabe

    /// <summary>Maske in Bildgröße als PNG: weiß = neu zeichnen, schwarz = behalten.</summary>
    public byte[] MaskPng()
    {
        var gray = Coverage(out int w, out int h, withExtend: false);
        var px = new int[w * h];
        // Gemaltes hart (weiß), der Verlauf des erweiterten Randes bleibt als Grauwert erhalten
        for (int i = 0; i < px.Length; i++)
        {
            int g = gray[i] > 8 ? 255 : _extendGray != null ? ExtendAt(i % w, i / w) : 0;
            px[i] = unchecked((int)0xFF000000) | g << 16 | g << 8 | g;
        }
        using var small = ABitmap.CreateBitmap(px, w, h, ABitmap.Config.Argb8888!)!;
        using var full = w == ImageWidth && h == ImageHeight ? null : ABitmap.CreateScaledBitmap(small, ImageWidth, ImageHeight, true);
        return Png(full ?? small);
    }

    /// <summary>Bild fürs Modell: Original, mit Farbskizze darübergemalt.</summary>
    public byte[] InitImage()
    {
        if (_color == null || !HasColor) return File.ReadAllBytes(ImagePath!);
        using var copy = _base!.Copy(ABitmap.Config.Argb8888!, true)!;
        using var c = new ACanvas(copy);
        using var p = new APaint { FilterBitmap = true, AntiAlias = true };
        c.DrawBitmap(_color, null, new Android.Graphics.Rect(0, 0, ImageWidth, ImageHeight), p);
        return Png(copy);
    }

    private static byte[] Png(ABitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Compress(ABitmap.CompressFormat.Png!, 100, ms);
        return ms.ToArray();
    }

    /// <summary>Speicher freigeben, wenn die Seite geschlossen wird.</summary>
    public void Release()
    {
        // nicht Recycle(): die Seite kann während der Schließen-Animation noch einmal zeichnen – der GC räumt auf
        _baseImg = _maskImg = _colorImg = _pasteImg = null;
        _pasteBmp = null;
        ClearExtend();
        _base = _mask = _color = null;
        _strokes.Clear(); _redo.Clear();
    }
}
