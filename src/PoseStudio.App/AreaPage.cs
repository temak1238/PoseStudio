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
    private readonly WrapPanel[] _pages;
    private readonly int _wideColumns, _narrowColumns;

    public TabPanel(string name, int narrowColumns, string selected, Action<string> picked, params (string Name, Control[] Sections)[] tabs)
    {
        _narrowColumns = narrowColumns; _wideColumns = tabs.Length; _names = tabs.Select(t => t.Name).ToArray();
        int start = Math.Max(0, Array.FindIndex(tabs, t => t.Name == selected));
        Tabs = new Chips(name, tabs.Select(t => t.Name).ToArray(), narrowColumns, start) { Margin = new Thickness(14, 14, 14, 10) };
        _pages = tabs.Select((t, i) => { var p = new WrapPanel { IsVisible = i == start, Margin = new Thickness(18, 0, 10, 12) }; p.Children.AddRange(t.Sections); return p; }).ToArray();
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
            p.ItemWidth = Math.Max(80, Math.Floor(inner / columns));
            foreach (var c in p.Children) c.Margin = new Thickness(0, 0, columns > 1 ? 18 : 8, 0);
        }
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
