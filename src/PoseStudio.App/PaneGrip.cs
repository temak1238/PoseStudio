using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace PoseStudio.App;

/// <summary>Griff an der Kante des Bedienfelds: Ziehen ändert seine Breite (quer) oder Höhe (hochkant), Doppeltippen setzt sie zurück.</summary>
internal sealed class PaneGrip : Panel
{
    private const double Reach = 24;
    private readonly Rectangle _mark = new() { RadiusX = 2.5, RadiusY = 2.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private double? _start;
    private bool _portrait;

    public PaneGrip()
    {
        Background = Brushes.Transparent; Children.Add(_mark); _mark.Fill = new SolidColorBrush(0xFF8791A5);   // auf hellem und dunklem Grund zu sehen
        AutomationProperties.SetName(this, "Größe des Bedienfelds"); ToolTip.SetTip(this, "Ziehen ändert die Größe, Doppeltippen setzt sie zurück"); Portrait = false;
    }

    /// <summary>Griff gefasst; danach meldet <see cref="Dragged"/> den Weg seit hier (größer als 0 = Bedienfeld wächst).</summary>
    public event Action? Grabbed;
    public event Action<double>? Dragged;
    public event Action? Dropped;
    public event Action? Reset;

    public bool Portrait
    {
        get => _portrait;
        set
        {
            _portrait = value; Width = value ? double.NaN : Reach; Height = value ? Reach : double.NaN; HorizontalAlignment = value ? HorizontalAlignment.Stretch : HorizontalAlignment.Left; VerticalAlignment = value ? VerticalAlignment.Top : VerticalAlignment.Stretch;
            // Liegt zur Hälfte über der Ansicht, sonst wäre die Kante kaum zu treffen
            Margin = value ? new Thickness(90, -Reach / 2, 90, 0) : new Thickness(-Reach / 2, 90, 0, 90); (_mark.Width, _mark.Height) = value ? (52, 5) : (5, 52); Cursor = new Cursor(value ? StandardCursorType.SizeNorthSouth : StandardCursorType.SizeWestEast);
        }
    }

    // Gemessen am Elternelement: Der Griff selbst wandert beim Ziehen mit
    private double At(PointerEventArgs e) { var p = e.GetPosition((Visual?)Parent); return _portrait ? p.Y : p.X; }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e); e.Handled = true; if (e.ClickCount == 2) { _start = null; Reset?.Invoke(); return; }
        e.Pointer.Capture(this); _start = At(e); Grabbed?.Invoke();
    }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); if (_start is not { } s) return; e.PreventGestureRecognition(); e.Handled = true; Dragged?.Invoke(s - At(e)); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); End(); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); End(); }
    private void End() { if (_start == null) return; _start = null; Dropped?.Invoke(); }
}
