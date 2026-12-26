using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PoseStudio.Swarm;
using SkiaSharp;

namespace PoseStudio.App;

/// <summary>Malfläche des Bearbeiters. Ein Finger malt, zwei Finger zoomen und verschieben; am PC Mausrad und rechte Maustaste.</summary>
public sealed class EditCanvas : Control
{
    private enum Act { None, Draw, Gesture, Pan, Paste, Preview }

    private readonly Dictionary<int, Point> _pointers = new();
    private WriteableBitmap? _mask, _paint, _soft;
    private Bitmap? _image, _paste;
    private byte[]? _shown;
    private bool _dirty = true, _softDirty = true;
    private Act _act;
    private double _zoom = 1, _span;
    private Point _shift, _last;
    private Point? _finger;

    public EditCanvas(EditLayers layers)
    {
        Layers = layers; ClipToBounds = true; Cursor = new Cursor(StandardCursorType.Cross);
        layers.Changed += () => { _dirty = _softDirty = true; InvalidateVisual(); };
    }

    public EditLayers Layers { get; }
    public EditTool Tool { get; set; }
    public uint PaintColor { get; set; } = 0xFFE53935;
    /// <summary>Pinselgröße in Bildpunkten.</summary>
    public double Brush { get; set; } = 64;
    private double _context = 2;
    public double Context { get => _context; set { _context = value; InvalidateVisual(); } }

    // ================================================================= Einfügen und Vorschau beim Erweitern

    /// <summary>Lose aufliegendes Bild in Bildpunkten, null = keins.</summary>
    public Rect? Paste { get; private set; }
    public void SetPaste(Bitmap? picture, Rect at = default) { _paste = picture; Paste = picture == null ? null : at; InvalidateVisual(); }
    public void ResizePaste(double w, double h) { if (Paste is { } r) { Paste = new Rect(r.Center.X - w / 2, r.Center.Y - h / 2, w, h); InvalidateVisual(); } }

    private Rect? _plan;   // Leinwand relativ zum Bild, in Bildpunkten
    /// <summary>Geplante Leinwand (relativ zur linken oberen Bildecke) zeigen; ziehen verschiebt das Bild darin.</summary>
    public void SetPreview(Rect? canvas) { if (_plan == null != (canvas == null)) ResetView(); _plan = canvas; InvalidateVisual(); }
    public event Action<Vector>? PreviewDragged;
    public event Action? PreviewDropped;

    // ================================================================= Ansicht

    public void ResetView() { _zoom = 1; _shift = default; InvalidateVisual(); }
    private Rect Content => _plan ?? new Rect(0, 0, Math.Max(1, Layers.Width), Math.Max(1, Layers.Height));
    private double Fit => Math.Min(Bounds.Width / Content.Width, Bounds.Height / Content.Height);
    private double Factor => Fit * _zoom;
    /// <summary>Linke obere Bildecke in der Ansicht.</summary>
    private Point Origin => new((Bounds.Width - Content.Width * Factor) / 2 + _shift.X - Content.X * Factor, (Bounds.Height - Content.Height * Factor) / 2 + _shift.Y - Content.Y * Factor);
    private Rect ToView(Rect r) => new(Origin.X + r.X * Factor, Origin.Y + r.Y * Factor, r.Width * Factor, r.Height * Factor);
    internal Point ToView(double x, double y) => new(Origin.X + x * Factor, Origin.Y + y * Factor);
    private SKPoint ToImage(Point p) => new((float)((p.X - Origin.X) / Factor), (float)((p.Y - Origin.Y) / Factor));

    private void ZoomAt(Point at, double by)
    {
        double to = Math.Clamp(_zoom * by, 1, 16), f = to / _zoom; var mid = new Point(Bounds.Width / 2, Bounds.Height / 2);
        _shift = at - mid - (at - mid - _shift) * f; _zoom = to; Limit();
    }

    private void Limit()
    {
        double x = Math.Max(Content.Width * Factor, Bounds.Width) / 2, y = Math.Max(Content.Height * Factor, Bounds.Height) / 2;
        _shift = new Point(Math.Clamp(_shift.X, -x, x), Math.Clamp(_shift.Y, -y, y)); InvalidateVisual();
    }

    private static void Copy(SKBitmap from, ref WriteableBitmap? to)
    {
        var size = new PixelSize(from.Width, from.Height); if (to?.PixelSize != size) to = new WriteableBitmap(size, new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var f = to.Lock(); using var px = from.PeekPixels(); px.ReadPixels(from.Info, f.Address, f.RowBytes);
    }

    public override void Render(DrawingContext c)
    {
        c.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); if (Layers.Width == 0 || Bounds.Width < 1) return;
        if (!ReferenceEquals(_shown, Layers.File)) { _shown = Layers.File; _image = new Bitmap(new MemoryStream(_shown)); }
        var line = new Pen(Brushes.White, 1.5, new DashStyle([5, 4], 0)); var pic = ToView(new Rect(0, 0, Layers.Width, Layers.Height));
        if (_plan is { } plan) { c.FillRectangle(new SolidColorBrush(0x40808890), ToView(plan)); c.DrawImage(_image!, pic); c.DrawRectangle(line, ToView(plan)); return; }
        if (_dirty) { _dirty = false; Copy(Layers.Mask, ref _mask); Copy(Layers.Paint, ref _paint); }
        if (_softDirty) { _softDirty = false; if (Layers.Soft is { } s) Copy(s, ref _soft); else _soft = null; }
        c.DrawImage(_image!, pic); c.DrawImage(_paint!, pic);
        using (c.PushOpacity(0.55)) { if (_soft != null) c.DrawImage(_soft, pic); c.DrawImage(_mask!, pic); }
        if (Paste is { } paste) { c.DrawImage(_paste!, ToView(paste)); c.DrawRectangle(line, ToView(paste)); }
        if (Layers.Box is { } b && _act != Act.Draw)
        {
            int g = Inpaint.ContextGrow(b.W, b.H, Context); double x0 = Math.Max(0, b.X - g), y0 = Math.Max(0, b.Y - g); var r = ToView(new Rect(new Point(x0, y0), new Point(Math.Min(Layers.Width, b.X + b.W + g), Math.Min(Layers.Height, b.Y + b.H + g))));
            c.DrawRectangle(line, r); c.DrawText(new FormattedText("Ausschnitt fürs Modell", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.White), new Point(r.X + 6, Math.Max(2, r.Y - 18)));
        }
        if (_finger is { } f && Tool != EditTool.Hand && Paste == null) c.DrawEllipse(null, new Pen(Brushes.White, 1.5), f, Math.Max(3, Brush * Factor / 2), Math.Max(3, Brush * Factor / 2));
    }

    // ================================================================= Gesten

    protected override void OnSizeChanged(SizeChangedEventArgs e) { base.OnSizeChanged(e); if (Bounds.Width > 0) Limit(); }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) { base.OnPointerWheelChanged(e); ZoomAt(e.GetPosition(this), Math.Pow(1.2, e.Delta.Y)); e.Handled = true; }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); if (_act == Act.None) { _finger = null; InvalidateVisual(); } }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e); if (Layers.Width == 0) return; var at = e.GetPosition(this); e.Pointer.Capture(this); _pointers[e.Pointer.Id] = at; e.Handled = true;
        if (_pointers.Count > 1) { if (_act == Act.Draw) Layers.Discard(); _act = Act.Gesture; _finger = null; _last = Center(); _span = Span(); return; }
        _last = at; var by = e.GetCurrentPoint(this).Properties;
        _act = by.IsRightButtonPressed || by.IsMiddleButtonPressed || Tool == EditTool.Hand ? Act.Pan : _plan != null ? Act.Preview : Paste != null ? Act.Paste : Act.Draw;
        if (_act == Act.Draw) { _finger = at; Layers.Begin(Tool, PaintColor, (float)Brush, ToImage(at)); _dirty = true; InvalidateVisual(); }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e); var at = e.GetPosition(this);
        if (!_pointers.ContainsKey(e.Pointer.Id)) { if (e.Pointer.Type == PointerType.Mouse) { _finger = at; InvalidateVisual(); } return; }
        // Schnelle Bewegungen liefern mehrere Zwischenpunkte auf einmal
        if (_act == Act.Draw) { foreach (var p in e.GetIntermediatePoints(this)) Layers.Extend(ToImage(p.Position)); _pointers[e.Pointer.Id] = _finger.GetValueOrDefault(at); _finger = at; _dirty = true; InvalidateVisual(); return; }
        _pointers[e.Pointer.Id] = at; var now = Center(); var d = now - _last;
        switch (_act)
        {
            case Act.Gesture when _pointers.Count > 1: _shift += d; if (Span() is > 10 and var s) { if (_span > 10) ZoomAt(now, s / _span); _span = s; } Limit(); break;
            case Act.Pan: _shift += d; Limit(); break;
            case Act.Paste when Paste is { } r: Paste = r.Translate(d / Factor); InvalidateVisual(); break;
            case Act.Preview: PreviewDragged?.Invoke(d / Factor); break;
        }
        _last = now;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); End(e.Pointer); if (e.Pointer.Type != PointerType.Mouse) _finger = null; InvalidateVisual(); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); End(e.Pointer); }

    private void End(IPointer p)
    {
        if (!_pointers.Remove(p.Id)) return;
        if (_act == Act.Draw) { _act = Act.None; Layers.Commit(); } else if (_act == Act.Preview) { _act = Act.None; PreviewDropped?.Invoke(); }
        // Ein liegen gebliebener Finger malt erst nach neuem Aufsetzen
        if (_pointers.Count == 0) _act = Act.None; else { _last = Center(); _span = Span(); }
    }

    private Point Center() { var a = _pointers.Values; return new Point(a.Average(p => p.X), a.Average(p => p.Y)); }
    private double Span() { var a = _pointers.Values.ToArray(); return a.Length < 2 ? 0 : Math.Sqrt(Math.Pow(a[0].X - a[1].X, 2) + Math.Pow(a[0].Y - a[1].Y, 2)); }
}
