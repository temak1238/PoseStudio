using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Bereich „Ergebnisse“: Kacheln, daneben das gewählte Bild mit seinen Aktionen und Angaben.</summary>
internal sealed class ResultsPage : AreaPage
{
    private const int Step = 60;
    private readonly SwarmHub _hub;
    private readonly IHost _host;
    private readonly GalleryPanel _tiles = new();
    private readonly TextBlock _empty = Kit.Text("", "dim"), _count = Kit.Text("", "dim");
    private readonly ScrollViewer _scroll;
    private readonly Dictionary<ResultItem, Action<bool>> _near = new();
    private bool _looking;
    private readonly StackPanel _info = new() { Spacing = 14, Margin = new Thickness(18) };
    private readonly Dictionary<ResultItem, Button> _buttons = new();
    private readonly LayoutTransformControl _bar;
    private int _filter, _limit = Step;
    private bool _pending;
    private readonly StackPanel _tools = new() { Orientation = Orientation.Horizontal, Spacing = 6 };

    /// <summary>Schmale Fenster: die Knöpfe rechts bekommen eine eigene Zeile.</summary>
    public void SetNarrow(bool on) { Grid.SetRow(_tools, on ? 1 : 0); Grid.SetColumn(_tools, on ? 0 : 2); Grid.SetColumnSpan(_tools, on ? 3 : 1); _tools.Margin = new Thickness(0, on ? 8 : 0, 0, 0); }

    public ResultsPage(SwarmHub hub)
    {
        _hub = hub; _host = hub.Host;
        var filter = new Chips("Zeigen", ["Alle", "Mit Stern", "Videos"], 3); filter.Picked += i => { _filter = i; _limit = Step; _scroll!.Offset = default; Fill(); };
        var edit = Kit.Button("Bild bearbeiten …", () => _host.Run(async () => { if (await _host.PickFileAsync("Bild bearbeiten", FilePickerFileTypes.ImageAll) is { } f) await _hub.EditFileAsync(f.Data); })); var clean = Kit.Button("Aufräumen …", () => _host.Run(CleanAsync)); _tools.Children.AddRange([edit, clean]); Grid.SetColumn(_tools, 2); _count.VerticalAlignment = VerticalAlignment.Center; _count.Margin = new Thickness(12, 0); Grid.SetColumn(_count, 1);
        _bar = new LayoutTransformControl { Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnSpacing = 6, Margin = new Thickness(14, 12, 14, 10), Children = { filter, _count, _tools } } };
        _empty.HorizontalAlignment = HorizontalAlignment.Center; _empty.Margin = new Thickness(20, 60);
        DockPanel.SetDock(_bar, Dock.Top);
        _scroll = new ScrollViewer { Content = new StackPanel { Children = { _empty, new Border { Padding = new Thickness(14, 0, 14, 16), Child = _tiles } } } }; _scroll.ScrollChanged += (_, _) => LookLater();
        var main = new DockPanel { Children = { _bar, _scroll } };
        main[!Panel.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Ground");
        Main = main; var copy = new Section(hub.All, "Ergebnis", "Ablage", Storage());
        copy.Margin = new Thickness(18, 0, 18, 18); Side = new ScrollViewer { Content = new StackPanel { Children = { _info, copy } } };
        _hub.Results.Changed += Later; _hub.Results.Finished += _ => Later();
        Select(_hub.Results.Done.FirstOrDefault());
    }

    /// <summary>Wo die Ergebnisse liegen und was von anderen Geräten dazukommt.</summary>
    private Control[] Storage()
    {
        bool tablet = Device.OpenTree != null || _hub.SharedForTest != null; var state = Kit.Text("", "dim"); var all = new List<Control>();
        void Show() => state.Text = _hub.Origin() + (_hub.SyncError != "" ? "\n\nDer letzte Abgleich ging nicht: " + _hub.SyncError : "");
        _hub.Synced += Show; _hub.Results.Changed += Show; Show();
        if (tablet) all.Add(Kit.Switch("Ergebnisse im gemeinsamen Ordner ablegen", _hub.All.CopyResults, v => { _hub.All.CopyResults = v; _hub.Touch(); _host.Run(async () => { if (v && _hub.NeedsFolder) await _hub.ChooseSharedAsync(); else await _hub.SyncAsync(); }); }));
        all.Add(Kit.Text(tablet ? "PC und Tablet zeigen dieselbe Liste, wenn sie denselben synchronisierten Ordner benutzen. Auf dem Gerät selbst bleiben nur die zuletzt angesehenen Bilder."
            : "PC und Tablet zeigen dieselbe Liste, wenn der Zielordner synchronisiert wird. Jedes Gerät schreibt in seinen eigenen Unterordner. Hier: " + _hub.Results.Folder, "dim"));
        all.Add(state);
        all.Add(Kit.Button("Jetzt abgleichen", () => _host.Run(async () => { _host.Say("Ordner werden abgeglichen …", 60); await _hub.SyncAsync(); _host.Say(_hub.SyncError != "" ? _hub.SyncError : "Abgeglichen."); })));
        if (tablet) all.Add(Kit.Button("Gemeinsamen Ordner wählen …", () => _host.Run(_hub.ChooseSharedAsync)));
        all.Add(Kit.Button(tablet ? "Ordner des PCs wählen …" : "Ordner des Tablets wählen …", () => _host.Run(_hub.ChooseOtherAsync)));
        return all.ToArray();
    }

    public override Control Main { get; }
    public override Control Side { get; }
    public LayoutTransformControl[] Floating => [_bar];
    public ResultItem? Selected { get; private set; }
    /// <summary>Zum Bereich Generieren wechseln, danach dort weiterarbeiten.</summary>
    public Action<Action<GeneratePage>>? ToGenerate { get; set; }
    internal int Shown => _buttons.Count;

    private bool _visible;
    public void SetVisible(bool on) { _visible = on; if (on) Fill(); }
    private void Later() { if (_pending || !_visible) return; _pending = true; Dispatcher.UIThread.Post(() => { _pending = false; Fill(); }); }

    // ================================================================= Kacheln

    private IEnumerable<ResultItem> Filtered => _hub.Results.Items.Where(i => _filter switch { 1 => i.Starred, 2 => i.IsVideo, _ => true });

    private void Fill()
    {
        var all = Filtered.ToList(); var show = all.Take(_limit).ToList();
        foreach (var gone in _buttons.Keys.Except(show).ToList()) { _tiles.Children.Remove(_buttons[gone]); _near[gone](false); _near.Remove(gone); _buttons.Remove(gone); }
        for (int i = 0; i < show.Count; i++)
        {
            if (!_buttons.TryGetValue(show[i], out var b)) { b = _buttons[show[i]] = TileFor(show[i]); _tiles.Children.Insert(Math.Min(i, _tiles.Children.Count), b); }
            else if (!ReferenceEquals(_tiles.Children[i], b)) _tiles.Children.Move(_tiles.Children.IndexOf(b), i);
        }
        _ = ShapeAsync(show);
        int done = _hub.Results.Done.Count(); _count.Text = done == 0 ? "" : done == 1 ? "1 Bild" : $"{done} Bilder";
        _empty.IsVisible = all.Count == 0; _empty.Text = _filter switch { 1 => "Noch kein Bild mit Stern.", 2 => "Noch keine Videos.", _ => "Noch keine Bilder. Unter „Generieren“ entsteht dein erstes." };
        if (Selected == null || !_hub.Results.Items.Contains(Selected)) Select(_hub.Results.Done.FirstOrDefault()); Mark(); LookLater();
    }

    /// <summary>Nach dem Anordnen schauen, was zu sehen ist: Bilder in der Nähe laden, weit entfernte freigeben und am Ende ältere Kacheln anhängen.</summary>
    private void LookLater() { if (_looking) return; _looking = true; Dispatcher.UIThread.Post(() => { _looking = false; Look(); }, DispatcherPriority.Background); }

    private void Look()
    {
        double height = _scroll.Viewport.Height, top = _scroll.Offset.Y; if (!_visible || height <= 0) return;
        foreach (var (r, b) in _buttons) _near[r](b.Bounds.Bottom > top - 2 * height && b.Bounds.Top < top + 3 * height);
        if (top + 2 * height > _scroll.Extent.Height && Filtered.Skip(_limit).Any()) { _limit += Step; Fill(); }
    }

    /// <summary>Kacheln bekommen das Format ihres Bildes, sobald es gelesen ist.</summary>
    private async Task ShapeAsync(List<ResultItem> items) { if (await ResultList.MeasureAsync(items)) foreach (var i in items) if (_buttons.TryGetValue(i, out var b)) GalleryPanel.SetAspect(b, i.Aspect ?? 0.75); }

    private Button TileFor(ResultItem r)
    {
        var img = new Image { Stretch = Stretch.UniformToFill }; var star = new TextBlock { Text = "★", FontSize = 22, Foreground = Brush.Parse("#FFD24A"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 8, 0) };
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Brushes.White, Margin = new Thickness(8), TextAlignment = TextAlignment.Center }; var note = new Border { Background = new SolidColorBrush(0xB0000000), VerticalAlignment = VerticalAlignment.Bottom, Child = text };
        var refined = new RefinedMark(26, 6);
        var play = new TextBlock { Text = "▶", FontSize = 40, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var b = new Button { Content = new Panel { Children = { img, play, star, refined, note } }, Padding = new Thickness(0), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        object? shown = null; bool near = false; int ticket = 0;
        async void Load()
        {
            int no = ticket;
            try
            {
                if (await _hub.ThumbAsync(r) is not { } data || no != ticket) return;
                var bmp = await Task.Run(() => new Bitmap(new MemoryStream(data))); if (no != ticket) { bmp.Dispose(); return; }
                var old = img.Source as Bitmap; img.Source = bmp; old?.Dispose();
            }
            catch (Exception) { }   // ohne Bild bleibt die Kachel leer
        }
        void Show()
        {
            if (r.Aspect is { } a) GalleryPanel.SetAspect(b, a);
            star.IsVisible = r.Starred; refined.IsVisible = r.Refined; note.IsVisible = !r.Done; text.Text = r.Caption; play.IsVisible = r.IsVideo; AutomationProperties.SetName(b, r.Caption); ToolTip.SetTip(b, r.Caption);
            object? now = r.Done ? r.File : r.Preview; if (!near || now == null || ReferenceEquals(now, shown)) return; shown = now; Load();
        }
        _near[r] = on => { if (on == near) return; near = on; if (on) Show(); else { ticket++; shown = null; GeneratePage.Free(b); } };
        Show(); r.Changed += Show;
        b.Click += (_, _) => { if (!r.Done) return; if (ReferenceEquals(Selected, r)) _host.Run(() => OpenAsync(r)); else Select(r); };
        return b;
    }

    private void Mark()
    {
        foreach (var (r, b) in _buttons) { bool on = ReferenceEquals(r, Selected); b.BorderThickness = new Thickness(on ? 3 : 1); b[!TemplatedControl.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(on ? "Acc" : "Edge"); }
    }

    // ================================================================= Gewähltes Bild

    public void Select(ResultItem? r)
    {
        if (Selected != null) Selected.Changed -= ShowInfo;
        Selected = r; if (r != null) r.Changed += ShowInfo;
        ShowInfo(); Mark();
    }

    private int _infoNo;

    private async void ShowInfo()
    {
        // Die gesendeten Einstellungen enthalten eingebettete Bilder: im Hintergrund lesen, so lange bleiben die bisherigen Angaben stehen
        int no = ++_infoNo; System.Text.Json.Nodes.JsonObject? sent = null; if (Selected is { } now) { try { await _hub.Results.NeedAsync(now); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } if (no != _infoNo) return; sent = await Task.Run(() => now.Sent); } if (no != _infoNo) return;
        foreach (var c in _info.Children) GeneratePage.Free(c); _info.Children.Clear();
        if (Selected is not { } r) { _info.Children.Add(Kit.Text("Wähle ein Bild, dann stehen hier seine Aktionen und Angaben.", "dim")); return; }
        var img = new Image { MaxHeight = 300, Stretch = Stretch.Uniform }; _ = GeneratePage.LoadAsync(img, _hub.ThumbAsync(r));
        var look = new Button { Content = img, Padding = new Thickness(0), BorderThickness = new Thickness(0) }; AutomationProperties.SetName(look, "Groß ansehen"); look.Click += (_, _) => _host.Run(() => OpenAsync(r));
        var refine = Kit.Button("Nachbessern", () => _host.Run(async () => { await _hub.RefineAsync(r); _host.Say("Nachbessern ist eingereiht."); }), "go"); var set = Kit.Icon("gear", "Einstellungen zum Nachbessern", () => ToGenerate?.Invoke(p => p.ShowRefine())); Grid.SetColumn(set, 2);
        var both = new Grid { ColumnDefinitions = new ColumnDefinitions("*,6,Auto"), Children = { refine, set } };
        refine.IsEnabled = sent != null && !r.IsVideo;
        _info.Children.AddRange([look, new TextBlock { Text = r.Caption, TextWrapping = TextWrapping.Wrap }, r.IsVideo ? Kit.Button("Video abspielen", () => _host.Run(() => OpenAsync(r))) : Kit.Tiles(2, Kit.Button("Groß ansehen", () => _host.Run(() => OpenAsync(r))), Kit.Button("Bearbeiten …", () => _host.Run(() => _hub.EditAsync(r))))]);
        if (!r.IsVideo) _info.Children.Add(both);
        var acts = Kit.Tiles(2, Kit.Button(r.Starred ? "★ Stern entfernen" : "☆ Stern setzen", () => _host.Run(() => _hub.ToggleStarAsync(r))), Kit.Button("Seed übernehmen", () => { _hub.Replace(() => _hub.S.Seed = r.Seed); _host.Say($"Seed {r.Seed} übernommen."); }));
        if (sent != null && !r.IsVideo) acts.Children.AddRange([Kit.Button("Alles nehmen", () => ToGenerate?.Invoke(p => p.Use(sent, null, false))), Kit.Button("Nur Prompts", () => ToGenerate?.Invoke(p => p.Use(sent, null, true)))]);
        if (!r.IsVideo) acts.Children.AddRange([Kit.Button("Video daraus …", () => _host.Run(() => _hub.VideoAsync(r))), Kit.Button("Prompt aus Bild …", () => ToGenerate?.Invoke(p => _host.Run(async () => { await _hub.Results.NeedAsync(r); var d = await File.ReadAllBytesAsync(r.File!); await p.AssistAsync(await Task.Run(() => AssistPanel.ToJpeg(d))); }))), Kit.Button("Als eigenes Bild", () => _host.Run(async () => { await _hub.Results.NeedAsync(r); ToGenerate?.Invoke(p => p.UseImage(r.File!)); }))]);
        acts.Children.Add(Kit.Button(Device.SaveToGallery != null ? "In die Galerie" : "Speichern unter …", () => _host.Run(() => SaveAsync(r))));
        if (Device.Share is { } share) acts.Children.Add(Kit.Button("Teilen …", () => _host.Run(async () => { await _hub.Results.NeedAsync(r); await share(r.File!); })));
        acts.Children.Add(Kit.Button("Entfernen", () => _host.Run(async () => { if (await _host.ConfirmAsync("Bild entfernen", "Das Bild wird hier gelöscht und damit auch auf jedem Gerät, das den Ordner mitbenutzt. Auf dem SwarmUI-Server bleibt es.", "Entfernen")) await _hub.Results.DeleteAsync([r]); })));
        foreach (var b in acts.Children.OfType<Button>()) b.Padding = new Thickness(6, 0);
        _info.Children.Add(acts);

        var rows = ResultDetails.Rows(sent, r.Seed); if (rows.Count == 0) return;
        var details = new StackPanel { Spacing = 10 };
        foreach (var row in rows)
        {
            var value = new SelectableTextBlock { Text = row.Value, TextWrapping = TextWrapping.Wrap, FontSize = 13 }; var copy = Kit.Button("Kopieren", () => Copy(row.Value)); copy.HorizontalAlignment = HorizontalAlignment.Right; copy.IsVisible = row.Long;
            Grid.SetRow(value, 1); Grid.SetColumnSpan(value, 2); Grid.SetColumn(copy, 1); var label = Kit.Text(row.Label, "dim"); label.VerticalAlignment = VerticalAlignment.Center;
            details.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 4, Children = { label, copy, value } });
        }
        details.Children.Add(Kit.Button("Alles kopieren", () => Copy(ResultDetails.AsText(rows))));
        _info.Children.Add(new Section(_hub.All, "Ergebnis", "Angaben zum Bild", details));
    }

    internal IReadOnlyList<Control> Tiles => _tiles.Children;

    private void Copy(string text) => _host.Run(async () => { if (TopLevel.GetTopLevel(Main)?.Clipboard is { } c) { await c.SetTextAsync(text); _host.Say("Kopiert."); } });

    private async Task SaveAsync(ResultItem r)
    {
        await _hub.Results.NeedAsync(r);
        if (Device.SaveToGallery is { } gallery) { await gallery(r.File!); _host.Say("In der Galerie gespeichert."); return; }
        string ext = Path.GetExtension(r.File!);
        if (_host.Storage is not { CanSave: true } s || await s.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Speichern unter", SuggestedFileName = Path.GetFileName(r.File!), DefaultExtension = ext.TrimStart('.') }) is not { } to) return;
        await using var w = await to.OpenWriteAsync(); if (w.CanSeek) try { w.SetLength(0); } catch (NotSupportedException) { }
        await w.WriteAsync(await File.ReadAllBytesAsync(r.File!)); _host.Say($"„{to.Name}“ gespeichert.");
    }

    // ================================================================= Groß ansehen

    /// <summary>Bild über die ganze Fläche, mit Blättern in der Reihenfolge der Kacheln: Wischen, Pfeile neben dem Bild oder Pfeiltasten.</summary>
    public async Task OpenAsync(ResultItem r)
    {
        if (r.IsVideo) { await _hub.Results.NeedAsync(r); if (Device.Open is { } open) await open(r.File!); else if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(r.File!) { UseShellExecute = true }); return; }
        var list = Filtered.Where(i => i is { Done: true, IsVideo: false }).ToList(); if (!list.Contains(r)) list = _hub.Results.Done.Where(i => !i.IsVideo).ToList(); if (!list.Contains(r)) list = [r];
        int at = list.IndexOf(r); bool closed = false; var view = new ImageViewer(); view.SingleTapped += () => { if (view.Zoom <= 1.01 && view.IsAttachedToVisualTree()) _host.Close(null); };   // vergrößert schließen nur noch ✕ und Esc
        var text = new TextBlock { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }; Button star = null!;
        Button Arrow(string kind, string name, int step, HorizontalAlignment side) { var b = Kit.Icon(kind, name, () => Go(at + step)); b.Width = b.Height = 56; b.CornerRadius = new CornerRadius(28); b.Opacity = 0.8; b.Margin = new Thickness(12); b.HorizontalAlignment = side; b.VerticalAlignment = VerticalAlignment.Center; b.Focusable = false; return b; }
        Button before = null!, after = null!; before = Arrow("left", "Vorheriges Bild", -1, HorizontalAlignment.Left); after = Arrow("right", "Nächstes Bild", 1, HorizontalAlignment.Right);
        view.CanSwipe = step => at + step >= 0 && at + step < list.Count; view.Swiped += step => Go(at + step);
        async void Go(int to)
        {
            at = Math.Clamp(to, 0, list.Count - 1); var now = list[at]; text.Text = $"{at + 1} / {list.Count}   {now.Caption}"; star.Content = now.Starred ? "★" : "☆"; before.IsVisible = at > 0; after.IsVisible = at < list.Count - 1;
            try { await _hub.Results.NeedAsync(now); if (!ReferenceEquals(list[at], now) || closed) return; var b = await Task.Run(() => new Bitmap(now.File!)); if (ReferenceEquals(list[at], now) && !closed) view.Show(b); else b.Dispose(); } catch (Exception ex) { if (!ReferenceEquals(list[at], now) || closed) return; view.Show(null); text.Text = "Das Bild lässt sich nicht öffnen: " + ex.Message; }
        }
        star = Kit.Icon("clear", "Stern", () => _host.Run(async () => { await _hub.ToggleStarAsync(list[at]); star.Content = list[at].Starred ? "★" : "☆"; }));
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 8, Margin = new Thickness(12), Children = { text, star,
            Kit.Button("Nachbessern", () => _host.Run(async () => { await _hub.RefineAsync(list[at]); _host.Say("Nachbessern ist eingereiht."); })), Kit.Icon("clear", "Schließen", () => _host.Close(null)) } };
        for (int i = 0; i < bar.Children.Count; i++) Grid.SetColumn(bar.Children[i], i);
        DockPanel.SetDock(bar, Dock.Top);
        var all = new DockPanel { Background = Brushes.Black, Focusable = true, Children = { bar, new Panel { Children = { view, before, after } } } };
        all.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Left) { Go(at - 1); e.Handled = true; } else if (e.Key == Avalonia.Input.Key.Right) { Go(at + 1); e.Handled = true; } };
        all.AttachedToVisualTree += (_, _) => all.Focus(); Go(at);
        await _host.ShowFullAsync(all); closed = true; view.Show(null); if (_hub.Results.Items.Contains(list[at])) Select(list[at]);
    }

    // ================================================================= Aufräumen

    private async Task CleanAsync()
    {
        var s = _hub.S; var info = Kit.Text(""); var days = new NumberSlider("Bilder der letzten Tage behalten (0 = keine)", 0, 365, s.ClearKeepDays, 30); bool stars = s.ClearKeepStarred;
        void Show() { var items = _hub.Results.ToPrune(days.Value, stars, DateTime.Now); info.Text = $"{ResultPrune.Describe(days.Value, stars)}. Gelöscht werden {items.Count} von {_hub.Results.Done.Count()} Bildern der Liste" + "."; }
        days.ValueChanged += _ => Show(); var keep = Kit.Switch("Bilder mit Stern behalten", stars, v => { stars = v; Show(); }); Show();
        if (await _host.ShowAsync("Aufräumen", new StackPanel { Spacing = 14, Children = { Kit.Text("Gilt für alle Geräte, die den Ordner mitbenutzen. Auf dem SwarmUI-Server bleibt alles.", "dim"), days, keep, info } }, false, ("Abbrechen", null), ("Löschen", true)) is not true) return;
        s.ClearKeepDays = days.Value; s.ClearKeepStarred = stars; _hub.Touch(); await _hub.Results.DeleteAsync(_hub.Results.ToPrune(days.Value, stars, DateTime.Now)); _host.Say("Aufgeräumt.");
    }
}
