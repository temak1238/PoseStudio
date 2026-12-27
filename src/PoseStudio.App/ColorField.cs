using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace PoseStudio.App;

/// <summary>Farbfläche zum Tippen und Ziehen: links nach rechts kräftiger, oben nach unten dunkler; darunter der Streifen mit den Farbtönen.
/// Der Farbton bleibt auch bei Grau, Weiß und Schwarz erhalten.</summary>
internal sealed class ColorField : Control
{
    private const double Strip = 36, Gap = 14, Knob = 11, Round = 10;
    private enum Part { None, Area, Hue }
    private static readonly IBrush White = new ImmutableLinearGradientBrush([new ImmutableGradientStop(0, Colors.White), new ImmutableGradientStop(1, Color.FromArgb(0, 255, 255, 255))], startPoint: RelativePoint.TopLeft, endPoint: new RelativePoint(1, 0, RelativeUnit.Relative));
    private static readonly IBrush Black = new ImmutableLinearGradientBrush([new ImmutableGradientStop(0, Color.FromArgb(0, 0, 0, 0)), new ImmutableGradientStop(1, Colors.Black)], startPoint: RelativePoint.TopLeft, endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));
    private static readonly IBrush Rainbow = new ImmutableLinearGradientBrush(Enumerable.Range(0, 7).Select(i => new ImmutableGradientStop(i / 6.0, Rgb(i * 60 % 360, 1, 1))).ToArray(), startPoint: RelativePoint.TopLeft, endPoint: new RelativePoint(1, 0, RelativeUnit.Relative));
    private static readonly IPen Outer = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(170, 0, 0, 0)), 5), Inner = new ImmutablePen(Brushes.White.ToImmutable(), 3);
    private Part _drag;

    public double Hue { get; private set; }
    public double Saturation { get; private set; }
    public double Brightness { get; private set; }
    /// <summary>Nur bei Eingaben des Benutzers.</summary>
    public event Action? Changed;

    public ColorField() { Height = 250; Focusable = true; Cursor = new Cursor(StandardCursorType.Cross); AutomationProperties.SetName(this, "Farbfläche"); }

    internal Rect Area => new(0, 0, Bounds.Width, Math.Max(1, Bounds.Height - Strip - Gap));
    internal Rect HueStrip => new(0, Bounds.Height - Strip, Bounds.Width, Strip);

    public void Show(double hue, double saturation, double brightness) { Hue = hue; Saturation = saturation; Brightness = brightness; InvalidateVisual(); }

    private static Color Rgb(double h, double s, double v) { var c = ColorPanel.FromHsv(h, s, v); return Color.FromRgb(c.R, c.G, c.B); }

    public override void Render(DrawingContext c)
    {
        var a = Area; var h = HueStrip;
        c.DrawRectangle(new ImmutableSolidColorBrush(Rgb(Hue, 1, 1)), null, a, Round, Round); c.DrawRectangle(White, null, a, Round, Round); c.DrawRectangle(Black, null, a, Round, Round);
        c.DrawRectangle(Rainbow, null, h, Round, Round);
        Dot(new Point(Inside(a.X + Saturation * a.Width, a.X, a.Right), Inside(a.Y + (1 - Brightness) * a.Height, a.Y, a.Bottom)), Rgb(Hue, Saturation, Brightness));
        Dot(new Point(Inside(h.X + Hue / 360 * h.Width, h.X, h.Right), h.Center.Y), Rgb(Hue, 1, 1));
        void Dot(Point p, Color fill) { c.DrawEllipse(null, Outer, p, Knob, Knob); c.DrawEllipse(new ImmutableSolidColorBrush(fill), Inner, p, Knob, Knob); }
        static double Inside(double v, double lo, double hi) => Math.Clamp(v, lo + Knob + 2, Math.Max(lo + Knob + 2, hi - Knob - 2));
    }

    private void Pick(Point p)
    {
        if (_drag == Part.Area) { var a = Area; Saturation = Math.Clamp(p.X / Math.Max(1, a.Width), 0, 1); Brightness = 1 - Math.Clamp(p.Y / a.Height, 0, 1); }
        else Hue = Math.Clamp(p.X / Math.Max(1, Bounds.Width), 0, 1) * 359;
        InvalidateVisual(); Changed?.Invoke();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e); var p = e.GetPosition(this);
        // Ziehen auf der Fläche darf den Dialog nicht scrollen
        _drag = p.Y < Area.Bottom + Gap / 2 ? Part.Area : Part.Hue; e.Pointer.Capture(this); e.PreventGestureRecognition(); e.Handled = true; Focus(); Pick(p);
    }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); if (_drag == Part.None) return; e.PreventGestureRecognition(); e.Handled = true; Pick(e.GetPosition(this)); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); _drag = Part.None; e.Pointer.Capture(null); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _drag = Part.None; }

    /// <summary>Pfeiltasten verschieben auf der Fläche, mit Umschalt links/rechts den Farbton.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e); int x = e.Key == Key.Right ? 1 : e.Key == Key.Left ? -1 : 0, y = e.Key == Key.Up ? 1 : e.Key == Key.Down ? -1 : 0; if (x == 0 && y == 0) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Hue = Math.Clamp(Hue + x * 3, 0, 359); else { Saturation = Math.Clamp(Saturation + x * 0.02, 0, 1); Brightness = Math.Clamp(Brightness + y * 0.02, 0, 1); }
        e.Handled = true; InvalidateVisual(); Changed?.Invoke();
    }
}
