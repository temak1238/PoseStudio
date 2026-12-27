using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using PoseStudio.App;
using PoseStudio.Model;
using PoseStudio.Rendering;

namespace PoseStudio.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<PoseStudio.App.App>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont();
}

/// <summary>Oberfläche ohne Bildschirm, quer und hochkant.</summary>
public class ViewTests
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    // Func<Task<T>> statt Func<Task>: sonst wartet Dispatch nicht auf das Ende und verschluckt Fehler
    internal static Task Run(Func<Task> test) => Session.Dispatch(async () => { await test(); return true; }, CancellationToken.None);

    internal static void Shot(Window w, string name)
    {
        var frame = w.CaptureRenderedFrame(); Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("POSE_BILDER") is { Length: > 0 } dir) { Directory.CreateDirectory(dir); frame.Save(Path.Combine(dir, name + ".png"), new PngBitmapEncoderOptions()); }
    }

    internal static async Task<(Window, MainView)> Open(int w, int h, Settings? s = null)
    {
        SwarmHub.OldSettings = null; s ??= new Settings(); s.Swarm ??= new PoseStudio.Swarm.SwarmSettings { Url = "http://localhost:1" };   // Tests greifen nie auf echte Einstellungen oder Server zu
        var view = new MainView(s); var win = new Window { Width = w, Height = h, Content = view };
        win.Show(); await Settle(win); return (win, view);
    }

    internal static async Task Settle(Window w) { for (int i = 0; i < 3; i++) { await Task.Delay(20); w.CaptureRenderedFrame(); } }

    private static Rect Box(Visual v, Visual root) => new Rect(v.Bounds.Size).TransformToAABB(v.TransformToVisual(root)!.Value);

    /// <summary>Kein sichtbarer Knopf und kein Text ragt seitlich aus dem Fenster oder ist abgeschnitten.</summary>
    internal static void CheckFits(Window w)
    {
        foreach (var c in w.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c is Button and not RepeatButton or RadioButton or NumberSlider or ComboBox or ToggleSwitch))
        {
            var b = Box(c, w);
            Assert.True(b.X >= -0.5 && b.Right <= w.Width + 0.5, $"{c.GetType().Name} „{(c as ContentControl)?.Content}“ ragt heraus: {b}");
        }
        foreach (var t in w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && (t.FindAncestorOfType<Button>() ?? (object?)t.FindAncestorOfType<SwitchRow>()) != null && t.TextTrimming == Avalonia.Media.TextTrimming.None))
            Assert.True(t.TextLayout.Width <= t.Bounds.Width + 1, $"„{t.Text}“ ist abgeschnitten ({t.TextLayout.Width:0} > {t.Bounds.Width:0})");
    }

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    public Task Verrutschtes_Bedienfeld_stellt_sich_selbst_wieder_her(int w, int h) => Run(async () =>
    {
        var (win, view) = await Open(w, h); view.GoTo(Area.Generate); await Settle(win); var side = (Control)view.Side.Parent!; var good = side.Bounds;
        void Break() { side.Arrange(w > h ? new Rect(w - 12, 0, 12, good.Height) : new Rect(0, good.Bottom - 12, w, 12)); Assert.NotEqual(good, side.Bounds); }
        Break(); view.SaveButton.IsVisible = true; await Settle(win); Assert.Equal(good, side.Bounds);   // beim nächsten Layout bemerkt
        Break(); view.Resumed(); await Settle(win); Assert.Equal(good, side.Bounds);                    // Rückkehr in die App
        win.Content = null; var next = new Window { Width = w, Height = h, Content = view }; next.Show(); await Settle(next); Assert.Equal(good, side.Bounds); win.Close();   // Android hat das Fenster neu gebaut
        int laid = 0; view.LayoutUpdated += (_, _) => laid++; await Task.Delay(300); Assert.True(laid < 3, $"Layout kommt nicht zur Ruhe ({laid})"); next.Close();
    });

    [Theory]
    [InlineData(1280, 800, false)]
    [InlineData(800, 1280, true)]
    public Task Rahmen_passt_in_allen_Größen_und_Bereichen(int w, int h, bool portrait) => Run(async () =>
    {
        var (win, view) = await Open(w, h);
        Assert.Equal(portrait, view.IsPortrait);
        foreach (int scale in new[] { 100, 60, 130 })
        {
            view.ScaleInput.Value = scale;
            view.GoTo(Area.Pose); await Settle(win);
            var save = Box(view.SaveButton, win); var redo = Box(view.UndoButton, win); Assert.True(view.SaveButton.IsEffectivelyVisible && save.X > redo.Right && save.Right <= w, $"Speichern bei {scale} %: {save}");
            foreach (var area in Enum.GetValues<Area>())
            {
                view.GoTo(area); await Settle(win);
                CheckFits(win);
                var side = Box(view.Side, win); var main = Box(view.View, win);
                if (portrait) Assert.True(side.Width > w - 2 && side.Bottom <= h + 1); else Assert.True(side.Right >= w - 1 && side.Width <= w / 2.0 + 1);
                if (area == Area.Pose) Assert.True(main.Width >= w * 0.49 && main.Height >= h * 0.4, $"3D-Ansicht zu klein: {main}");
                Shot(win, $"{(portrait ? "hoch" : "quer")}-{scale}-{area}");
            }
        }
        win.Close();
    });

    [Fact]
    public Task Reiter_Einklappen_und_helles_Design() => Run(async () =>
    {
        var s = new Settings { Dark = false, PoseTab = "Kamera" };
        var (win, view) = await Open(1280, 800, s);
        Assert.Equal(ThemeVariant.Light, view.ActualThemeVariant);
        Shot(win, "hell-kamera");
        double before = Box(view.View, win).Width;
        view.FoldButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(win);
        Assert.True(s.PanelHidden); Assert.False(view.Side.IsEffectivelyVisible); Assert.True(Box(view.View, win).Width > before + 300);
        view.FoldButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(win);
        var tab = view.Side.GetVisualDescendants().OfType<RadioButton>().First(b => b.Content is "Szene" && b.IsEffectivelyVisible);
        tab.IsChecked = true; await Settle(win); Assert.Equal("Szene", s.PoseTab);
        var section = view.Side.GetVisualDescendants().OfType<Section>().First(x => x.IsEffectivelyVisible);
        section.Header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(win);
        Assert.False(section.IsOpen); Assert.Contains("Szene/Kulisse", s.Folded);
        Shot(win, "hell-szene");
        win.Close();
    });

    [Fact]
    public Task Drehen_des_Geräts_ordnet_neu() => Run(async () =>
    {
        var (win, view) = await Open(1280, 800);
        win.Width = 800; win.Height = 1280; await Settle(win);
        Assert.True(view.IsPortrait); Assert.True(Box(view.Side, win).Y > 500);
        win.Width = 1280; win.Height = 800; await Settle(win);
        Assert.False(view.IsPortrait); Assert.True(Box(view.Side, win).X > 800);
        win.Close();
    });

    [Fact]
    public Task Regler_wirken_auf_die_Szene_und_werden_gemerkt() => Run(async () =>
    {
        var s = new Settings() { Set = { Type = SetType.Forest } };
        var (win, view) = await Open(1280, 800, s);
        var sun = view.Side.GetVisualDescendants().OfType<NumberSlider>().First(n => n.Minimum == -60);
        sun.Value = -28;
        Assert.Equal(-28, view.Pose.Scene.Light.Elevation); Assert.Equal(-28, s.Light.Elevation);
        view.Pose.Scene.Camera.Yaw = 77; view.SaveState(); Assert.Equal(77, s.Camera!.Yaw);
        await view.Ready; Assert.NotNull(view.Pose.Scene.Active);
        _ = ((IHost)view).MessageAsync("Ergebnis des Messlaufs", "Draußen – Wald, 1600 × 2474\nDrehen: 60 Bilder/s"); await Settle(win); Shot(win, "dialog");
        Assert.NotNull(view.Dialog); ((IHost)view).Close(null); Assert.Null(view.Dialog);
        win.Close();
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    public Task Alle_Reiter_passen_und_zeigen_ihren_Inhalt(int w, int h) => Run(async () =>
    {
        var (win, view) = await Open(w, h);
        await view.Ready; await Settle(win);
        foreach (string tab in new[] { "Pose", "Figur", "Kleidung", "Haare", "Szene", "Kamera" })
        {
            view.Side.GetVisualDescendants().OfType<RadioButton>().First(b => b.Content is string t && t == tab && b.IsEffectivelyVisible).IsChecked = true;
            await Settle(win); CheckFits(win);
            Assert.True(view.Side.GetVisualDescendants().OfType<Section>().Any(s => s.IsEffectivelyVisible), tab);
            Shot(win, $"reiter-{(w > h ? "quer" : "hoch")}-{tab}");
        }
        win.Close();
    });

    [Fact]
    public Task Auswahl_baut_Regler_auf_und_Regler_bewegt_die_Figur() => Run(async () =>
    {
        var (win, view) = await Open(1280, 800, new Settings { PoseTab = "Pose" });
        await view.Ready;
        var scene = view.Pose.Scene; var m = scene.Active!;
        scene.Select(m["elbow_l"]); await Settle(win);
        var bend = view.Side.GetVisualDescendants().OfType<NumberSlider>().First(n => n.IsEffectivelyVisible);
        double before = m["elbow_l"].BendValue; bend.Value = 60;
        Assert.Equal(60, m["elbow_l"].BendValue, 0); Assert.True(view.UndoButton.IsEnabled);
        Shot(win, "gelenk");
        scene.Undo(); Assert.Equal(before, scene.Active!["elbow_l"].BendValue, 1); Assert.Equal("elbow_l", scene.Active.Selected?.Id);
        win.Close();
    });

    [Fact]
    public Task Kachelauswahl_sucht_und_liefert_die_Wahl() => Run(async () =>
    {
        var (win, view) = await Open(800, 1280); IHost host = view;
        var picker = new TilePicker(host, Templates.BuiltIn().Select(t => new Tile(t.Name, t.Category, t, _ => Task.FromResult<byte[]?>(null))), 112, 142);
        var answer = host.ShowAsync("Vorlage wählen", picker, true, ("Abbrechen", null)); await Settle(win);
        Assert.True(picker.Shown > 200); Shot(win, "vorlagen");
        picker.Search.Text = "Winken"; await Settle(win); Assert.InRange(picker.Shown, 1, 10); CheckFits(win);
        picker.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "Winken").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Winken", Assert.IsType<Template>(await answer).Name); Assert.Null(view.Dialog);
        win.Close();
    });

    [Fact]
    public Task Export_und_Farbdialog_passen_auf_beide_Lagen() => Run(async () =>
    {
        foreach (var (w, h) in new[] { (1280, 800), (800, 1280) })
        {
            var s = new Settings(); var (win, view) = await Open(w, h, s); IHost host = view;
            _ = host.ShowAsync("Bild exportieren", Exporter.Panel(s, s.Export, view.Pose.Folders, host), true, ("Abbrechen", null), ("Exportieren", true)); await Settle(win);
            CheckFits(win); Shot(win, "export-" + w); host.Close(null);
            var color = host.PickColorAsync("Haarfarbe", PoseStudio.Geometry.Color.FromRgb(0x5A, 0x3A, 0x2A), ["#151515", "#D9B866"]); await Settle(win);
            CheckFits(win); Shot(win, "farbe-" + w); host.Close(true);
            Assert.Equal("#5A3A2A", Scene.Hex((await color)!.Value));
            win.Close();
        }
    });

    /// <summary>Farbe ohne Farbcode aussuchen: Finger auf Fläche und Farbstreifen, der Dialog scrollt dabei nicht weg.</summary>
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    [InlineData(1000, 420)]
    public Task Farbe_mit_dem_Finger_aussuchen(int w, int h) => Run(async () =>
    {
        var (win, view) = await Open(w, h); IHost host = view; var pick = host.PickColorAsync("Haarfarbe", PoseStudio.Geometry.Color.FromRgb(0x80, 0x80, 0x80), ["#151515", "#D9B866"]); await Settle(win); CheckFits(win);
        var f = win.GetVisualDescendants().OfType<ColorField>().Single(); f.BringIntoView(); await Settle(win); var scroll = f.FindAncestorOfType<ScrollViewer>(); var offset = scroll?.Offset;
        Point At(Rect r, double x, double y) => f.TranslatePoint(new Point(r.X + r.Width * x, r.Y + r.Height * y), win)!.Value;
        async Task Drag(Point a, Point b) { var t = win.TouchBegin(a); for (int i = 1; i <= 8; i++) { win.TouchMove(t, a + (b - a) * (i / 8.0)); await Task.Delay(5); } win.TouchEnd(t, b); await Settle(win); }
        await Drag(At(f.HueStrip, 0.1, 0.5), At(f.HueStrip, 2 / 3.0, 0.5)); Assert.InRange(f.Hue, 235, 243);     // Blau; bei Grau bleibt der Farbton gemerkt
        await Drag(At(f.Area, 0.1, 0.9), At(f.Area, 1, 0)); Assert.InRange(f.Saturation, 0.98, 1); Assert.InRange(f.Brightness, 0.98, 1); Assert.InRange(f.Hue, 235, 243);
        Assert.Equal(offset, scroll?.Offset); Shot(win, $"farbfeld-{w}x{h}");
        var hex = win.GetVisualDescendants().OfType<TextBox>().Single(t => Avalonia.Automation.AutomationProperties.GetName(t) == "Farbcode"); Assert.EndsWith("FF", hex.Text); hex.Text = "00ff00"; await Settle(win); Assert.Equal(120, f.Hue, 0); hex.Text = "#808080"; await Settle(win); Assert.Equal(120, f.Hue, 0); hex.Text = "#00FF00"; await Settle(win);
        host.Close(true); Assert.Equal("#00FF00", Scene.Hex((await pick)!.Value)); win.Close();
    });

    /// <summary>Tag-Vorschläge brechen um, ohne Scrollleiste und ohne halbe Knöpfe; Antippen übernimmt.</summary>
    [Theory]
    [InlineData(340)]
    [InlineData(700)]
    public Task Tag_Vorschläge_brechen_um(int width) => Run(async () =>
    {
        var box = new TextBox { AcceptsReturn = true, MinHeight = 84, TextWrapping = Avalonia.Media.TextWrapping.Wrap }; var tags = new TagInput(box, () => true);
        var win = new Window { Width = width, Height = 420, Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(18), Children = { tags, Kit.Button("darunter", () => { }) } } } }; win.Show();
        for (int i = 0; i < 200 && PoseStudio.Swarm.BooruTags.Default == null; i++) await Task.Delay(25);
        box.Focus(); win.KeyTextInput("1girl, looking"); await Settle(win); await Settle(win);
        Assert.Equal(12, tags.Offered.Count); var bar = tags.GetVisualDescendants().OfType<WrapPanel>().Single(); Assert.InRange(bar.Bounds.Height, 70, 162.5); Assert.Empty(bar.GetVisualDescendants().OfType<ScrollBar>());
        var seen = bar.Children.Where(c => c.Bounds.Y < bar.Bounds.Height - 1).ToArray(); Assert.True(seen.Length >= 7, $"nur {seen.Length} sichtbar"); Assert.True(seen.Select(c => c.Bounds.Y).Distinct().Count() > 1);
        Assert.All(seen, c => Assert.True(c.Bounds.Right <= bar.Bounds.Width + 0.5 && c.Bounds.Bottom <= bar.Bounds.Height + 0.5, c.Bounds.ToString())); Shot(win, "tags-" + width);
        var pick = (Button)seen[^1]; string name = Avalonia.Automation.AutomationProperties.GetName(pick)!; var at = pick.TranslatePoint(new Point(20, 20), win)!.Value; var t = win.TouchBegin(at); win.TouchEnd(t, at); await Settle(win);
        Assert.Equal($"1girl, {name}, ", box.Text); Assert.False(bar.IsVisible); win.Close();
    });
}
