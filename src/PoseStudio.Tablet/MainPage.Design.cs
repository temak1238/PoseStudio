using Microsoft.Maui.Controls.Shapes;

namespace PoseStudio.Tablet;

/// <summary>Design (wie die Posier-App): Kopfleiste mit Serverstatus, Profil, Abbrechen und „Generieren“,
/// Ergebnisse als Hauptfläche, Bedienfeld mit Reitern Prompt / Modell / Vorlage / Feinschliff (+ Einstellungen),
/// im Querformat über einen Griff einklappbar.</summary>
public sealed partial class MainPage
{
    private static readonly string[] TabNames = { "Prompt", "Modell", "Vorlage", "Feinschliff" };
    private readonly VerticalStackLayout[] _tabPages = Enumerable.Range(0, 5).Select(_ => new VerticalStackLayout { Spacing = 2 }).ToArray();
    private readonly List<(Border Tile, Label Text)> _tabTiles = new(), _railTiles = new();
    private int _tab = Preferences.Get("reiter", 0);
    private bool _collapsed = Preferences.Get("eingeklappt", false);
    private readonly Ellipse _dot = new() { WidthRequest = 10, HeightRequest = 10, Fill = Ui.Muted, VerticalOptions = LayoutOptions.Center };
    private readonly Label _serverTitle = new() { Text = "SwarmUI", TextColor = Ui.Text, FontSize = 14, FontAttributes = FontAttributes.Bold };
    private readonly Label _serverUrl = new() { TextColor = Ui.Muted, FontSize = 12, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 };
    private Grid _panel = null!, _rail = null!, _bar = null!;
    private Border _handle = null!, _profileChip = null!;
    private Label _handleArrow = null!;
    private Grid _mainArea = null!;

    private static readonly HashSet<string> ClosedSections = new(Preferences.Get("zu", "").Split('|', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Einklappbarer Abschnitt (Zustand bleibt gemerkt).</summary>
    private static Border Section(string title, params View[] content)
    {
        var body = new VerticalStackLayout { Spacing = 10 };
        foreach (var v in content) body.Add(v);
        var head = new Label { FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Ui.Text, Padding = new Thickness(0, 12, 0, 6) };
        void Show() { bool open = !ClosedSections.Contains(title); head.Text = (open ? "▾  " : "▸  ") + title; body.IsVisible = open; }
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (!ClosedSections.Remove(title)) ClosedSections.Add(title);
            Preferences.Set("zu", string.Join('|', ClosedSections));
            Show();
        };
        head.GestureRecognizers.Add(tap);
        Show();
        var s = new VerticalStackLayout { Spacing = 0, Children = { head, body } };
        return new Border { Content = s, BackgroundColor = Colors.Transparent, StrokeThickness = 0, Padding = new Thickness(0, 0, 0, 10) };
    }

    /// <summary>Schalter-Zeile: Titel und Erklärung links, Schalter rechts.</summary>
    private static Grid SwitchRow(string title, string hint, Microsoft.Maui.Controls.Switch sw)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 12 };
        g.Add(new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = {
            new Label { Text = title, TextColor = Ui.Text, FontSize = 14 },
            new Label { Text = hint, TextColor = Ui.Muted, FontSize = 12 } } }, 0);
        sw.VerticalOptions = LayoutOptions.Center;
        g.Add(sw, 1);
        return g;
    }

    private static Border Chip(View content, Action tapped)
    {
        var b = new Border { Content = content, BackgroundColor = Ui.PanelLight, StrokeThickness = 0, Padding = new Thickness(12, 4), HeightRequest = 48,
            StrokeShape = new RoundRectangle { CornerRadius = 12 } };
        var tap = new TapGestureRecognizer(); tap.Tapped += (_, _) => tapped();
        b.GestureRecognizers.Add(tap);
        return b;
    }

    private (Border, Label) Tile(string text, int index, double height)
    {
        var l = new Label { Text = text, FontSize = 14, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center };
        var b = new Border { Content = l, StrokeThickness = 0, HeightRequest = height, StrokeShape = new RoundRectangle { CornerRadius = 12 } };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => { if (_collapsed) SetCollapsed(false); ShowTab(index); };
        b.GestureRecognizers.Add(tap);
        return (b, l);
    }

    /// <summary>Kopfleiste.</summary>
    private Grid BuildBar()
    {
        var server = Chip(new HorizontalStackLayout { Spacing = 10, Children = { _dot,
            new VerticalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center, Children = { _serverTitle, _serverUrl } } } },
            () => { if (_collapsed) SetCollapsed(false); ShowTab(4); });
        _profile.BackgroundColor = Colors.Transparent; _profile.TextColor = Ui.Text; _profile.FontSize = 14; _profile.MinimumWidthRequest = 150;
        _profileChip = Chip(new HorizontalStackLayout { Spacing = 8, Children = {
            new Label { Text = "Profil", TextColor = Ui.Muted, FontSize = 12, VerticalOptions = LayoutOptions.Center }, _profile } }, () => _profile.Focus());
        _profileChip.Padding = new Thickness(12, 0);
        var more = new Button { Text = "⋯", FontSize = 20, BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, WidthRequest = 52, HeightRequest = 48, Padding = 0 };
        more.Clicked += async (_, _) => await ShowMoreAsync();
        _generate.HeightRequest = 48; _cancel.HeightRequest = 48; _clearQueue.HeightRequest = 48;
        _generate.FontSize = 16; _generate.WidthRequest = 170; _generate.CornerRadius = 12;
        _cancel.FontSize = 14; _cancel.Padding = new Thickness(16, 0);
        var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(14, 8), BackgroundColor = Ui.Bar,
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) } };
        g.Add(server, 0); g.Add(_profileChip, 1); g.Add(_clearQueue, 3); g.Add(_cancel, 4); g.Add(_generate, 5); g.Add(more, 6);
        return g;
    }

    private async Task ShowMoreAsync()
    {
        const string settings = "Server, Profil, Ablage, Update …", reconnect = "Neu verbinden", update = "Nach Updates suchen";
        string? pick = await DisplayActionSheetAsync("Pose Studio Swarm " + AppInfo.VersionString, "Schließen", null, settings, reconnect, update);
        if (pick == settings) { if (_collapsed) SetCollapsed(false); ShowTab(4); }
        else if (pick == reconnect) await ConnectAsync();
        else if (pick == update) await CheckUpdatesAsync(true);
    }

    /// <summary>Serverstatus in der Kopfleiste: 0 = getrennt, 1 = verbinde, 2 = verbunden.</summary>
    private int _serverState;
    private void SetServerState(int state)
    {
        _serverState = state;
        _dot.Fill = state switch { 2 => Ui.Ok, 1 => Ui.Accent, _ => Ui.Bad };
        string st = state switch { 2 => "verbunden", 1 => "verbinde …", _ => "getrennt" };
        _serverTitle.Text = _landscape == false ? st : "SwarmUI · " + st;
        _serverUrl.Text = (S.Url ?? "").Replace("http://", "").Replace("https://", "").TrimEnd('/');
    }

    /// <summary>Bedienfeld: Reiter oben fest, Inhalt scrollt.</summary>
    private Grid BuildPanel()
    {
        var tabs = new Grid { ColumnSpacing = 6, Padding = new Thickness(12, 12, 12, 6) };
        for (int i = 0; i < TabNames.Length; i++)
        {
            tabs.ColumnDefinitions.Add(new(GridLength.Star));
            var t = Tile(TabNames[i], i, 44); _tabTiles.Add(t); tabs.Add(t.Item1, i);
        }
        var p = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, BackgroundColor = Ui.Panel };
        p.Add(tabs, 0, 0); p.Add(_settingsView, 0, 1);
        _rail = new Grid { BackgroundColor = Ui.Panel, Padding = new Thickness(6, 12), RowSpacing = 6, WidthRequest = 84, IsVisible = false };
        for (int i = 0; i < TabNames.Length; i++)
        {
            _rail.RowDefinitions.Add(new(GridLength.Auto));
            var t = Tile(TabNames[i], i, 56); t.Item2.FontSize = 12; _railTiles.Add(t); _rail.Add(t.Item1, 0, i);
        }
        _handleArrow = new Label { TextColor = Ui.TextSoft, FontSize = 16, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center };
        _handle = new Border { Content = _handleArrow, WidthRequest = 26, HeightRequest = 76, BackgroundColor = Ui.Panel, Stroke = Ui.Stroke, StrokeThickness = 1,
            HorizontalOptions = LayoutOptions.End, VerticalOptions = LayoutOptions.Center,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(12, 0, 12, 0) } };
        var tap = new TapGestureRecognizer(); tap.Tapped += (_, _) => SetCollapsed(!_collapsed);
        _handle.GestureRecognizers.Add(tap);
        return p;
    }

    private void ShowTab(int tab)
    {
        _tab = Math.Clamp(tab, 0, 4);
        Preferences.Set("reiter", _tab < 4 ? _tab : 0);
        for (int i = 0; i < _tabPages.Length; i++) _tabPages[i].IsVisible = i == _tab;
        foreach (var list in new[] { _tabTiles, _railTiles })
            for (int i = 0; i < list.Count; i++)
            {
                bool on = i == _tab;
                list[i].Tile.BackgroundColor = on ? Ui.AccentSoft : Colors.Transparent;
                list[i].Text.TextColor = on ? Ui.AccentText : Ui.Muted;
                list[i].Text.FontAttributes = on ? FontAttributes.Bold : FontAttributes.None;
            }
        if (_settingsView.Content is ScrollView sv) _ = sv.ScrollToAsync(0, 0, false);
    }

    private void SetCollapsed(bool c)
    {
        _collapsed = c;
        Preferences.Set("eingeklappt", c);
        _landscape = null;   // Aufbau neu
        OnSizeAllocated(Width, Height);
    }
}
