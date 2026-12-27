using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using PoseStudio.App;
using PoseStudio.Swarm;
using SkiaSharp;

namespace PoseStudio.Tests;

/// <summary>Bearbeiter: Malebenen, Erweitern, Einfügen und die Seite selbst.</summary>
public sealed class EditTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pose-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSwarm _server = new();
    public void Dispose() { _server.Dispose(); try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch (IOException) { } }

    private static byte[] Picture(int w, int h, Func<int, int, SKColor> c, bool png = true) { using var b = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul)); for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) b.SetPixel(x, y, c(x, y)); using var d = b.Encode(png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 95); return d.ToArray(); }
    private static SKBitmap Read(byte[] file) => SKBitmap.Decode(file);

    [Fact]
    public void Striche_ergeben_Maske_und_Skizze_in_voller_Größe()
    {
        using var l = new EditLayers(); var file = Picture(2000, 1000, (_, _) => SKColors.Gray); l.Load(file); Assert.True(l.Empty && l.Box == null); Assert.Throws<InvalidOperationException>(() => l.Export());
        l.Begin(EditTool.Mask, 0, 100, new(500, 500)); l.Extend(new(900, 500)); l.Commit(); var b = l.Box!.Value; Assert.InRange(b.X, 445, 455); Assert.InRange(b.W, 490, 510); Assert.InRange(b.H, 95, 107);
        var e = l.Export(); Assert.Same(file, e.Image); using (var m = Read(e.Mask)) { Assert.Equal((2000, 1000), (m.Width, m.Height)); Assert.Equal(255, m.GetPixel(700, 500).Red); Assert.Equal(0, m.GetPixel(700, 600).Red); }
        l.Begin(EditTool.Color, 0xFFFF0000, 60, new(1500, 500)); l.Commit(); l.Begin(EditTool.Erase, 0, 80, new(600, 500)); l.Commit(); e = l.Export();
        using (var m = Read(e.Mask)) { Assert.Equal(0, m.GetPixel(600, 500).Red); Assert.Equal(255, m.GetPixel(800, 500).Red); Assert.Equal(255, m.GetPixel(1500, 500).Red); } using (var p = Read(e.Image)) { Assert.Equal(new SKColor(255, 0, 0), p.GetPixel(1500, 500)); Assert.InRange(p.GetPixel(800, 500).Red, 126, 130); }
        l.Undo(); l.Undo(); Assert.InRange(l.Box!.Value.W, 490, 510); l.Redo(); Assert.InRange(l.Box!.Value.W, 1050, 1090); l.Begin(EditTool.Mask, 0, 50, new(10, 10)); l.Discard(); Assert.InRange(l.Box!.Value.X, 445, 455);
        l.Load(Picture(4000, 2000, (_, _) => SKColors.Gray)); Assert.InRange(l.Box!.Value.X, 890, 910); l.Load(Picture(300, 900, (_, _) => SKColors.Gray)); Assert.True(l.Empty);
    }

    [Fact]
    public void Erweitern_und_Einfügen_liefern_Bild_und_weiche_Maske()
    {
        using var l = new EditLayers(); l.Load(Picture(300, 400, (_, _) => new SKColor(20, 200, 60))); var plan = Outpaint.ComputeAt(300, 400, 16 / 9.0, 0.5, 0.5, 0);
        var big = EditLayers.Extended(l.File, plan); using (var b = Read(big)) { Assert.Equal((plan.CanvasW, plan.CanvasH), (b.Width, b.Height)); Assert.Equal(new SKColor(20, 200, 60), b.GetPixel(plan.CanvasW / 2, 200)); }
        l.Load(big); l.SetSoft(Outpaint.MaskGray(plan), false); using (var m = Read(l.Export().Mask)) { Assert.Equal(255, m.GetPixel(2, 200).Red); Assert.Equal(0, m.GetPixel(plan.CanvasW / 2, 200).Red); Assert.InRange(m.GetPixel(plan.X + 16, 200).Red, 60, 200); }
        var cut = EditLayers.ReadCutting(Picture(100, 100, (x, y) => (x - 50) * (x - 50) + (y - 50) * (y - 50) < 900 ? new SKColor(250, 10, 10, 255) : SKColors.Transparent)); Assert.True(cut.Info.Cutout); Assert.InRange(cut.W, 60, 66);
        var (done, mask) = EditLayers.Pasted(l.File, cut, 120, 120, 100, 100, PasteImage.Mode.Edge); using (var b = Read(done)) { Assert.InRange(b.GetPixel(160, 160).Red, 245, 255); Assert.InRange(b.GetPixel(102, 102).Red, 0, 60); }
        l.Clear(); l.Load(done); l.SetSoft(mask, true); Assert.True(l.SoftFromPaste); Assert.InRange(l.Box!.Value.X, 60, 110); Assert.Throws<InvalidOperationException>(() => EditLayers.Pasted(l.File, cut, 50, 50, 5000, 5000, PasteImage.Mode.Whole));
        var (small, note) = EditLayers.Prepare(Picture(3000, 1500, (_, _) => SKColors.Blue, false)); Assert.Equal((2048, 1024), Images.SizeOf(small)); Assert.Contains("Verkleinert", note); Assert.Equal("", EditLayers.Prepare(FakeSwarm.Png).Note);
    }

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(800, 1280)]
    public Task Bearbeiten_malen_zeichnen_erweitern_einfügen(int w, int h) => ViewTests.Run(async () =>
    {
        SwarmHub.OldSettings = null; var s = Settings.Load(_dir); s.Source = GenSource.PromptOnly; s.Swarm = new SwarmSettings { Url = _server.Url, Prompt = "ein Test", Count = 1, Model = "Illustrious/wai" };
        var (win, view) = await ViewTests.Open(w, h, s); string size = w > h ? "quer" : "hoch"; async Task Until(Func<bool> done, string what) { for (int i = 0; i < 200; i++) { if (done()) return; await Task.Delay(25); } Assert.Fail("Zeit abgelaufen: " + what); }
        T? Get<T>(string name) where T : Control => win.GetVisualDescendants().OfType<T>().LastOrDefault(c => c.IsEffectivelyVisible && (Avalonia.Automation.AutomationProperties.GetName(c) == name || (c as ContentControl)?.Content as string == name));
        async Task Press(string name) { var b = Get<Button>(name) ?? throw new InvalidOperationException("Knopf fehlt: " + name); if (b is RadioButton r) r.IsChecked = true; else b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); await ViewTests.Settle(win); }
        view.GoTo(Area.Generate); await view.Hub.GenerateAsync(); await Until(() => view.Hub.Results.Done.Any(), "Bild"); view.GoTo(Area.Results); await ViewTests.Settle(win); ViewTests.CheckFits(win);
        await Press("Bearbeiten …"); await Until(() => win.GetVisualDescendants().OfType<EditorPage>().Any(), "Bearbeiter"); var page = win.GetVisualDescendants().OfType<EditorPage>().First(); await ViewTests.Settle(win); ViewTests.CheckFits(win);
        await Press("Neu zeichnen"); await Until(() => Get<Button>("Schließen") != null, "Hinweis"); await Press("Schließen"); page.Canvas.Brush = 10;
        Point At(double x, double y) => page.Canvas.TranslatePoint(page.Canvas.ToView(x, y), win)!.Value;
        win.MouseDown(At(10, 20), MouseButton.Left); win.MouseMove(At(20, 20)); win.MouseMove(At(30, 20)); win.MouseUp(At(30, 20), MouseButton.Left); await ViewTests.Settle(win); Assert.InRange(page.Layers.Box!.Value.X, 4, 6); Assert.InRange(page.Layers.Box!.Value.W, 28, 32); ViewTests.Shot(win, $"edit-{size}");
        // eigene Farbe zum Malen
        await Press("Farbe"); await Press("Eigene Farbe"); await Until(() => win.GetVisualDescendants().OfType<ColorField>().Any(), "Farbauswahl"); Get<TextBox>("Farbcode")!.Text = "#12AB34"; await ViewTests.Settle(win); await Press("Übernehmen"); await Until(() => page.Canvas.PaintColor == 0xFF12AB34, "Farbe"); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"editfarbe-{size}");
        await Press("Farbe #E53935"); Assert.Equal(0xFFE53935, page.Canvas.PaintColor); await Press("Zuletzt gewählte eigene Farbe"); Assert.Equal(0xFF12AB34, page.Canvas.PaintColor); await Press("Maske");
        win.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); await Until(() => Get<Button>("Abbrechen") != null, "Nachfrage"); await Press("Abbrechen"); Assert.True(win.GetVisualDescendants().OfType<EditorPage>().Any());
        win.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control); Assert.True(page.Layers.Empty); win.KeyPressQwerty(PhysicalKey.Y, RawInputModifiers.Control); Assert.False(page.Layers.Empty);
        Get<TextBox>("Was soll hier entstehen")!.Text = "red apple"; await Press("2"); await Press("Neu zeichnen"); await Until(() => view.Hub.Results.Done.Count() == 3, "Ergebnisse"); var p = _server.Jobs[^1]; Assert.Equal("ein Test, red apple", p["prompt"]!.ToString()); Assert.Equal("2", p["images"]!.ToString()); Assert.StartsWith("data:image/png", p["maskimage"]!.ToString()); Assert.Equal("Illustrious/wai", p["model"]!.ToString());
        await Task.Delay(150); await ViewTests.Settle(win); ViewTests.CheckFits(win); ViewTests.Shot(win, $"editfertig-{size}");
        await Press("Strich zurück"); await Press("16:9"); ViewTests.Shot(win, $"erweitern-{size}"); await Press("Leinwand erweitern"); await Until(() => page.Layers.HasSoft, "Erweitern"); Assert.True(page.Layers.Width > page.Layers.Height); await Press("Neu zeichnen"); await Until(() => view.Hub.Results.Done.Count() == 5, "Rand"); Assert.Equal("Differential", _server.Jobs[^1]["maskbehavior"]!.ToString()); Assert.Equal("1", _server.Jobs[^1]["initimagecreativity"]!.ToString());
        await page.LayAsync(Picture(60, 60, (x, y) => x is > 10 and < 50 && y is > 10 and < 50 ? SKColors.Red : SKColors.Transparent), "ball.png"); await ViewTests.Settle(win); var before = page.Canvas.Paste!.Value; win.MouseDown(At(before.Center.X, before.Center.Y), MouseButton.Left); win.MouseMove(At(before.Center.X + 8, before.Center.Y)); win.MouseUp(At(before.Center.X + 8, before.Center.Y), MouseButton.Left); Assert.InRange(page.Canvas.Paste!.Value.X - before.X, 7, 9); ViewTests.Shot(win, $"einfuegen-{size}");
        await Press("Einsetzen"); await Until(() => page.Layers.SoftFromPaste, "Einsetzen"); ViewTests.CheckFits(win); await Press("Zurück"); Assert.False(win.GetVisualDescendants().OfType<EditorPage>().Any()); win.Close();
    });
}
