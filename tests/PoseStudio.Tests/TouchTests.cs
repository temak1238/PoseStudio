using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.VisualTree;
using PoseStudio.App;

namespace PoseStudio.Tests;

/// <summary>Scrollen mit dem Finger darf nichts verstellen, was darunter liegt; gewolltes Bedienen muss weiter gehen.</summary>
public class TouchTests
{
    private sealed record Form(Window Win, ScrollViewer Scroll, NumberSlider Slider, TextBox Text, ComboBox Combo, SwitchRow Switch, Button Button, List<string> Log);

    private static async Task<Form> Open()
    {
        var log = new List<string>(); var slider = new NumberSlider("Regler", 0, 100, 20); slider.ValueChanged += v => log.Add("Regler " + v);
        var text = new TextBox { Text = "Prompt", MinHeight = 100 }; var combo = new ComboBox { ItemsSource = new[] { "a", "b", "c" }, SelectedIndex = 1, MinHeight = 44 }; combo.SelectionChanged += (_, _) => log.Add("Liste");
        var sw = Kit.Switch("Schalter", true, v => log.Add("Schalter " + v)); var button = Kit.Button("Knopf", () => log.Add("Knopf"));
        var panel = new StackPanel { Spacing = 30, Margin = new Thickness(20), Children = { new Border { Height = 300 }, slider, text, combo, sw, button, new Border { Height = 1500 } } };
        var scroll = new ScrollViewer { Content = panel }; var win = new Window { Width = 400, Height = 900, Content = scroll }; win.Show(); await ViewTests.Settle(win); return new Form(win, scroll, slider, text, combo, sw, button, log);
    }

    private static T Part<T>(Visual v) where T : Visual => v as T ?? v.GetVisualDescendants().OfType<T>().First();
    private static Point Mid(Form f, Visual v, double x = 0.5) => v.TranslatePoint(new Point(v.Bounds.Width * x, v.Bounds.Height / 2), f.Win)!.Value;
    private static async Task Swipe(Form f, Point from, double dx, double dy) { var t = f.Win.TouchBegin(from); for (int i = 1; i <= 10; i++) { f.Win.TouchMove(t, from + new Point(dx * i / 10, dy * i / 10)); await Task.Delay(5); } f.Win.TouchEnd(t, from + new Point(dx, dy)); await ViewTests.Settle(f.Win); }
    private static async Task Tap(Form f, Point at) { var t = f.Win.TouchBegin(at); f.Win.TouchEnd(t, at); await ViewTests.Settle(f.Win); }

    [Theory]
    [InlineData("Regler")]
    [InlineData("Zahl")]
    [InlineData("Text")]
    [InlineData("Liste")]
    [InlineData("Schalter")]
    [InlineData("Knopf")]
    public Task Scrollen_verstellt_nichts(string over) => ViewTests.Run(async () =>
    {
        var f = await Open(); Visual v = over switch { "Regler" => Part<Slider>(f.Slider), "Zahl" => Part<NumericUpDown>(f.Slider), "Text" => f.Text, "Liste" => f.Combo, "Schalter" => Part<ToggleSwitch>(f.Switch), _ => f.Button };
        await Swipe(f, Mid(f, v, 0.8), 6, -120); Assert.True(f.Scroll.Offset.Y > 60, $"nicht gescrollt: {f.Scroll.Offset.Y}"); Assert.Empty(f.Log); Assert.Equal(20, f.Slider.Value); Assert.False(f.Text.IsFocused || Part<TextBox>(f.Slider).IsFocused, "Feld hat den Fokus"); Assert.False(f.Combo.IsDropDownOpen);
        await Swipe(f, Mid(f, v, 0.2), 0, 90); Assert.Empty(f.Log); f.Win.Close();
    });

    [Fact]
    public Task Gewolltes_Bedienen_geht_weiter() => ViewTests.Run(async () =>
    {
        var f = await Open(); var s = Part<Slider>(f.Slider); await Swipe(f, Mid(f, s, 0.3), 100, 4); Assert.InRange(f.Slider.Value, 40, 60); Assert.Equal(0, f.Scroll.Offset.Y);
        int at = f.Slider.Value; await Tap(f, Mid(f, s, 0.95)); Assert.Equal(at, f.Slider.Value);   // Antippen allein verstellt nichts
        await Swipe(f, Mid(f, s, 0.5), -80, 60); Assert.True(f.Slider.Value < at); Assert.Equal(0, f.Scroll.Offset.Y);   // einmal gegriffen, bleibt der Regler am Finger
        await Tap(f, Mid(f, f.Text)); Assert.True(f.Text.IsFocused); await Tap(f, Mid(f, Part<NumericUpDown>(f.Slider))); Assert.True(Part<TextBox>(f.Slider).IsFocused);
        await Tap(f, Mid(f, Part<ToggleSwitch>(f.Switch))); Assert.Contains("Schalter False", f.Log); await Tap(f, Mid(f, f.Button)); Assert.Contains("Knopf", f.Log); await Tap(f, Mid(f, f.Combo)); Assert.True(f.Combo.IsDropDownOpen); f.Win.Close();
    });

    [Fact]
    public Task Mausrad_scrollt_auch_über_einem_gewählten_Feld() => ViewTests.Run(async () =>
    {
        var f = await Open(); var n = Part<NumericUpDown>(f.Slider); Part<TextBox>(n).Focus(); f.Win.MouseWheel(Mid(f, n), new Vector(0, -1)); await ViewTests.Settle(f.Win); Assert.Equal(20, f.Slider.Value); Assert.True(f.Scroll.Offset.Y > 0);
        f.Scroll.Offset = default; await ViewTests.Settle(f.Win); f.Combo.Focus(); f.Win.MouseWheel(Mid(f, f.Combo), new Vector(0, -1)); await ViewTests.Settle(f.Win); Assert.Equal(1, f.Combo.SelectedIndex); Assert.True(f.Scroll.Offset.Y > 0);
        f.Scroll.Offset = default; await ViewTests.Settle(f.Win); var s = Part<Slider>(f.Slider); f.Win.MouseDown(Mid(f, s, 0.9), Avalonia.Input.MouseButton.Left); f.Win.MouseUp(Mid(f, s, 0.9), Avalonia.Input.MouseButton.Left); await ViewTests.Settle(f.Win); Assert.NotEqual(20, f.Slider.Value); f.Win.Close();   // Maus wie bisher
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    public Task Bedienfeld_lässt_sich_mit_dem_Finger_vergrößern(int w, int h) => ViewTests.Run(async () =>
    {
        string dir = Path.Combine(Path.GetTempPath(), "pose-test-" + Guid.NewGuid().ToString("N")); var (win, view) = await ViewTests.Open(w, h, Settings.Load(dir)); bool wide = w > h; string size = wide ? "quer" : "hoch"; view.GoTo(Area.Generate); await ViewTests.Settle(win);
        double Now() => wide ? view.Side.Bounds.Width : view.Side.Bounds.Height; async Task Pull(double by) { var at = view.Grip.TranslatePoint(new Point(view.Grip.Bounds.Width / 2, view.Grip.Bounds.Height / 2), win)!.Value; var t = win.TouchBegin(at); for (int i = 1; i <= 8; i++) { win.TouchMove(t, at - (wide ? new Vector(by * i / 8, 0) : new Vector(0, by * i / 8))); await Task.Delay(5); } win.TouchEnd(t, at - (wide ? new Vector(by, 0) : new Vector(0, by))); await ViewTests.Settle(win); }
        double start = Now(); ViewTests.Shot(win, $"griff-{size}"); await Pull(270); Assert.InRange(Now(), start + 262, start + 278); ViewTests.CheckFits(win); ViewTests.Shot(win, $"breit-{size}"); await Pull(-3000); double least = Now(); Assert.True(least < start); ViewTests.CheckFits(win); await Pull(3000); Assert.True(wide ? view.Side.Bounds.Width <= w - 219 : view.Side.Bounds.Height < h * 0.9); ViewTests.CheckFits(win);
        await Pull(-150); double kept = Now(); view.SaveState(); win.Close(); (win, view) = await ViewTests.Open(w, h, Settings.Load(dir)); Assert.InRange(Now(), kept - 2, kept + 2);
        var mid = view.Grip.TranslatePoint(new Point(view.Grip.Bounds.Width / 2, view.Grip.Bounds.Height / 2), win)!.Value; for (int i = 0; i < 2; i++) { win.MouseDown(mid, Avalonia.Input.MouseButton.Left); win.MouseUp(mid, Avalonia.Input.MouseButton.Left); } await ViewTests.Settle(win); Assert.InRange(Now(), start - 2, start + 2); win.Close(); Directory.Delete(dir, true);
    });

    [Fact]
    public Task Menü_lässt_Platz_für_die_Bildlaufleiste() => ViewTests.Run(async () =>
    {
        var (win, view) = await ViewTests.Open(1280, 800); view.OpenMenu(); await ViewTests.Settle(win); var menu = view.MenuContent; var bar = menu.GetVisualDescendants().OfType<ScrollBar>().First(b => b.Orientation == Avalonia.Layout.Orientation.Vertical && b.IsVisible); double left = bar.TranslatePoint(default, menu)!.Value.X;
        foreach (var b in menu.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.FindAncestorOfType<ScrollBar>() == null)) Assert.True(b.TranslatePoint(new Point(b.Bounds.Width, 0), menu)!.Value.X <= left + 1, $"„{b.Content}“ liegt unter der Leiste"); ViewTests.Shot(win, "menue"); win.Close();
    });
}
