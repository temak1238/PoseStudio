using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PoseStudio.Swarm;

/// <summary>Inpaint: Bereich eines Ergebnisses übermalen (Maske, optional Farbskizze) und von SwarmUI neu zeichnen lassen.
/// Die Ergebnisse landen zusätzlich in der normalen Ergebnisliste; Klick auf eines arbeitet darauf weiter.</summary>
public partial class InpaintWindow : Window
{
    /// <summary>Auftrag einreihen: Parameter, Anzahl, Beschreibung, Rückruf mit den fertigen Ergebnissen.</summary>
    public delegate void EnqueueJob(JsonObject p, int count, string what, Action<IReadOnlyList<SwarmResultItem>> done);

    public sealed record StripItem(string Path, ImageSource Thumb);

    private static readonly Guid ColorStroke = new("6b1c8a52-3f0e-4c64-9a3e-1d2f6b7c8e90");
    private static readonly Color MaskColor = Color.FromArgb(140, 0xFF, 0x4D, 0x6D);

    private readonly JsonObject _baseParams;
    private readonly EnqueueJob _enqueue;
    private readonly ObservableCollection<StripItem> _strip = new();
    private readonly List<StrokeCollection> _history = new();
    private int _historyPos;
    private string _imagePath = "";
    private BitmapSource _image = null!;
    private Color _sketchColor = Color.FromRgb(0xE5, 0x48, 0x4D);
    private bool _ready;

    public InpaintWindow(string imagePath, JsonObject baseParams, EnqueueJob enqueue)
    {
        InitializeComponent();
        _baseParams = baseParams;
        _enqueue = enqueue;
        ResultStrip.ItemsSource = _strip;
        Ink.PreviewMouseLeftButtonUp += (_, _) => Dispatcher.BeginInvoke(Snapshot);
        Ink.StrokeCollected += (_, _) => UpdateContextRect();
        LoadImage(imagePath);
        _ready = true;
        SetTool();
        Loaded += (_, _) => Fit();
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { Undo(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) { Redo(); e.Handled = true; }
        };
    }

    /// <summary>Bild laden (Maske bleibt, damit man auf einem Ergebnis gleich weitermachen kann).</summary>
    private void LoadImage(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(path);
        bmp.EndInit();
        bmp.Freeze();
        _imagePath = path;
        _image = bmp;
        BaseImage.Source = bmp;
        Stage.Width = Ink.Width = bmp.PixelWidth;
        Stage.Height = Ink.Height = bmp.PixelHeight;
        BaseImage.Width = bmp.PixelWidth; BaseImage.Height = bmp.PixelHeight;
        if (_history.Count == 0) { _history.Add(new StrokeCollection()); _historyPos = 0; }
        Title = $"Pose Studio – Bild bearbeiten ({bmp.PixelWidth}×{bmp.PixelHeight})";
    }

    // ------------------------------------------------------------------ Werkzeuge

    private void Tool_Checked(object sender, RoutedEventArgs e) => SetTool();
    private void Size_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => SetTool();

    private void SetTool()
    {
        if (!_ready) return;
        double size = Math.Round(SizeSlider.Value);
        SizeText.Text = $"{size:0} px";
        ColorButton.IsEnabled = ToolColor.IsChecked == true;
        if (ToolErase.IsChecked == true)
        {
            Ink.EditingMode = InkCanvasEditingMode.EraseByPoint;
            Ink.EraserShape = new EllipseStylusShape(size, size);
            return;
        }
        Ink.EditingMode = InkCanvasEditingMode.Ink;
        bool color = ToolColor.IsChecked == true;
        var da = new DrawingAttributes { Width = size, Height = size, FitToCurve = true, StylusTip = StylusTip.Ellipse, IgnorePressure = true,
                                         Color = color ? _sketchColor : MaskColor };
        if (color) da.AddPropertyData(ColorStroke, true);
        Ink.DefaultDrawingAttributes = da;
    }

    private void PickColor_Click(object sender, RoutedEventArgs e)
    {
        if (MainWindow.PickColor(_sketchColor) is not { } c) return;
        _sketchColor = c;
        ColorSwatch.Background = new SolidColorBrush(c);
        SetTool();
    }

    private void ShowMask_Click(object sender, RoutedEventArgs e) => Ink.Opacity = ShowMaskCheck.IsChecked == true ? 1 : 0.0;

    // ------------------------------------------------------------------ Rückgängig

    private void Snapshot()
    {
        if (_historyPos < _history.Count && SameStrokes(_history[_historyPos], Ink.Strokes)) return;
        _history.RemoveRange(_historyPos + 1, _history.Count - _historyPos - 1);
        _history.Add(Ink.Strokes.Clone());
        if (_history.Count > 60) _history.RemoveAt(0);
        _historyPos = _history.Count - 1;
        UpdateContextRect();
    }

    private static bool SameStrokes(StrokeCollection a, StrokeCollection b)
        => a.Count == b.Count && a.Zip(b).All(p => p.First.StylusPoints.Count == p.Second.StylusPoints.Count && p.First.GetBounds() == p.Second.GetBounds());

    private void Undo() { if (_historyPos > 0) { _historyPos--; Ink.Strokes = _history[_historyPos].Clone(); UpdateContextRect(); } }
    private void Redo() { if (_historyPos < _history.Count - 1) { _historyPos++; Ink.Strokes = _history[_historyPos].Clone(); UpdateContextRect(); } }
    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => Redo();
    private void Clear_Click(object sender, RoutedEventArgs e) { Ink.Strokes.Clear(); Snapshot(); }

    // ------------------------------------------------------------------ Ansicht

    private void Fit_Click(object sender, RoutedEventArgs e) => Fit();
    private void Actual_Click(object sender, RoutedEventArgs e) => SetZoom(1);

    private void Fit()
    {
        double w = Scroller.ActualWidth - 24, h = Scroller.ActualHeight - 24;
        if (w <= 0 || h <= 0 || _image == null) return;
        SetZoom(Math.Min(w / _image.PixelWidth, h / _image.PixelHeight));
    }

    private void SetZoom(double z)
    {
        z = Math.Clamp(z, 0.05, 8);
        Zoom.ScaleX = Zoom.ScaleY = z;
        ContextRect.StrokeThickness = 2 / z;
        ContextRect.StrokeDashArray = new DoubleCollection { 6, 4 };
    }

    private void Scroller_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        SetZoom(Zoom.ScaleX * (e.Delta > 0 ? 1.15 : 1 / 1.15));
        e.Handled = true;
    }

    /// <summary>Umriss des Pinsels unter der Maus.</summary>
    private void Ink_MouseMove(object sender, MouseEventArgs e)
    {
        var pt = e.GetPosition(Ink);
        double d = Math.Round(SizeSlider.Value);
        BrushRing.Width = BrushRing.Height = d;
        BrushRing.StrokeThickness = 1.5 / Zoom.ScaleX;
        Canvas.SetLeft(BrushRing, pt.X - d / 2); Canvas.SetTop(BrushRing, pt.Y - d / 2);
        BrushRing.Visibility = Visibility.Visible;
    }

    private void Ink_MouseLeave(object sender, MouseEventArgs e) => BrushRing.Visibility = Visibility.Collapsed;

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (StrengthText == null || ContextText == null) return;
        var de = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        StrengthText.Text = StrengthSlider.Value.ToString("0.00", de);
        ContextText.Text = ContextSlider.Value.ToString("0.0", de) + "×";
        UpdateContextRect();
    }

    /// <summary>Gestrichelter Rahmen: der Ausschnitt, den das Modell sieht (Maske plus Umgebung).</summary>
    private void UpdateContextRect()
    {
        if (!_ready) return;
        var strokes = Ink.Strokes;
        if (strokes.Count == 0) { ContextRect.Visibility = Visibility.Collapsed; return; }
        var b = strokes.GetBounds();
        b.Intersect(new Rect(0, 0, _image.PixelWidth, _image.PixelHeight));
        if (b.IsEmpty) { ContextRect.Visibility = Visibility.Collapsed; return; }
        int grow = Inpaint.ContextGrow((int)b.Width, (int)b.Height, ContextSlider.Value);
        var r = new Rect(b.X - grow, b.Y - grow, b.Width + 2 * grow, b.Height + 2 * grow);
        r.Intersect(new Rect(0, 0, _image.PixelWidth, _image.PixelHeight));
        Canvas.SetLeft(ContextRect, r.X); Canvas.SetTop(ContextRect, r.Y);
        ContextRect.Width = r.Width; ContextRect.Height = r.Height;
        ContextRect.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------ Bilder für SwarmUI

    /// <summary>Maske in Bildgröße: alles Gemalte (auch die Farbskizze) weiß auf Schwarz.</summary>
    internal BitmapSource RenderMask()
    {
        int w = _image.PixelWidth, h = _image.PixelHeight;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
            foreach (var s in Ink.Strokes)
            {
                var c = s.Clone();
                c.DrawingAttributes.Color = Colors.White;
                c.Draw(dc);
            }
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>Init-Bild: das Bild, darüber die Farbskizze (falls gemalt).</summary>
    private BitmapSource RenderInit()
    {
        int w = _image.PixelWidth, h = _image.PixelHeight;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(_image, new Rect(0, 0, w, h));
            foreach (var s in Ink.Strokes.Where(s => s.DrawingAttributes.ContainsPropertyData(ColorStroke))) s.Draw(dc);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    internal static byte[] Gray(BitmapSource bmp)
    {
        var g = new FormatConvertedBitmap(bmp, PixelFormats.Gray8, null, 0);
        var data = new byte[g.PixelWidth * g.PixelHeight];
        g.CopyPixels(data, g.PixelWidth, 0);
        return data;
    }

    internal static string PngDataUrl(BitmapSource bmp)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static string FileDataUrl(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        string mime = ext is ".jpg" or ".jpeg" ? "image/jpeg" : ext == ".webp" ? "image/webp" : "image/png";
        return $"data:{mime};base64," + Convert.ToBase64String(File.ReadAllBytes(path));
    }

    /// <summary>Auftrag zusammenstellen (auch für den Test).</summary>
    internal (JsonObject P, Inpaint.Options O)? BuildJob(out string? problem)
    {
        problem = null;
        var mask = RenderMask();
        var box = Inpaint.MaskBox(Gray(mask), mask.PixelWidth, mask.PixelHeight);
        if (box == null) { problem = "Erst mit dem Pinsel übermalen, was neu gezeichnet werden soll."; return null; }
        var o = new Inpaint.Options
        {
            Prompt = PromptBox.Text ?? "",
            PrependImagePrompt = PrependCheck.IsChecked == true,
            Strength = StrengthSlider.Value,
            Context = ContextSlider.Value,
            Blur = (int)Math.Round(BlurSlider.Value),
            Count = CountCombo.SelectedIndex + 1,
            Seed = long.TryParse(SeedBox.Text?.Trim(), out var seed) ? seed : -1,
            Steps = int.TryParse(StepsBox.Text?.Trim(), out var st) ? Math.Max(0, st) : 0,
            Cfg = double.TryParse((CfgBox.Text ?? "").Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cfg) ? Math.Max(0, cfg) : 0,
        };
        bool sketch = Ink.Strokes.Any(s => s.DrawingAttributes.ContainsPropertyData(ColorStroke));
        string init = sketch ? PngDataUrl(RenderInit()) : FileDataUrl(_imagePath);
        var p = Inpaint.Build(_baseParams, init, PngDataUrl(mask), _image.PixelWidth, _image.PixelHeight, box.Value, o);
        if (o.Seed < 0) p["seed"] = (long)Random.Shared.Next(1, int.MaxValue);
        return (p, o);
    }

    private void Go_Click(object sender, RoutedEventArgs e)
    {
        Snapshot();
        var job = BuildJob(out var problem);
        if (job is not { } j) { StatusText.Text = problem; return; }
        StatusText.Text = "Eingereiht – Fortschritt im SwarmUI-Fenster.";
        _enqueue(j.P, j.O.Count, Inpaint.Caption(j.O), items =>
        {
            foreach (var it in items.Where(i => i.LocalPath != null && i.Image != null)) _strip.Insert(0, new StripItem(it.LocalPath!, it.Image!));
            StatusText.Text = items.Count > 0 ? $"Fertig: {items.Count} Bild(er). Klick auf ein Ergebnis arbeitet darauf weiter." : "Kein Ergebnis.";
        });
    }

    private void Result_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not StripItem s || !File.Exists(s.Path)) return;
        LoadImage(s.Path);
        StatusText.Text = "Weiter auf diesem Ergebnis – die Maske ist geblieben (Leeren für eine neue).";
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ------------------------------------------------------------------ Test

    /// <summary>Testmodus: Striche setzen, Maske/Rahmen/Parameter prüfen.</summary>
    internal string SelfTest()
    {
        var sb = new System.Text.StringBuilder();
        int w = _image.PixelWidth, h = _image.PixelHeight;
        var pts = new StylusPointCollection { new StylusPoint(w * 0.4, h * 0.3), new StylusPoint(w * 0.5, h * 0.32), new StylusPoint(w * 0.6, h * 0.3) };
        SizeSlider.Value = 60; ToolMask.IsChecked = true; SetTool();
        Ink.Strokes.Add(new Stroke(pts, Ink.DefaultDrawingAttributes.Clone()));
        Snapshot();
        var mask = RenderMask();
        var box = Inpaint.MaskBox(Gray(mask), w, h);
        sb.AppendLine($"Bild {w}×{h}, Maske {(box is { } b ? $"{b.X},{b.Y} {b.W}×{b.H}" : "leer")}" + (box is { W: > 50, H: > 20 } ? "" : " FEHLER"));
        PromptBox.Text = "straw hat";
        var job = BuildJob(out var problem);
        if (job is not { } j) { sb.AppendLine("Auftrag: " + problem + " FEHLER"); return sb.ToString(); }
        var p = j.P;
        bool ok = p["width"]!.GetValue<int>() == w && p["height"]!.GetValue<int>() == h && p.ContainsKey("maskimage") && p.ContainsKey("initimage")
                  && p["maskshrinkgrow"]!.GetValue<int>() >= 16 && !p.ContainsKey("controlnetmodel") && p["prompt"]!.ToString().EndsWith("straw hat");
        sb.AppendLine($"Parameter: {p["width"]}×{p["height"]}, grow {p["maskshrinkgrow"]}, blur {p["maskblur"]}, Stärke {p["initimagecreativity"]}, Prompt …{Tail(p["prompt"]!.ToString())}" + (ok ? "" : " FEHLER"));
        // Rückgängig / Wiederholen
        Undo(); bool u = Ink.Strokes.Count == 0; Redo(); bool r = Ink.Strokes.Count == 1;
        sb.AppendLine($"Rückgängig {u}, Wiederholen {r}" + (u && r ? "" : " FEHLER"));
        // Farbskizze zählt zur Maske und färbt das Init-Bild
        ToolColor.IsChecked = true; SetTool();
        Ink.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(w * 0.2, h * 0.7), new StylusPoint(w * 0.25, h * 0.75) }, Ink.DefaultDrawingAttributes.Clone()));
        var box2 = Inpaint.MaskBox(Gray(RenderMask()), w, h);
        bool grew = box2 is { } b2 && box is { } b1 && b2.Y + b2.H > b1.Y + b1.H;
        sb.AppendLine($"Farbskizze erweitert Maske: {grew}" + (grew ? "" : " FEHLER"));
        return sb.ToString();
    }

    internal bool TestStroke()
    {
        int w = _image.PixelWidth, h = _image.PixelHeight;
        ToolMask.IsChecked = true; SizeSlider.Value = 80; SetTool();
        Ink.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(w * 0.42, h * 0.12), new StylusPoint(w * 0.55, h * 0.14) }, Ink.DefaultDrawingAttributes.Clone()));
        Snapshot();
        PromptBox.Text = "straw hat"; CountCombo.SelectedIndex = 1;
        return true;
    }

    internal void TestGo() => Go_Click(this, new RoutedEventArgs());
    internal int TestStripCount() => _strip.Count;

    private static string Tail(string s) => s.Length <= 30 ? s : s[^30..];
}
