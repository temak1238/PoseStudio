using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;

namespace PoseStudio.App;

using Geometry = Avalonia.Media.Geometry;

/// <summary>Bausteine der Oberfläche, damit alle Bereiche gleich aussehen und sich gleich bedienen.</summary>
internal static class Kit
{
    public static TextBlock Text(string text, string look = "label") => new() { Text = text, Classes = { look } };

    public static Button Button(string text, Action click, string? look = null)
    {
        var b = new Button { Content = text };
        if (look != null) b.Classes.Add(look);
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Icon(string kind, string name, Action? click = null)
    {
        var b = new Button { Content = new StrokeIcon { Kind = kind }, Classes = { "icon" } };
        ToolTip.SetTip(b, name); AutomationProperties.SetName(b, name);
        if (click != null) b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Beschriftung über einem Bedienelement.</summary>
    public static StackPanel Labeled(string text, Control c) { AutomationProperties.SetName(c, text); return new StackPanel { Spacing = 6, Children = { Text(text), c } }; }

    public static SwitchRow Switch(string text, bool on, Action<bool> changed) { var s = new SwitchRow(text, on); s.Changed += changed; return s; }

    /// <summary>Raster mit gleich breiten Spalten und Abstand.</summary>
    public static UniformGrid Tiles(int columns, params Control[] items)
    {
        var g = new UniformGrid { Columns = columns, RowSpacing = 6, ColumnSpacing = 6, UseLayoutRounding = false };
        // Wenig Rand, damit auch längere Beschriftungen in schmale Kacheln passen
        foreach (var b in items.OfType<Button>()) if (b is not RadioButton && !b.Classes.Contains("menu")) b.Padding = new Thickness(6, 0);
        g.Children.AddRange(items);
        return g;
    }

    /// <summary>Verkleinert oder vergrößert seinen Inhalt; null = unverändert (bleibt pixelgenau).</summary>
    public static ScaleTransform? Zoom(double scale) => Math.Abs(scale - 1) < 0.001 ? null : new(scale, scale);
}

/// <summary>Schalter mit Beschriftung daneben, die bei Platzmangel umbricht; auch der Text schaltet um.</summary>
internal sealed class SwitchRow : UserControl
{
    private readonly ToggleSwitch _switch;
    public event Action<bool>? Changed;

    public SwitchRow(string text, bool on)
    {
        _switch = new ToggleSwitch { IsChecked = on, OnContent = null, OffContent = null, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center }; AutomationProperties.SetName(_switch, text);
        _switch.IsCheckedChanged += (_, _) => Changed?.Invoke(_switch.IsChecked == true);
        var label = new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
        label.PointerPressed += (_, _) => _switch.IsChecked = _switch.IsChecked != true;
        Grid.SetColumn(label, 1);
        Content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), MinHeight = 40, Children = { _switch, label } };
    }

    public bool IsChecked { get => _switch.IsChecked == true; set => _switch.IsChecked = value; }
}

/// <summary>Auswahl aus wenigen Möglichkeiten nebeneinander, genau eine ist aktiv.</summary>
internal sealed class Chips : UserControl
{
    private readonly RadioButton[] _items;
    private bool _sync;
    public event Action<int>? Picked;

    public Chips(string name, IReadOnlyList<string> texts, int columns, int selected = 0, string? look = null)
    {
        AutomationProperties.SetName(this, name);
        string group = Guid.NewGuid().ToString("N");
        _items = texts.Select((t, i) =>
        {
            var b = new RadioButton { Content = t, GroupName = group, Classes = { "chip" }, IsChecked = i == selected };
            if (look != null) b.Classes.Add(look);
            b.IsCheckedChanged += (_, _) => { if (b.IsChecked == true && !_sync) Picked?.Invoke(i); };
            return b;
        }).ToArray();
        Grid = Kit.Tiles(columns, _items);
        Content = Grid;
    }

    public UniformGrid Grid { get; }
    public IReadOnlyList<RadioButton> Items => _items;

    /// <summary>Auswahl setzen, ohne <see cref="Picked"/> auszulösen.</summary>
    public int Selected
    {
        get => Array.FindIndex(_items, b => b.IsChecked == true);
        set { _sync = true; try { for (int i = 0; i < _items.Length; i++) _items[i].IsChecked = i == value; } finally { _sync = false; } }
    }
}

/// <summary>Abschnitt mit Überschrift zum Einklappen; merkt sich den Zustand unter seinem Schlüssel.</summary>
internal sealed class Section : UserControl
{
    private readonly StrokeIcon _arrow = new() { Width = 16, Height = 16 };
    private readonly StackPanel _body;

    public Section(Settings settings, string area, string title, params Control[] content)
    {
        string key = area + "/" + title;
        _body = new StackPanel { Spacing = 14, Margin = new Thickness(0, 4, 0, 14) };
        _body.Children.AddRange(content);
        var text = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        Grid.SetColumn(text, 1);
        Header = new Button { Classes = { "section" }, Content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { _arrow, text } } };
        AutomationProperties.SetName(Header, title);
        Header.Click += (_, _) =>
        {
            IsOpen = !IsOpen;
            if (IsOpen) settings.Folded.Remove(key); else settings.Folded.Add(key);
        };
        Content = new StackPanel { Children = { Header, _body } };
        IsOpen = !settings.Folded.Contains(key);
    }

    public Button Header { get; }
    public void Open() { if (!IsOpen) Header.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); }
    public bool IsOpen { get => _body.IsVisible; private set { _body.IsVisible = value; _arrow.Kind = value ? "down" : "right"; } }
}

/// <summary>Schieberegler mit Zahlenfeld. Der Regler deckt den üblichen Bereich ab, im Feld geht alles bis <see cref="Maximum"/>.</summary>
public sealed class NumberSlider : UserControl
{
    private readonly TextBlock _label = new() { Classes = { "label" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly NumericUpDown _field = new()
    {
        Width = 72, MinHeight = 40, ShowButtonSpinner = false, TextAlignment = TextAlignment.Center, FontSize = 14, FormatString = "0", Increment = 1, ClipValueToMinMax = true, VerticalContentAlignment = VerticalAlignment.Center,
    };
    private readonly Slider _slider = new() { TickFrequency = 1, IsSnapToTickEnabled = true };
    private readonly int _min, _max;
    private readonly double _unit;
    private int _value;
    private bool _sync;

    /// <summary>Nur bei Änderungen durch den Benutzer oder über <see cref="Value"/>.</summary>
    public event Action<int>? ValueChanged;

    /// <param name="unit">Wert eines Schritts im Zahlenfeld, z. B. 0,05: Der Regler zählt ganze Schritte, das Feld zeigt den Wert.</param>
    public NumberSlider(string label, int min, int max, int value, int? sliderMax = null, double unit = 1)
    {
        _unit = unit;
        if (unit != 1) { _field.FormatString = "0.##"; _field.Increment = (decimal)unit; }
        _min = min; _max = max; _value = Math.Clamp(value, min, max);
        _label.Text = label;
        AutomationProperties.SetName(_field, label); AutomationProperties.SetName(_slider, label);
        // Die reine Zifferntastatur auf Android hat kein Minus
        TextInputOptions.SetContentType(_field, min < 0 || unit != 1 ? TextInputContentType.Number : TextInputContentType.Digits);
        _slider.Minimum = min; _slider.Maximum = Math.Min(sliderMax ?? max, max);
        _field.Minimum = (decimal)(min * unit); _field.Maximum = (decimal)(max * unit);
        Update();
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_field, 1);
        head.Children.AddRange([_label, _field]);
        Content = new StackPanel { Children = { head, _slider } };
        _slider.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty && !_sync) Set((int)Math.Round(_slider.Value)); };
        _field.ValueChanged += (_, e) => { if (!_sync && e.NewValue is { } v) Set((int)Math.Round((double)v / _unit)); };
        // Leeres Feld beim Verlassen wieder füllen
        _field.LostFocus += (_, _) => { if (_field.Value == null) Update(); };
    }

    public int Minimum => _min;
    public int Maximum => _max;
    public int Value { get => _value; set => Set(value); }

    /// <summary>Wert zeigen, ohne <see cref="ValueChanged"/> auszulösen (z. B. wenn die Kamera mit dem Finger bewegt wurde).</summary>
    public void Show(double value) { int v = Math.Clamp((int)Math.Round(value), _min, _max); if (v == _value) return; _value = v; Update(); }

    private void Set(int v)
    {
        v = Math.Clamp(v, _min, _max);
        if (v == _value) return;
        _value = v;
        Update();
        ValueChanged?.Invoke(v);
    }

    private void Update()
    {
        _sync = true;
        try { _slider.Value = Math.Min(_value, _slider.Maximum); _field.Value = (decimal)Math.Round(_value * _unit, 4); }
        finally { _sync = false; }
    }
}

/// <summary>Liniensymbol in der Textfarbe seiner Umgebung, gezeichnet auf 24 × 24.</summary>
/// <summary>Zeichen in der Ecke einer Kachel: dieses Bild ist nachgebessert. Dasselbe Symbol wie am Knopf „Nachbessern“.</summary>
internal sealed class RefinedMark : Border
{
    public RefinedMark(double size, double margin)
    {
        Width = Height = size; CornerRadius = new CornerRadius(size / 2); Margin = new Thickness(margin); HorizontalAlignment = HorizontalAlignment.Left; VerticalAlignment = VerticalAlignment.Top; IsHitTestVisible = false;
        Background = new SolidColorBrush(Color.FromRgb(0x3E, 0x6F, 0xF4)); BorderBrush = Brushes.White; BorderThickness = new Thickness(1.5);
        Child = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M12 3L14 10L21 12L14 14L12 21L10 14L3 12L10 10Z"), Fill = Brushes.White, Stretch = Stretch.Uniform, Margin = new Thickness(size * 0.14) };
        AutomationProperties.SetName(this, "Nachgebessert");
    }
}

public sealed class StrokeIcon : Control
{
    public static readonly StyledProperty<string> KindProperty = AvaloniaProperty.Register<StrokeIcon, string>(nameof(Kind), "");
    public string Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }

    private static readonly Dictionary<string, Geometry> Shapes = new Dictionary<string, string>
    {
        ["menu"] = "M4 6H20M4 12H20M4 18H20",
        ["undo"] = "M9 14L4 9L9 4M4 9H14.5A5.5 5.5 0 0 1 14.5 20H11",
        ["redo"] = "M15 14L20 9L15 4M20 9H9.5A5.5 5.5 0 0 0 9.5 20H13",
        ["down"] = "M5 9L12 16L19 9",
        ["up"] = "M5 15L12 8L19 15",
        ["right"] = "M9 5L16 12L9 19",
        ["refine"] = "M12 3L14 10L21 12L14 14L12 21L10 14L3 12L10 10Z",
        ["edit"] = "M4 20L5 15.5L16 4.5A2.1 2.1 0 0 1 19.5 8L8.5 19L4 20M14 6.5L17.5 10",
        ["search"] = "M4 10.5A6.5 6.5 0 1 0 17 10.5A6.5 6.5 0 1 0 4 10.5M15.3 15.3L20 20",
        ["gear"] = "M4 7H13M17 7H20M4 17H7M11 17H20M13 7A2 2 0 1 0 17 7A2 2 0 1 0 13 7M7 17A2 2 0 1 0 11 17A2 2 0 1 0 7 17",
        ["save"] = "M5 4H16L20 8V20H4V5A1 1 0 0 1 5 4ZM8 4V9H15V4M8 20V14H16V20",
        ["plus"] = "M12 5V19M5 12H19",
        ["clear"] = "M6 6L18 18M18 6L6 18",
        ["left"] = "M15 5L8 12L15 19",
    }.ToDictionary(k => k.Key, k => (Geometry)Geometry.Parse(k.Value));

    static StrokeIcon() => AffectsRender<StrokeIcon>(KindProperty, TextElement.ForegroundProperty);

    public StrokeIcon() { Width = Height = 22; IsHitTestVisible = false; }

    public override void Render(DrawingContext context)
    {
        if (!Shapes.TryGetValue(Kind, out var shape)) return;
        double s = Math.Min(Bounds.Width, Bounds.Height) / 24;
        var pen = new Pen(TextElement.GetForeground(this), 1.9, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(s, s))) context.DrawGeometry(null, pen, shape);
    }
}
