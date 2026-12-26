using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace PoseStudio.App;

/// <summary>Eintrag der Kachel-Auswahl; das Bild wird erst geholt, wenn die Auswahl offen ist.</summary>
internal sealed record Tile(string Name, string Category, object Value, Func<CancellationToken, Task<byte[]?>> Image) { public Func<Task>? Delete { get; init; } public string? Hint { get; init; } }

/// <summary>Auswahl aus Kacheln mit Suche und Kategorie (Posen-Vorlagen, Frisuren). Schließt den Dialog mit dem gewählten Wert.</summary>
internal sealed class TilePicker : DockPanel
{
    private const string All = "Alle";
    private readonly IHost _host;
    private readonly List<(Tile Tile, Button Button, Image Image)> _items = new();
    private readonly WrapPanel _tiles = new();
    private readonly TextBox _search = new() { PlaceholderText = "Suchen", MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _category = new();
    private readonly TextBlock _none = Kit.Text("Nichts gefunden.", "dim");
    private readonly CancellationTokenSource _stop = new();
    /// <summary>Mehrfachauswahl: gewählte Werte; Antippen schaltet um, statt zu schließen.</summary>
    private readonly ICollection<object>? _many;

    public TilePicker(IHost host, IEnumerable<Tile> tiles, double width, double height, object? selected = null, ICollection<object>? many = null)
    {
        _host = host;
        _many = many;
        foreach (var t in tiles) Add(t, width, height, many?.Contains(t.Value) ?? Equals(t.Value, selected));
        _category.ItemsSource = new[] { All }.Concat(_items.Select(i => i.Tile.Category).Distinct()).ToArray();
        _category.SelectedIndex = 0;
        AutomationProperties.SetName(_search, "Suchen"); AutomationProperties.SetName(_category, "Kategorie");
        _search.TextChanged += (_, _) => Filter(); _category.SelectionChanged += (_, _) => Filter();
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*"), Margin = new Thickness(0, 0, 0, 12), Children = { _search, _category } };
        Grid.SetColumn(_category, 2); SetDock(head, Dock.Top);
        _none.IsVisible = false;
        Children.AddRange([head, new ScrollViewer { Content = new StackPanel { Children = { _none, _tiles } } }]);
        AttachedToVisualTree += (_, _) => _ = LoadAsync(_stop.Token);
        DetachedFromVisualTree += (_, _) => _stop.Cancel();
    }

    public int Shown => _items.Count(i => i.Button.IsVisible);
    internal TextBox Search => _search;

    private void Add(Tile t, double w, double h, bool selected)
    {
        var img = new Image { Width = w, Height = h, Stretch = Stretch.UniformToFill };
        var body = new StackPanel { Width = w, Children = {
            new Border { CornerRadius = new CornerRadius(8, 8, 0, 0), ClipToBounds = true, Background = Brushes.Gainsboro, Child = img },
            new TextBlock { Text = t.Name, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 2, Height = 36, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 5, 4, 3) } } };
        var b = new Button { Content = body, Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 10), HorizontalAlignment = HorizontalAlignment.Left };
        void Mark(bool on) { b.BorderThickness = new Thickness(on ? 3 : 1); b[!Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(on ? "Acc" : "Edge"); }
        Mark(selected);
        ToolTip.SetTip(b, t.Hint ?? t.Name); AutomationProperties.SetName(b, t.Name);
        b.Click += (_, _) => { if (_many == null) _host.Close(t.Value); else if (_many.Remove(t.Value)) Mark(false); else { _many.Add(t.Value); Mark(true); } };
        if (t.Delete is { } delete)
        {
            var remove = Kit.Icon("clear", $"„{t.Name}“ löschen");
            remove.HorizontalAlignment = HorizontalAlignment.Right; remove.VerticalAlignment = VerticalAlignment.Top; remove.Margin = new Thickness(0, 4, 14, 0);
            var both = new Panel { Children = { b, remove } };
            remove.Click += (_, _) => _host.Run(async () =>
            {
                if (!await _host.ConfirmAsync("Vorlage löschen", $"„{t.Name}“ wird endgültig gelöscht.", "Löschen")) return;
                await delete(); _tiles.Children.Remove(both); _items.RemoveAll(i => i.Button == b);
            });
            b.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) both.IsVisible = b.IsVisible; };
            _tiles.Children.Add(both);
        }
        else _tiles.Children.Add(b);
        _items.Add((t, b, img));
    }

    private void Filter()
    {
        string cat = _category.SelectedItem as string ?? All, q = _search.Text?.Trim() ?? "";
        foreach (var (t, b, _) in _items) b.IsVisible = (cat == All || t.Category == cat) && (q.Length == 0 || t.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || t.Hint?.Contains(q, StringComparison.CurrentCultureIgnoreCase) == true);
        _none.IsVisible = Shown == 0;
    }

    /// <summary>Bilder nacheinander holen, sichtbare zuerst.</summary>
    private async Task LoadAsync(CancellationToken stop)
    {
        var open = _items.ToList();
        while (open.Count > 0 && !stop.IsCancellationRequested)
        {
            int i = Math.Max(0, open.FindIndex(o => o.Button.IsVisible));
            var (tile, _, image) = open[i]; open.RemoveAt(i);
            try
            {
                if (await tile.Image(stop) is not { } png || stop.IsCancellationRequested) continue;
                image.Source = await Task.Run(() => new Bitmap(new MemoryStream(png)), stop);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception) { }   // ohne Bild bleibt die Kachel wählbar
        }
    }
}
