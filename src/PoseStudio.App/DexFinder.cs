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
    private readonly WrapPanel _chosen = new();
    private readonly Action<bool> _remove;
    private readonly ScrollViewer _scroll;
    private readonly List<Picture> _pictures = new();
    private readonly Button _again;
    private readonly DispatcherTimer _pause = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private AnimaDexClient? _client;
    private CancellationTokenSource? _run;
    private bool _artists, _filling, _loading, _failed, _looking;
    private int _page, _pages, _seed = Random.Shared.Next(1, int.MaxValue);

    public DexFinder(SwarmHub hub, bool artists, Action<AnimaDexEntry, string> take, Action<bool> remove)
    {
        _hub = hub; _take = take; _remove = remove; _artists = artists;
        var mode = new Chips("Suchen nach", ["Charaktere", "Künstler"], 2, artists ? 1 : 0); mode.Picked += i => { _artists = i == 1; _filters.IsVisible = !_artists; _ = SearchAsync(); };
        var address = Kit.Button("Adresse …", () => hub.Host.Run(AddressAsync)); Grid.SetColumn(address, 2);
        AutomationProperties.SetName(_search, "Suchen"); AutomationProperties.SetName(_sort, "Reihenfolge"); Grid.SetColumn(_sort, 2);
        foreach (var (key, label) in AnimaDexClient.CharacterFacets)
        {
            var c = new ComboBox { ItemsSource = new[] { label + ": alle" }, SelectedIndex = 0, Width = 200, Margin = new Thickness(0, 0, 8, 8) }; AutomationProperties.SetName(c, label);
            c.SelectionChanged += (_, _) => { if (!_filling) _ = SearchAsync(); }; _facets.Add((key, c, [""])); _filters.Children.Add(c);
        }
        _filters.IsVisible = !artists;
        _again = Kit.Button("Erneut versuchen", () => _ = PageAsync(_page + 1)); _again.HorizontalAlignment = HorizontalAlignment.Center; _again.IsVisible = false;
        _scroll = new ScrollViewer { Content = new StackPanel { Spacing = 8, Children = { _tiles, _again } } }; _scroll.ScrollChanged += (_, _) => LookLater();
        var head = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 0, 10), Children = {
            new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { mode, address } }, new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,160"), Children = { _search, _sort } }, _filters,
            Kit.Switch("Aussehen des Charakters mit übernehmen", hub.S.AnimaDexWithTags, v => { hub.S.AnimaDexWithTags = v; hub.Touch(); }), _chosen, _status } };
        SetDock(head, Dock.Top);
        Children.AddRange([head, _scroll]); ShowChosen();
        _pause.Tick += (_, _) => { _pause.Stop(); _ = SearchAsync(); };
        _search.TextChanged += (_, _) => { _pause.Stop(); _pause.Start(); };
        _sort.SelectionChanged += (_, _) => { _seed = Random.Shared.Next(1, int.MaxValue); _ = SearchAsync(); };
        AttachedToVisualTree += (_, _) => { if (_client == null) hub.Host.Run(() => hub.S.AnimaDexUrl == "" ? AddressAsync() : ConnectAsync()); };
        DetachedFromVisualTree += (_, _) => { _pause.Stop(); _run?.Cancel(); _client?.Dispose(); _client = null; };
    }

    /// <summary>Was gerade eingetragen ist, mit ✕ zum Entfernen.</summary>
    private void ShowChosen()
    {
        _chosen.Children.Clear();
        void Add(string kind, string text, bool artist)
        {
            if (text.Trim() == "") return;
            var label = new TextBlock { Text = $"{kind}: {text}", MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var b = new Button { Margin = new Thickness(0, 0, 8, 0), Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { label, new StrokeIcon { Kind = "clear", Width = 16, Height = 16 } } } };
            AutomationProperties.SetName(b, kind + " entfernen"); ToolTip.SetTip(b, $"{kind} entfernen: {text}");
            b.Click += (_, _) => { _remove(artist); ShowChosen(); }; _chosen.Children.Add(b);
        }
        Add("Charakter", _hub.S.Character, false); Add("Künstler", _hub.S.Style, true); _chosen.IsVisible = _chosen.Children.Count > 0;
    }

    /// <summary>Nach dem Anordnen schauen, was zu sehen ist: Bilder holen und am Ende die nächste Seite laden.</summary>
    private void LookLater() { if (_looking) return; _looking = true; Dispatcher.UIThread.Post(() => { _looking = false; Look(); }, DispatcherPriority.Background); }

    private void Look()
    {
        double height = _scroll.Viewport.Height, top = _scroll.Offset.Y; if (_client == null || height <= 0) return;
        foreach (var p in _pictures) p.Near(p.Tile.Bounds.Bottom > top - 2 * height && p.Tile.Bounds.Top < top + 3 * height);   // weit entfernte Bilder geben ihren Speicher frei
        if (!_loading && !_failed && _page < _pages && top + 2 * height > _scroll.Extent.Height) _ = PageAsync(_page + 1);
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
        _run?.Cancel(); var run = _run = new CancellationTokenSource(); _loading = true; _failed = false; _again.IsVisible = false;
        var filters = _artists ? new Dictionary<string, string>() : _facets.Where(f => f.Box.SelectedIndex > 0).ToDictionary(f => f.Key, f => f.Values[f.Box.SelectedIndex]);
        try
        {
            var r = await c.SearchAsync(_artists, _search.Text?.Trim() ?? "", filters, AnimaDexClient.Sorts[Math.Max(0, _sort.SelectedIndex)].Key, page, _seed, run.Token);
            if (run.IsCancellationRequested) return;
            if (page == 1) { foreach (var p in _pictures) p.Near(false); _pictures.Clear(); _tiles.Children.Clear(); _scroll.Offset = default; }
            foreach (var e in r.Results) _tiles.Children.Add(TileFor(e));
            _page = page; _pages = r.Pages;
            _status.Text = r.Total == 0 ? "Nichts gefunden." : $"{_tiles.Children.Count:N0} von {r.Total:N0}. Antippen übernimmt, das Fenster bleibt offen.";
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or InvalidDataException or System.Text.Json.JsonException)
        {
            if (run.IsCancellationRequested) return;
            _page = page - 1; _failed = true; _again.IsVisible = true; _status.Text = "Suche fehlgeschlagen: " + (ex is OperationCanceledException ? "keine Antwort." : ex.Message);
        }
        finally { if (_run == run) { _loading = false; LookLater(); } }
    }

    private Button TileFor(AnimaDexEntry e)
    {
        const double w = 150; var img = new Image { Width = w, Height = 200, Stretch = Stretch.Uniform };
        string sub = e.IsArtist ? e.Score is { } s ? $"Bewertung {s * 100:0} %" : $"{e.Count:N0} Bilder" : e.Sub;
        TextBlock Line(string t, bool dim) { var b = dim ? Kit.Text(t, "dim") : new TextBlock { Text = t, FontSize = 13 }; b.TextWrapping = TextWrapping.NoWrap; b.TextTrimming = TextTrimming.CharacterEllipsis; b.Margin = new Thickness(6, 0); return b; }
        var tile = new Button { Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 10), HorizontalAlignment = HorizontalAlignment.Left, ClipToBounds = true, Content = new StackPanel { Width = w, Spacing = 2, Children = { img, Line(e.Name, false), Line(sub, true), new Panel { Height = 4 } } } };
        AutomationProperties.SetName(tile, e.Name); ToolTip.SetTip(tile, e.PromptText(true));
        tile.Click += (_, _) => { string text = e.PromptText(!e.IsArtist && _hub.S.AnimaDexWithTags); _take(e, text); ShowChosen(); };
        _pictures.Add(new Picture(tile, img, e.ThumbUrl ?? e.ImageUrl));
        return tile;
    }

    /// <summary>Vorschaubild einer Kachel. Es ist nur geladen, solange die Kachel in der Nähe des sichtbaren Bereichs liegt.</summary>
    private sealed class Picture(Button tile, Image into, string? url)
    {
        private int _ticket;
        private bool _near;
        public Button Tile => tile;

        public void Near(bool on)
        {
            if (on == _near) return;
            _near = on; int ticket = ++_ticket;
            if (on) _ = LoadAsync(ticket); else { var old = into.Source as Bitmap; into.Source = null; old?.Dispose(); }
        }

        private async Task LoadAsync(int ticket)
        {
            if (url == null) return;
            await Load.WaitAsync();
            try
            {
                if (ticket != _ticket) return;
                var data = await Web.GetByteArrayAsync(url); var bmp = await Task.Run(() => Bitmap.DecodeToWidth(new MemoryStream(data), 300));
                if (ticket == _ticket) into.Source = bmp; else bmp.Dispose();
            }
            catch (Exception) { }   // ohne Bild bleibt der Eintrag wählbar
            finally { Load.Release(); }
        }
    }
}
