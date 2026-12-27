using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace PoseStudio.App;

using Color = PoseStudio.Geometry.Color;

/// <summary>Was die Bereiche vom Rahmen brauchen: Dialoge, Hinweise und Dateizugriff.</summary>
internal interface IHost
{
    /// <summary>Dialog zeigen und auf die Antwort warten: Wert des gedrückten Knopfs bzw. von <see cref="Close"/>, null = abgebrochen.</summary>
    /// <param name="large">Füllt den Bildschirm fast aus (Auswahl mit Kacheln).</param>
    Task<object?> ShowAsync(string title, Control body, bool large = false, params (string Text, object? Result)[] buttons);
    /// <summary>Obersten Dialog schließen.</summary>
    void Close(object? result);
    void Say(string text, double seconds = 5);
    /// <summary>Über die ganze Fläche zeigen, bis <see cref="Close"/> aufgerufen wird.</summary>
    Task<object?> ShowFullAsync(Control body);
    IStorageProvider? Storage { get; }
}

internal static class HostExtensions
{
    public static Task MessageAsync(this IHost h, string title, string text) =>
        h.ShowAsync(title, new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 21 }, false, ("Schließen", true));

    public static async Task<bool> ConfirmAsync(this IHost h, string title, string text, string yes) =>
        await h.ShowAsync(title, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 21 }, false, ("Abbrechen", null), (yes, true)) is true;

    public static async Task<string?> AskAsync(this IHost h, string title, string label, string value, string ok)
    {
        var box = new TextBox { Text = value, MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; h.Close(true); } };
        box.AttachedToVisualTree += (_, _) => { box.Focus(); box.SelectAll(); };
        return await h.ShowAsync(title, Kit.Labeled(label, box), false, ("Abbrechen", null), (ok, true)) is true && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }

    public static async Task<Color?> PickColorAsync(this IHost h, string title, Color start, IReadOnlyList<string> presets)
    {
        var p = new ColorPanel(start, presets);
        return await h.ShowAsync(title, p, false, ("Abbrechen", null), ("Übernehmen", true)) is true ? p.Value : null;
    }

    /// <summary>Datei wählen und lesen; null = abgebrochen.</summary>
    public static async Task<(byte[] Data, string Name)?> PickFileAsync(this IHost h, string title, params FilePickerFileType[] types)
    {
        if (h.Storage is not { CanOpen: true } s) return null;
        var f = await s.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = types });
        return f.Count == 0 ? null : (await Folders.ReadAsync(f[0]), f[0].Name);
    }

    /// <summary>Ablauf eines Knopfs: Fehler werden gezeigt statt die App zu beenden.</summary>
    public static async void Run(this IHost h, Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { await h.MessageAsync("Das hat nicht geklappt", ex.Message); }
    }
}

/// <summary>Farbauswahl: fertige Farben antippen, auf der Farbfläche aussuchen oder einen Farbcode eingeben.</summary>
internal sealed class ColorPanel : UserControl
{
    private readonly ColorField _field = new();
    private readonly Border _show = new() { Height = 44, CornerRadius = new CornerRadius(10) };
    private readonly TextBox _hex = new() { Width = 120, MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
    private bool _sync;

    public Color Value { get; private set; }

    public ColorPanel(Color start, IReadOnlyList<string> presets)
    {
        var swatches = new WrapPanel();
        foreach (var hex in presets)
        {
            var b = new Button { Background = Brush.Parse(hex), Classes = { "swatch" }, Margin = new Thickness(0, 0, 8, 8) };
            AutomationProperties.SetName(b, hex);
            b.Click += (_, _) => Set(Color.Parse(hex, Value), true);
            swatches.Children.Add(b);
        }
        AutomationProperties.SetName(_hex, "Farbcode");
        _field.Changed += () => Set(FromHsv(_field.Hue, _field.Saturation, _field.Brightness), false);
        _hex.TextChanged += (_, _) => { if (!_sync && _hex.Text?.Trim().TrimStart('#') is { Length: 6 } t && t.All(char.IsAsciiHexDigit) && Color.Parse("#" + t, Value) is var c && Scene.Hex(c) != Scene.Hex(Value)) Set(c, true, false); }; // kommt verzögert: eigene Eingaben der Farbfläche nicht zurückspielen
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,Auto"), Children = { _show, _hex } }; Grid.SetColumn(_hex, 2);
        Content = new StackPanel { Spacing = 10, Children = { swatches, _field, row } };
        Set(start, true);
    }

    private void Set(Color c, bool field, bool text = true)
    {
        Value = c; _sync = true;
        try
        {
            if (field) { var (h, s, v) = ToHsv(c); _field.Show(s > 0 ? h : _field.Hue, s, v); }
            if (text) _hex.Text = Scene.Hex(c);
            _show.Background = new SolidColorBrush(Avalonia.Media.Color.FromRgb(c.R, c.G, c.B));
        }
        finally { _sync = false; }
    }

    internal static Color FromHsv(double h, double s, double v)
    {
        double F(double n) { double k = (n + h / 60) % 6; return v - v * s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1)); }
        byte B(double x) => (byte)Math.Round(Math.Clamp(x, 0, 1) * 255);
        return Color.FromRgb(B(F(5)), B(F(3)), B(F(1)));
    }

    internal static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        double h = d == 0 ? 0 : max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return ((h * 60 + 360) % 360, max == 0 ? 0 : d / max, max);
    }
}

/// <summary>Verbindet Bedienelemente mit der Szene: lesen beim Nachführen, schreiben nur bei Eingaben des Benutzers.</summary>
internal sealed class Binder(IHost host, Scene? scene)
{
    private readonly List<Action> _refresh = new();
    private bool _sync;

    public void Refresh() { _sync = true; try { foreach (var r in _refresh) r(); } finally { _sync = false; } }
    public void OnRefresh(Action a) => _refresh.Add(a);

    /// <param name="late">Erst nach einer kurzen Pause anwenden – für Änderungen, bei denen die Figur neu aufgebaut wird.</param>
    public NumberSlider Slider(string label, double min, double max, Func<double> get, Action<double> set, double? sliderMax = null, bool late = false, double unit = 1)
    {
        int Steps(double v) => (int)Math.Round(v / unit);
        var n = new NumberSlider(label, Steps(min), Steps(max), Steps(get()), sliderMax is { } m ? Steps(m) : null, unit);
        var pause = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(late ? 140 : 250) };
        pause.Tick += (_, _) => { pause.Stop(); if (late) set(Math.Round(n.Value * unit, 4)); else scene?.Interact(false); };
        n.ValueChanged += v => { if (_sync) return; pause.Stop(); pause.Start(); if (!late) { scene?.Interact(true); set(Math.Round(v * unit, 4)); } };
        // Während der Pause steht im Regler schon der neue Wert, den darf das Nachführen nicht zurückdrehen
        _refresh.Add(() => { if (!(late && pause.IsEnabled)) n.Show(get() / unit); });
        return n;
    }

    public SwitchRow Switch(string label, Func<bool> get, Action<bool> set)
    {
        var s = Kit.Switch(label, get(), v => { if (!_sync) set(v); });
        _refresh.Add(() => s.IsChecked = get());
        return s;
    }

    public ComboBox Combo(string label, IEnumerable<string> names, Func<int> get, Action<int> set)
    {
        var c = new ComboBox { ItemsSource = names.ToArray(), SelectedIndex = get() };
        AutomationProperties.SetName(c, label);
        c.SelectionChanged += (_, _) => { if (!_sync && c.SelectedIndex >= 0) set(c.SelectedIndex); };
        _refresh.Add(() => c.SelectedIndex = get());
        return c;
    }

    public Chips Chips(string label, IReadOnlyList<string> names, int columns, Func<int> get, Action<int> set)
    {
        var c = new Chips(label, names, columns, get());
        c.Picked += i => { if (!_sync) set(i); };
        _refresh.Add(() => c.Selected = get());
        return c;
    }

    /// <summary>Textfeld; lines > 1 = mehrzeilig.</summary>
    public TextBox Text(string label, Func<string> get, Action<string> set, int lines = 1, string? hint = null)
    {
        var t = new TextBox { Text = get(), PlaceholderText = hint, MinHeight = 44, AcceptsReturn = lines > 1, TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalContentAlignment = lines > 1 ? VerticalAlignment.Top : VerticalAlignment.Center };
        if (lines > 1) { t.MinHeight = 24 + lines * 20; t.MaxHeight = 320; }
        AutomationProperties.SetName(t, label);
        t.TextChanged += (_, _) => { if (!_sync) set(t.Text ?? ""); };
        // Beim Tippen nichts unter dem Cursor austauschen
        _refresh.Add(() => { if (!t.IsFocused && t.Text != get()) t.Text = get(); });
        return t;
    }

    /// <summary>Auswahl aus einer Liste, die sich mit der Verbindung ändert. Der gespeicherte Wert bleibt auch ohne Verbindung wählbar.</summary>
    public ComboBox Pick(string label, Func<IEnumerable<string>> items, Func<string> get, Action<string> set, string empty)
    {
        var c = new ComboBox(); AutomationProperties.SetName(c, label); string[] ids = [];
        void Fill()
        {
            var now = new[] { "" }.Concat(items()).Append(get()).Where((x, i) => i == 0 || x != "").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (!now.SequenceEqual(ids)) { ids = now; c.ItemsSource = ids.Select(x => x == "" ? empty : x).ToArray(); }
            c.SelectedIndex = Math.Max(0, Array.FindIndex(ids, x => x.Equals(get(), StringComparison.OrdinalIgnoreCase)));
        }
        Fill();
        c.SelectionChanged += (_, _) => { if (!_sync && c.SelectedIndex >= 0 && c.SelectedIndex < ids.Length) set(ids[c.SelectedIndex]); };
        _refresh.Add(Fill);
        return c;
    }

    /// <summary>Farbfeld mit Beschriftung; Antippen öffnet die Farbauswahl.</summary>
    public Control Color(string label, Func<Color> get, Action<Color> set, params string[] presets)
    {
        var b = new Button { Classes = { "swatch" } };
        AutomationProperties.SetName(b, label);
        void Paint() { var c = get(); b.Background = new SolidColorBrush(Avalonia.Media.Color.FromRgb(c.R, c.G, c.B)); }
        Paint(); _refresh.Add(Paint);
        b.Click += (_, _) => host.Run(async () => { if (await host.PickColorAsync(label, get(), presets) is { } c) { set(c); Paint(); } });
        var t = Kit.Text(label); t.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(b, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { t, b } };
    }

    /// <summary>Element nur zeigen, solange die Bedingung gilt.</summary>
    public T When<T>(T c, Func<bool> visible) where T : Control { c.IsVisible = visible(); _refresh.Add(() => c.IsVisible = visible()); return c; }
}
