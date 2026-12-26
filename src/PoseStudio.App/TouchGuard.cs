using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace PoseStudio.App;

/// <summary>Trennt Scrollen und Bedienen, in der ganzen App: Ein Regler folgt dem Finger erst bei waagerechter Bewegung, ein Eingabefeld öffnet sich
/// erst beim Antippen, und das Mausrad verstellt keine Felder.</summary>
internal static class TouchGuard
{
    private const double Slack = 8;
    private enum State { Waiting, Dragging }

    private static Slider? _slider;
    private static TextBox? _box;
    private static State _state;
    private static Point _start;
    private static double _from;
    private static int _pointer = -1;
    private static bool _on;

    public static void Register()
    {
        if (_on) return;
        _on = true;
        InputElement.PointerPressedEvent.AddClassHandler<Slider>(SliderPressed, RoutingStrategies.Tunnel);
        InputElement.PointerMovedEvent.AddClassHandler<Slider>(SliderMoved, RoutingStrategies.Tunnel);
        InputElement.PointerReleasedEvent.AddClassHandler<Slider>((_, e) => { if (Mine(e)) { e.Handled = true; Drop(); } }, RoutingStrategies.Tunnel);
        InputElement.PointerCaptureLostEvent.AddClassHandler<Slider>((_, e) => { if (e.Pointer.Id == _pointer) Drop(); }, RoutingStrategies.Direct | RoutingStrategies.Bubble, true);
        InputElement.PointerPressedEvent.AddClassHandler<TextBox>(BoxPressed, RoutingStrategies.Tunnel);
        InputElement.PointerReleasedEvent.AddClassHandler<TextBox>(BoxReleased, RoutingStrategies.Tunnel);
        InputElement.PointerWheelChangedEvent.AddClassHandler<NumericUpDown>(Wheel, RoutingStrategies.Tunnel);
        InputElement.PointerWheelChangedEvent.AddClassHandler<ComboBox>((c, e) => { if (!c.IsDropDownOpen) Wheel(c, e); }, RoutingStrategies.Tunnel);
    }

    private static bool Finger(PointerEventArgs e) => e.Pointer.Type != PointerType.Mouse;
    private static bool Mine(PointerEventArgs e) => _slider != null && e.Pointer.Id == _pointer;
    private static void Drop() { _slider = null; _box = null; _pointer = -1; }

    // ================================================================= Regler

    private static void SliderPressed(Slider s, PointerPressedEventArgs e)
    {
        if (!Finger(e)) return;
        // Das Scrollen darf den Finger trotzdem übernehmen
        e.Handled = true; _slider = s; _box = null; _pointer = e.Pointer.Id; _state = State.Waiting; _start = e.GetPosition(s); _from = s.Value;
    }

    private static void SliderMoved(Slider s, PointerEventArgs e)
    {
        if (!Mine(e) || !ReferenceEquals(s, _slider)) return;
        e.Handled = true; var d = e.GetPosition(s) - _start;
        if (_state == State.Waiting)
        {
            if (Math.Abs(d.X) < Slack || Math.Abs(d.X) <= Math.Abs(d.Y)) return;
            _state = State.Dragging; _start = e.GetPosition(s); e.Pointer.Capture(s); d = default;
        }
        e.PreventGestureRecognition(); double way = Math.Max(1, s.Bounds.Width - 20);
        s.Value = Math.Clamp(Math.Round(_from + d.X / way * (s.Maximum - s.Minimum)), s.Minimum, s.Maximum);
    }

    // ================================================================= Eingabefelder

    private static void BoxPressed(TextBox b, PointerPressedEventArgs e)
    {
        // Ist das Feld schon offen, gehören Cursor und Auswahl ihm
        if (!Finger(e) || b.IsFocused || !b.IsEffectivelyEnabled) return;
        e.Handled = true; _box = b; _slider = null; _pointer = e.Pointer.Id; _start = e.GetPosition(b);
    }

    private static void BoxReleased(TextBox b, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(b, _box) || e.Pointer.Id != _pointer) return;
        var at = e.GetPosition(b); Drop(); if (Math.Abs(at.X - _start.X) > Slack || Math.Abs(at.Y - _start.Y) > Slack) return;
        e.Handled = true; b.Focus(NavigationMethod.Pointer);
        if (b.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().FirstOrDefault() is { } text) { b.CaretIndex = text.TextLayout.HitTestPoint(e.GetPosition(text)).TextPosition; b.SelectionStart = b.SelectionEnd = b.CaretIndex; }
    }

    // ================================================================= Mausrad

    private static void Wheel(Control c, PointerWheelEventArgs e)
    {
        for (var up = c.FindAncestorOfType<ScrollViewer>(); up != null; up = up.FindAncestorOfType<ScrollViewer>())
        {
            double most = up.Extent.Height - up.Viewport.Height; if (most <= 0) continue;
            up.Offset = new Vector(up.Offset.X, Math.Clamp(up.Offset.Y - e.Delta.Y * 50, 0, most)); break;
        }
        e.Handled = true;
    }
}
