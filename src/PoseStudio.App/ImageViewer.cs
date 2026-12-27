using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace PoseStudio.App;

/// <summary>Bild zum Hineinsehen: zwei Finger, Mausrad oder Doppeltippen vergrößern, Ziehen verschiebt. Unvergrößert blättert Wischen, wenn <see cref="Swiped"/> genutzt wird.</summary>
public sealed class ImageViewer : Control
{
    private readonly Dictionary<int, Point> _pointers = new();
    private Bitmap? _image;
    private double _zoom = 1, _span;
    private Point _shift, _last, _down;
    private bool _moved, _swipe;
    private double _drag;

    public ImageViewer() { ClipToBounds = true; _single.Tick += (_, _) => { _single.Stop(); SingleTapped?.Invoke(); }; }

    /// <summary>Einmal angetippt; bei einem Doppeltippen kommt es nicht. Nur in der Großansicht genutzt, weil es kurz wartet.</summary>
    public event Action? SingleTapped;
    private readonly Avalonia.Threading.DispatcherTimer _single = new() { Interval = TimeSpan.FromMilliseconds(230) };

    /// <summary>Zur Seite gewischt: +1 zum nächsten Bild, −1 zum vorherigen.</summary>
    public event Action<int>? Swiped;
    /// <summary>Gibt es in dieser Richtung noch ein Bild? Sonst gibt das Bild beim Wischen nur ein Stück nach.</summary>
    public Func<int, bool> CanSwipe { get; set; } = _ => true;

    /// <summary>Angetippt, ohne zu ziehen.</summary>
    public event Action? Tapped1;
    public double Zoom => _zoom;

    /// <summary>Bild zeigen; es gehört danach der Ansicht und wird mit dem nächsten freigegeben.</summary>
    /// <param name="keep">Ausschnitt behalten (Vorschau desselben Bildes).</param>
    public void Show(Bitmap? image, bool keep = false) { if (!ReferenceEquals(_image, image)) _image?.Dispose(); _image = image; _drag = 0; if (!keep) { _zoom = 1; _shift = default; } InvalidateVisual(); }
    public Bitmap? Image => _image;

    private Rect Place()
    {
        if (_image == null) return default;
        double w = _image.PixelSize.Width, h = _image.PixelSize.Height, s = Math.Min(Bounds.Width / w, Bounds.Height / h) * _zoom;
        return new Rect((Bounds.Width - w * s) / 2 + _shift.X + _drag, (Bounds.Height - h * s) / 2 + _shift.Y, w * s, h * s);
    }

    public override void Render(DrawingContext c)
    {
        c.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));   // auch der Rand nimmt Gesten an
        if (_image == null || Bounds.Width < 1) return;
        using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = _zoom > 3 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality })) c.DrawImage(_image, Place());
    }

    /// <summary>Vergrößern um einen Punkt der Ansicht, der stehen bleibt.</summary>
    public void ZoomAt(Point at, double factor)
    {
        double to = Math.Clamp(_zoom * factor, 1, 12), f = to / _zoom; var mid = new Point(Bounds.Width / 2, Bounds.Height / 2);
        _shift = at - mid - (at - mid - _shift) * f; _zoom = to; Limit();
    }

    /// <summary>Das Bild nie ganz aus der Ansicht schieben.</summary>
    private void Limit()
    {
        var r = Place(); double x = Math.Max(0, (r.Width - Bounds.Width) / 2), y = Math.Max(0, (r.Height - Bounds.Height) / 2);
        _shift = new Point(Math.Clamp(_shift.X, -x, x), Math.Clamp(_shift.Y, -y, y)); InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e) { base.OnSizeChanged(e); Limit(); }
    /// <summary>Mausrad um eine Raste gedreht: +1 nach unten, −1 nach oben. Genutzt blättert das Rad, sonst vergrößert es.</summary>
    public event Action<int>? Wheeled;
    private double _wheel;

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e); e.Handled = true;
        if (Wheeled == null) { ZoomAt(e.GetPosition(this), Math.Pow(1.2, e.Delta.Y)); return; }
        // Touchpads melden viele kleine Schritte: erst eine ganze Raste blättert
        if (_wheel * e.Delta.Y > 0) _wheel = 0; _wheel -= e.Delta.Y; int steps = (int)Math.Truncate(_wheel + Math.Sign(_wheel) * 1e-6); if (steps == 0) return;
        _wheel -= steps; Wheeled.Invoke(steps);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e); var p = e.GetPosition(this); e.Pointer.Capture(this); _pointers[e.Pointer.Id] = p; _last = Center(); _span = Span();
        if (_pointers.Count == 1) { _down = p; _moved = false; _swipe = Swiped != null && _zoom <= 1.01; } else { _moved = true; StopSwipe(); }
        if (e.ClickCount == 2) { _single.Stop(); ZoomAt(p, _zoom > 1.01 ? 1 / _zoom : 2.5); _moved = true; StopSwipe(); }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e); if (!_pointers.ContainsKey(e.Pointer.Id)) return;
        _pointers[e.Pointer.Id] = e.GetPosition(this); var c = Center();
        if (Math.Abs(c.X - _down.X) + Math.Abs(c.Y - _down.Y) > 8) _moved = true;
        if (_swipe) { double x = c.X - _down.X; _drag = !_moved || Math.Abs(x) < Math.Abs(c.Y - _down.Y) ? 0 : CanSwipe(x < 0 ? 1 : -1) ? x : x * 0.25; InvalidateVisual(); return; }
        if (_pointers.Count > 1 && Span() is > 10 and var s) { if (_span > 10) ZoomAt(c, s / _span); _span = s; }
        _shift += c - _last; _last = c; Limit();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); bool tap = _pointers.Count == 1 && !_moved; int step = _drag < 0 ? 1 : -1; bool swipe = _swipe && Math.Abs(_drag) > Math.Clamp(Bounds.Width * 0.12, 40, 120) && CanSwipe(step);
        if (swipe) _swipe = false; End(e.Pointer); if (swipe) { Swiped?.Invoke(step); return; } if (!tap) return; Tapped1?.Invoke(); if (SingleTapped != null) _single.Start(); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); End(e.Pointer); }
    /// <summary>Angefangenes Wischen zurücknehmen; nach einem fertigen Wisch bleibt das Bild stehen, bis das nächste geladen ist.</summary>
    private void StopSwipe() { if (!_swipe) return; _swipe = false; _drag = 0; InvalidateVisual(); }
    private void End(IPointer p) { StopSwipe(); if (_pointers.Remove(p.Id) && _pointers.Count > 0) { _last = Center(); _span = Span(); } }
    private Point Center() { var a = _pointers.Values; return new Point(a.Average(p => p.X), a.Average(p => p.Y)); }
    private double Span() { var a = _pointers.Values.ToArray(); return a.Length < 2 ? 0 : Math.Sqrt(Math.Pow(a[0].X - a[1].X, 2) + Math.Pow(a[0].Y - a[1].Y, 2)); }
}
