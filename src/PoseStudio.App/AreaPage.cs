using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace PoseStudio.App;

/// <summary>Ein Bereich der App: links bzw. oben der Inhalt, daneben das Bedienfeld.</summary>
internal abstract class AreaPage
{
    public abstract Control Main { get; }
    public abstract Control Side { get; }

    /// <param name="width">Breite des Bedienfelds in Maßen vor dem Skalieren.</param>
    public virtual void Arrange(bool portrait, double width) { }

    /// <summary>Platzhalter für Teile, die in einer späteren Stufe kommen.</summary>
    protected static Control Later(string title, string text) => new StackPanel
    {
        Spacing = 8, MaxWidth = 460, Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Center, Children = { Kit.Text(title, "title"), Kit.Text(text, "dim") },
    };
}

/// <summary>Bedienfeld mit Reitern. Die Abschnitte stehen quer untereinander, hochkant bei genug Platz in zwei Spalten.</summary>
internal sealed class TabPanel : DockPanel
{
    private readonly ColumnPanel[] _pages;
    private readonly int _wideColumns, _narrowColumns;

    public TabPanel(string name, int narrowColumns, string selected, Action<string> picked, params (string Name, Control[] Sections)[] tabs)
    {
        _narrowColumns = narrowColumns; _wideColumns = tabs.Length; _names = tabs.Select(t => t.Name).ToArray();
        int start = Math.Max(0, Array.FindIndex(tabs, t => t.Name == selected));
        Tabs = new Chips(name, tabs.Select(t => t.Name).ToArray(), narrowColumns, start) { Margin = new Thickness(14, 14, 14, 10) };
        _pages = tabs.Select((t, i) => { var p = new ColumnPanel { IsVisible = i == start, Margin = new Thickness(18, 0, 10, 12) }; p.Children.AddRange(t.Sections); return p; }).ToArray();
        var all = new Panel(); all.Children.AddRange(_pages);
        var scroll = new ScrollViewer { Content = all };
        SetDock(Tabs, Dock.Top);
        Children.AddRange([Tabs, scroll]);
        Tabs.Picked += i => { for (int k = 0; k < _pages.Length; k++) _pages[k].IsVisible = k == i; scroll.Offset = default; picked(tabs[i].Name); };
    }

    public Chips Tabs { get; }
    /// <summary>Reiter von außen wählen.</summary>
    public void Select(string name) { int i = Array.IndexOf(_names, name); if (i >= 0) Tabs.Items[i].IsChecked = true; }
    private readonly string[] _names;

    public void Arrange(double width)
    {
        Tabs.Grid.Columns = width >= 110 * _wideColumns ? _wideColumns : _narrowColumns;
        double inner = width - 29;   // Ränder und Trennlinie
        int columns = inner >= 620 ? 2 : 1;
        foreach (var p in _pages)
        {
            p.Columns = columns;
            foreach (var c in p.Children) c.Margin = new Thickness(0, 0, columns > 1 ? 18 : 8, 0);
        }
    }
}

/// <summary>Abschnitte in gleich breiten Spalten: Der nächste kommt immer in die kürzere, so bleibt keine Fläche leer. Beim Auf- und Zuklappen
/// behält jeder Abschnitt seine Spalte; neu verteilt wird erst, wenn sich Breite oder Auswahl der Abschnitte ändern oder der Reiter geöffnet wird.</summary>
internal sealed class ColumnPanel : Panel
{
    private readonly Dictionary<Control, int> _column = new();
    private int _columns = 1;
    public int Columns { get => _columns; set { if (_columns == value) return; _columns = value; Again(); } }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e) { base.OnPropertyChanged(e); if (e.Property == IsVisibleProperty) Again(); }
    private void Again() { _column.Clear(); InvalidateMeasure(); }

    protected override Size MeasureOverride(Size available)
    {
        double w = available.Width / _columns; var shown = Children.Where(c => c.IsVisible).ToList();
        foreach (var c in Children) c.Measure(new Size(w, double.PositiveInfinity));
        if (shown.Count != _column.Count || shown.Any(c => !_column.ContainsKey(c)))
        {
            _column.Clear(); var fill = new double[_columns];
            foreach (var c in shown) { int k = Array.IndexOf(fill, fill.Min()); _column[c] = k; fill[k] += c.DesiredSize.Height; }
        }
        return new Size(available.Width, Enumerable.Range(0, _columns).Max(k => shown.Where(c => _column[c] == k).Sum(c => c.DesiredSize.Height)));
    }

    protected override Size ArrangeOverride(Size size)
    {
        double w = size.Width / _columns; var y = new double[_columns];
        foreach (var c in Children.Where(c => c.IsVisible)) { int k = _column.GetValueOrDefault(c); c.Arrange(new Rect(k * w, y[k], w, c.DesiredSize.Height)); y[k] += c.DesiredSize.Height; }
        return size;
    }
}

/// <summary>Teil des Bedienfelds, der neu aufgebaut wird, wenn sich seine Möglichkeiten ändern (anderer Figurenstil, anderes Körperteil, neue Verbindung …).</summary>
internal sealed class Group(Func<Binder> make, Action<Group> fill)
{
    public StackPanel Panel { get; } = new() { Spacing = 14 };
    public Binder Bind { get; private set; } = null!;
    public void Rebuild() { Panel.Children.Clear(); Bind = make(); fill(this); }
    public void Add(params Control[] c) => Panel.Children.AddRange(c);
}
