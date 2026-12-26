using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using PoseStudio.App;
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
    private static Task Run(Func<Task> test) => Session.Dispatch(async () => { await test(); return true; }, CancellationToken.None);

    private static void Shot(Window w, string name)
    {
        var frame = w.CaptureRenderedFrame(); Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("POSE_BILDER") is { Length: > 0 } dir) { Directory.CreateDirectory(dir); frame.Save(Path.Combine(dir, name + ".png"), new PngBitmapEncoderOptions()); }
    }

    private static async Task<(Window, MainView)> Open(int w, int h, Settings? s = null)
    {
        var view = new MainView(s ?? new Settings()); var win = new Window { Width = w, Height = h, Content = view };
        win.Show(); await Settle(win); return (win, view);
    }

    private static async Task Settle(Window w) { for (int i = 0; i < 3; i++) { await Task.Delay(20); w.CaptureRenderedFrame(); } }

    private static Rect Box(Visual v, Visual root) => new Rect(v.Bounds.Size).TransformToAABB(v.TransformToVisual(root)!.Value);

    /// <summary>Kein sichtbarer Knopf und kein Text ragt seitlich aus dem Fenster oder ist abgeschnitten.</summary>
    private static void CheckFits(Window w)
    {
        foreach (var c in w.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c is Button and not RepeatButton or RadioButton or NumberSlider or ComboBox or ToggleSwitch))
        {
            var b = Box(c, w);
            Assert.True(b.X >= -0.5 && b.Right <= w.Width + 0.5, $"{c.GetType().Name} „{(c as ContentControl)?.Content}“ ragt heraus: {b}");
        }
        foreach (var t in w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.FindAncestorOfType<RadioButton>() != null))
            Assert.True(t.TextLayout.Width <= t.Bounds.Width + 1, $"„{t.Text}“ ist abgeschnitten ({t.TextLayout.Width:0} > {t.Bounds.Width:0})");
    }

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
            foreach (var area in Enum.GetValues<Area>())
            {
                view.GoTo(area); await Settle(win);
                CheckFits(win);
                var side = Box(view.Side, win); var main = Box(view.Scene, win);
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
        double before = Box(view.Scene, win).Width;
        view.FoldButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(win);
        Assert.True(s.PanelHidden); Assert.False(view.Side.IsEffectivelyVisible); Assert.True(Box(view.Scene, win).Width > before + 300);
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
        var s = new Settings();
        var (win, view) = await Open(1280, 800, s);
        var sun = view.Side.GetVisualDescendants().OfType<NumberSlider>().First(n => n.Minimum == -60);
        sun.Value = -28;
        Assert.Equal(-28, view.Scene.Options.Light.Elevation); Assert.Equal(-28, s.Light.Elevation);
        view.Scene.Camera.Yaw = 77; view.SaveState(); Assert.Equal(77, s.Camera!.Yaw);
        await view.Ready; Assert.NotNull(view.Scene.Figure);
        view.ShowDialog("Ergebnis des Messlaufs", "Draußen – Wald, 1600 × 2474\nDrehen: 60 Bilder/s"); await Settle(win); Shot(win, "dialog");
        win.Close();
    });
}
