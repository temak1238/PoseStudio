using System.Net.Http;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Charaktere und Künstler über AnimaDex suchen. Antippen übernimmt sofort, das Fenster bleibt offen.</summary>
internal sealed class DexFinder : DockPanel
{
    private static readonly HttpClient Web = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly SemaphoreSlim Load = new(6);
    private readonly SwarmHub _hub;
    private readonly Action<AnimaDexEntry, string> _take;
    private readonly TextBox _search = new() { PlaceholderText = "Name, Serie oder Merkmal suchen", MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _sort = new() { ItemsSource = AnimaDexClient.Sorts.Select(s => s.Label).ToArray(), SelectedIndex = 0 };
    private readonly List<(string Key, ComboBox Box, List<string> Values)> _facets = new();
    private readonly WrapPanel _filters = new(), _tiles = new();
    private readonly TextBlock _status = Kit.Text("", "dim");
    private readonly Button _more;
    private readonly DispatcherTimer _pause = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private AnimaDexClient? _client;
    private CancellationTokenSource? _run;
    private bool _artists, _filling;
    private int _page, _pages, _seed = Random.Shared.Next(1, int.MaxValue);

    public DexFinder(SwarmHub hub, bool artists, Action<AnimaDexEntry, string> take)
    {
        _hub = hub; _take = take; _artists = artists;
        var mode = new Chips("Suchen nach", ["Charaktere", "Künstler"], 2, artists ? 1 : 0); mode.Picked += i => { _artists = i == 1; _filters.IsVisible = !_artists; _ = SearchAsync(); };
        var address = Kit.Button("Adresse …", () => hub.Host.Run(AddressAsync)); Grid.SetColumn(address, 2);
        AutomationProperties.SetName(_search, "Suchen"); AutomationProperties.SetName(_sort, "Reihenfolge"); Grid.SetColumn(_sort, 2);
        foreach (var (key, label) in AnimaDexClient.CharacterFacets)
        {
            var c = new ComboBox { ItemsSource = new[] { label + ": alle" }, SelectedIndex = 0, Width = 200, Margin = new Thickness(0, 0, 8, 8) }; AutomationProperties.SetName(c, label);
            c.SelectionChanged += (_, _) => { if (!_filling) _ = SearchAsync(); }; _facets.Add((key, c, [""])); _filters.Children.Add(c);
        }
        _filters.IsVisible = !artists;
        _more = Kit.Button("Mehr zeigen", () => _ = PageAsync(_page + 1)); _more.HorizontalAlignment = HorizontalAlignment.Center; _more.IsVisible = false;
        var head = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 0, 10), Children = {
            new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { mode, address } }, new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,160"), Children = { _search, _sort } }, _filters,
            Kit.Switch("Aussehen des Charakters mit übernehmen", hub.S.AnimaDexWithTags, v => { hub.S.AnimaDexWithTags = v; hub.Touch(); }), _status } };
        SetDock(head, Dock.Top);
        Children.AddRange([head, new ScrollViewer { Content = new StackPanel { Spacing = 8, Children = { _tiles, _more } } }]);
        _pause.Tick += (_, _) => { _pause.Stop(); _ = SearchAsync(); };
        _search.TextChanged += (_, _) => { _pause.Stop(); _pause.Start(); };
        _sort.SelectionChanged += (_, _) => { _seed = Random.Shared.Next(1, int.MaxValue); _ = SearchAsync(); };
        AttachedToVisualTree += (_, _) => { if (_client == null) hub.Host.Run(() => hub.S.AnimaDexUrl == "" ? AddressAsync() : ConnectAsync()); };
        DetachedFromVisualTree += (_, _) => { _pause.Stop(); _run?.Cancel(); _client?.Dispose(); _client = null; };
    }

    internal string Status => _status.Text ?? "";
    internal IEnumerable<Button> Tiles => _tiles.Children.OfType<Button>();

    private async Task AddressAsync()
    {
        if (await _hub.Host.AskAsync("AnimaDex", "Adresse, z. B. 192.168.x.x (Port 5000 wird ergänzt)", _hub.S.AnimaDexUrl, "Verbinden") is not { } url) { if (_client == null) _status.Text = "Für die Suche fehlt die Adresse deiner AnimaDex-Instanz."; return; }
        _hub.S.AnimaDexUrl = AnimaDexClient.Normalize(url); _hub.Touch(); await ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        _client?.Dispose(); _client = null; _status.Text = "Verbinde …"; AnimaDexClient? c = null;
        try
        {
            c = new AnimaDexClient(_hub.S.AnimaDexUrl); await c.CountAsync(_artists); _filling = true;
            foreach (var (key, box, values) in _facets)
            {
                var got = await c.FacetValuesAsync(key); values.Clear(); values.Add(""); values.AddRange(got.Select(v => v.Value));
                box.ItemsSource = got.Select(v => $"{v.Label} ({v.Count:N0})").Prepend(AutomationProperties.GetName(box) + ": alle").ToArray(); box.SelectedIndex = 0;
            }
            _filling = false; _client = c;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException or UriFormatException or System.Text.Json.JsonException) { c?.Dispose(); _status.Text = "Keine Verbindung zu AnimaDex: " + (ex is OperationCanceledException ? "keine Antwort." : ex.Message); return; }
        finally { _filling = false; }
        await SearchAsync();
    }

    private Task SearchAsync() => PageAsync(1);

    private async Task PageAsync(int page)
    {
        if (_client is not { } c) return;
        _run?.Cancel(); var run = _run = new CancellationTokenSource();
        var filters = _artists ? new Dictionary<string, string>() : _facets.Where(f => f.Box.SelectedIndex > 0).ToDictionary(f => f.Key, f => f.Values[f.Box.SelectedIndex]);
        try
        {
            var r = await c.SearchAsync(_artists, _search.Text?.Trim() ?? "", filters, AnimaDexClient.Sorts[Math.Max(0, _sort.SelectedIndex)].Key, page, _seed, run.Token);
            if (run.IsCancellationRequested) return;
            if (page == 1) _tiles.Children.Clear();
            foreach (var e in r.Results) _tiles.Children.Add(TileFor(e));
            _page = r.Page; _pages = r.Pages; _more.IsVisible = _page < _pages;
            _status.Text = r.Total == 0 ? "Nichts gefunden." : $"{_tiles.Children.Count:N0} von {r.Total:N0}. Antippen übernimmt, das Fenster bleibt offen.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or System.Text.Json.JsonException) { if (!run.IsCancellationRequested) _status.Text = "Suche fehlgeschlagen: " + ex.Message; }
    }

    private Button TileFor(AnimaDexEntry e)
    {
        const double w = 150; var img = new Image { Width = w, Height = 200, Stretch = Stretch.Uniform };
        string sub = e.IsArtist ? e.Score is { } s ? $"Bewertung {s * 100:0} %" : $"{e.Count:N0} Bilder" : e.Sub;
        TextBlock Line(string t, bool dim) { var b = dim ? Kit.Text(t, "dim") : new TextBlock { Text = t, FontSize = 13 }; b.TextWrapping = TextWrapping.NoWrap; b.TextTrimming = TextTrimming.CharacterEllipsis; b.Margin = new Thickness(6, 0); return b; }
        var tile = new Button { Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 10), HorizontalAlignment = HorizontalAlignment.Left, ClipToBounds = true, Content = new StackPanel { Width = w, Spacing = 2, Children = { img, Line(e.Name, false), Line(sub, true), new Panel { Height = 4 } } } };
        AutomationProperties.SetName(tile, e.Name); ToolTip.SetTip(tile, e.PromptText(true));
        tile.Click += (_, _) => { string text = e.PromptText(!e.IsArtist && _hub.S.AnimaDexWithTags); _take(e, text); _status.Text = (e.IsArtist ? "Stil: " : "Charakter: ") + text; };
        _ = PictureAsync(img, e.ThumbUrl ?? e.ImageUrl);
        return tile;
    }

    private static async Task PictureAsync(Image into, string? url)
    {
        if (url == null) return;
        await Load.WaitAsync();
        try { var data = await Web.GetByteArrayAsync(url); into.Source = await Task.Run(() => Bitmap.DecodeToWidth(new MemoryStream(data), 300)); }
        catch (Exception) { }   // ohne Bild bleibt der Eintrag wählbar
        finally { Load.Release(); }
    }
}
