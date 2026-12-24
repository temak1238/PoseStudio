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
    private readonly List<string> _modelIds = new() { "" };
    private readonly Func<string, string, string?>? _familyVae;
    /// <summary>Zuletzt gewählte Anzahl Varianten (gilt für die Sitzung, unabhängig von der normalen Generierung).</summary>
    private static int s_variants = 1;
    // Verschieben (Hand, Leertaste, mittlere Maustaste)
    private bool _spaceDown, _panning;
    private Point _panStart;
    private double _panH, _panV;
    // Erweitern (Outpaint): Teil des Bildes, der bleibt – alles außerhalb ist Maske
    private Rect? _extendKeep;
    private BitmapSource? _extendMaskBmp;   // weiche Maske (Erweitern oder Einfügen), Graustufen in Bildgröße
    private Rect? _softBounds;              // Begrenzung der weichen Maske
    private string? _extendLabel, _pasteLabel;
    private readonly List<RadioButton> _formatButtons = new();

    /// <param name="models">Modelle von SwarmUI für die Modellwahl (leer: nur „wie das Bild“).</param>
    /// <param name="familyVae">(Modell des Bildes, neues Modell) → VAE der neuen Familie, null = gleiche Familie.</param>
    /// <param name="note">Hinweis oben im Bedienfeld (z. B. was aus einem fremden Bild übernommen wurde).</param>
    public InpaintWindow(string imagePath, JsonObject baseParams, EnqueueJob enqueue, IReadOnlyList<SwarmModel>? models = null,
                         Func<string, string, string?>? familyVae = null, string? note = null)
    {
        InitializeComponent();
        _baseParams = baseParams;
        _enqueue = enqueue;
        _familyVae = familyVae;
        string imgModel = ImageModel == "" ? "Standardmodell" : Path.GetFileName(ImageModel);
        ModelCombo.Items.Add($"Wie das Bild · {imgModel}");
        foreach (var m in (models ?? Array.Empty<SwarmModel>()).OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
        {
            _modelIds.Add(m.Id);
            ModelCombo.Items.Add(m.Id + (m.Family != "" ? $"  ({SwarmModel.FamilyLabel(m.Family)})" : ""));
        }
        ModelCombo.SelectedIndex = 0;
        ModelCombo.IsEnabled = _modelIds.Count > 1;
        (s_variants switch { 2 => Var2, 3 => Var3, 4 => Var4, _ => Var1 }).IsChecked = true;
        if (!string.IsNullOrWhiteSpace(note)) { SourceNote.Text = note; SourceNote.Visibility = Visibility.Visible; }
        ResultStrip.ItemsSource = _strip;
        foreach (var f in Outpaint.Formats)
        {
            var rb = new RadioButton { Style = (Style)FindResource("Seg"), GroupName = "Fmt", Content = f.Label, Tag = f, Margin = new Thickness(0, 0, 2, 2) };
            rb.Checked += Extend_Changed;
            _formatButtons.Add(rb);
            ExtendFormats.Children.Add(rb);
        }
        Ink.PreviewMouseLeftButtonUp += (_, _) => Dispatcher.BeginInvoke(Snapshot);
        Ink.StrokeCollected += (_, _) => UpdateContextRect();
        LoadImage(imagePath);
        _ready = true;
        _formatButtons[_image.PixelWidth >= _image.PixelHeight ? 3 : 0].IsChecked = true;
        SetTool();
        Loaded += (_, _) => Fit();
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { Undo(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) { Redo(); e.Handled = true; }
            else if (e.Key == Key.Space && Keyboard.FocusedElement is not TextBox)
            {
                if (!_spaceDown) { _spaceDown = true; SetTool(); }
                e.Handled = true;
            }
        };
        PreviewKeyUp += (_, e) => { if (e.Key == Key.Space && _spaceDown) { _spaceDown = false; SetTool(); } };
        Deactivated += (_, _) => { if (_spaceDown) { _spaceDown = false; SetTool(); } };
    }

    private string ImageModel => _baseParams["model"]?.ToString() ?? "";
    private string ChosenModel => ModelCombo.SelectedIndex > 0 ? _modelIds[ModelCombo.SelectedIndex] : "";
    private string? ChosenFamilyVae => ChosenModel == "" ? null : _familyVae?.Invoke(ImageModel, ChosenModel);
    /// <summary>Gewählte Auflösung (Index in <see cref="Inpaint.Resolutions"/>).</summary>
    private int Resolution
    {
        get => Res3.IsChecked == true ? 3 : Res2.IsChecked == true ? 2 : Res1.IsChecked == true ? 1 : 0;
        set => (value switch { 3 => Res3, 2 => Res2, 1 => Res1, _ => Res0 }).IsChecked = true;
    }

    /// <summary>Weiter auf einem vergrößerten Ergebnis: Maske und Skizze (auch die Rückgängig-Schritte) mitwachsen lassen.</summary>
    private void ScaleStrokes(double k)
    {
        var strokes = new HashSet<Stroke>(Ink.Strokes.Concat(_history.SelectMany(h => h)), ReferenceEqualityComparer.Instance);
        var attrs = new HashSet<DrawingAttributes>(ReferenceEqualityComparer.Instance);
        var m = new Matrix(); m.Scale(k, k);
        foreach (var s in strokes)
        {
            s.Transform(m, false);
            if (!attrs.Add(s.DrawingAttributes)) continue;   // gemeinsam benutzte Stiftbreite nur einmal ändern
            s.DrawingAttributes.Width *= k; s.DrawingAttributes.Height *= k;
        }
    }

    private int Variants => Var4.IsChecked == true ? 4 : Var3.IsChecked == true ? 3 : Var2.IsChecked == true ? 2 : 1;

    private void Model_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ModelNote == null) return;
        ModelNote.Visibility = ChosenFamilyVae != null ? Visibility.Visible : Visibility.Collapsed;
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
        if (_image != null && (bmp.PixelWidth != _image.PixelWidth || bmp.PixelHeight != _image.PixelHeight))
        {
            SetExtendMask(null);
            double k = bmp.PixelWidth / (double)_image.PixelWidth;
            if (Math.Abs(bmp.PixelHeight - _image.PixelHeight * k) <= 2) ScaleStrokes(k);   // gleiches Format, nur größer/kleiner
        }
        _imagePath = path;
        _image = bmp;
        BaseImage.Source = bmp;
        Stage.Width = Ink.Width = bmp.PixelWidth;
        Stage.Height = Ink.Height = bmp.PixelHeight;
        BaseImage.Width = bmp.PixelWidth; BaseImage.Height = bmp.PixelHeight;
        if (_history.Count == 0) { _history.Add(new StrokeCollection()); _historyPos = 0; }
        Title = $"Pose Studio – Bild bearbeiten ({bmp.PixelWidth}×{bmp.PixelHeight})";
        if (_ready) Extend_Changed(this, new RoutedEventArgs());
    }

    // ------------------------------------------------------------------ Erweitern

    private Outpaint.Format ChosenFormat => (Outpaint.Format)(_formatButtons.FirstOrDefault(b => b.IsChecked == true)?.Tag ?? Outpaint.Formats[0]);
    private double ChosenAnchor => Anchor0.IsChecked == true ? 0 : Anchor2.IsChecked == true ? 1 : 0.5;
    // freie Lage beim Erweitern (Anteil des freien Platzes links/oben), per Ziehen in der Vorschau oder über die Knöpfe
    private double _extFx = 0.5, _extFy = 0.5;
    private bool _extPreview, _extDrag, _anchorBusy;
    private Point _extGrab;
    private Outpaint.Plan CurrentPlan => Outpaint.ComputeAt(_image.PixelWidth, _image.PixelHeight, ChosenFormat.Ratio, _extFx, _extFy, ChosenExtra);

    /// <summary>Knopf links/Mitte/rechts: Lage in Erweiterungsrichtung setzen, die andere Richtung mittig.</summary>
    private void Anchor_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || _anchorBusy) return;
        var dir = Outpaint.Direction(_image.PixelWidth, _image.PixelHeight, ChosenFormat.Ratio);
        double a = ChosenAnchor;
        if (dir == false) { _extFy = a; _extFx = 0.5; } else { _extFx = a; _extFy = 0.5; }
        Extend_Changed(sender, e);
    }

    /// <summary>Knöpfe passend zur aktuellen Lage markieren (keiner, wenn frei gezogen).</summary>
    private void MarkAnchor()
    {
        var dir = Outpaint.Direction(_image.PixelWidth, _image.PixelHeight, ChosenFormat.Ratio);
        double main = dir == false ? _extFy : _extFx, other = dir == false ? _extFx : _extFy;
        _anchorBusy = true;
        Anchor0.IsChecked = other == 0.5 && main == 0;
        Anchor1.IsChecked = other == 0.5 && main == 0.5;
        Anchor2.IsChecked = other == 0.5 && main == 1;
        _anchorBusy = false;
    }

    /// <summary>Vorschau der erweiterten Leinwand (solange „Bild erweitern“ aufgeklappt ist): grauer Rahmen, Bild darin frei ziehbar.</summary>
    private void ShowExtendPreview()
    {
        if (!_ready) return;
        int w = _image.PixelWidth, h = _image.PixelHeight;
        var p = CurrentPlan;
        bool on = ExtendExpander.IsExpanded && _pasteSrc == null && p.Changed;
        if (on)
        {
            double s = p.ImgW / (double)w;
            Stage.Width = p.CanvasW / s; Stage.Height = p.CanvasH / s;
            BaseImage.Margin = new Thickness(p.X / s, p.Y / s, 0, 0);
            PreviewFrame.Visibility = Visibility.Visible;
            PreviewFrame.StrokeThickness = 2 / Zoom.ScaleX;
            Ink.Visibility = Visibility.Hidden; SoftMask.Visibility = Visibility.Hidden; ContextRect.Visibility = Visibility.Collapsed;
            BaseImage.Cursor = Cursors.SizeAll;
        }
        else if (_extPreview)
        {
            Stage.Width = w; Stage.Height = h;
            BaseImage.Margin = new Thickness(0);
            PreviewFrame.Visibility = Visibility.Collapsed;
            Ink.Visibility = Visibility.Visible;
            SoftMask.Visibility = SoftMask.Source != null ? Visibility.Visible : Visibility.Collapsed;
            BaseImage.Cursor = null;
            UpdateContextRect();
        }
        bool changed = on != _extPreview;
        _extPreview = on;
        if (changed) Dispatcher.BeginInvoke(Fit);
    }

    private void ExtendExpander_Toggled(object sender, RoutedEventArgs e) => ShowExtendPreview();

    private void Base_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_extPreview || PanTool) return;
        _extDrag = true;
        _extGrab = e.GetPosition(Stage);
        BaseImage.CaptureMouse();
        e.Handled = true;
    }

    private void Base_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_extDrag) return;
        var pt = e.GetPosition(Stage);
        var p = CurrentPlan;
        double s = p.ImgW / (double)_image.PixelWidth;
        if (p.CanvasW > p.ImgW) _extFx = Math.Clamp(_extFx + (pt.X - _extGrab.X) * s / (p.CanvasW - p.ImgW), 0, 1);
        if (p.CanvasH > p.ImgH) _extFy = Math.Clamp(_extFy + (pt.Y - _extGrab.Y) * s / (p.CanvasH - p.ImgH), 0, 1);
        _extGrab = pt;
        ShowExtendPreview();
    }

    private void Base_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_extDrag) return;
        _extDrag = false;
        BaseImage.ReleaseMouseCapture();
        _extFx = Outpaint.Snap(_extFx); _extFy = Outpaint.Snap(_extFy);
        MarkAnchor();
        Extend_Changed(this, new RoutedEventArgs());
        e.Handled = true;
    }
    private double ChosenExtra => Extra2.IsChecked == true ? 0.5 : Extra1.IsChecked == true ? 0.25 : 0;

    private void Extend_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || ExtendInfo == null) return;
        int w = _image.PixelWidth, h = _image.PixelHeight;
        var dir = Outpaint.Direction(w, h, ChosenFormat.Ratio);
        var labels = Outpaint.AnchorLabels(dir != false);
        Anchor0.Content = labels[0]; Anchor2.Content = labels[2];
        Anchor0.IsEnabled = Anchor2.IsEnabled = dir != null;
        MarkAnchor();
        var p = CurrentPlan;
        ExtendButton.IsEnabled = p.Changed;
        ExtendInfo.Text = !p.Changed ? "Das Bild hat schon dieses Format – „Zusätzlich ringsum“ wählen, um es zu vergrößern."
            : $"Neue Größe {p.CanvasW}×{p.CanvasH}" + (p.ImgW < w ? $" (Bild dafür auf {p.ImgW}×{p.ImgH} verkleinert, höchstens {Outpaint.MaxSide} px)" : "")
              + ". Das Bild lässt sich in der Vorschau frei ziehen. Der neue Rand wird als Maske markiert und mit Stärke 1 neu gezeichnet; den Prompt unten anpassen, falls dort etwas Bestimmtes hin soll.";
        ShowExtendPreview();
    }

    private void Extend_Click(object sender, RoutedEventArgs e)
    {
        try { ApplyExtendAt(ChosenFormat, _extFx, _extFy, ChosenExtra); }
        catch (Exception ex) { StatusText.Text = "Erweitern: " + ex.Message; }
    }

    /// <summary>Leinwand erweitern: Original hineinsetzen, Rand vorfüllen, als neues Arbeitsbild laden, Rand als Maske markieren.</summary>
    internal Outpaint.Plan ApplyExtend(Outpaint.Format format, double anchor, double extra)
    {
        var dir = Outpaint.Direction(_image.PixelWidth, _image.PixelHeight, format.Ratio);
        return ApplyExtendAt(format, dir == true ? anchor : 0.5, dir == false ? anchor : 0.5, extra);
    }

    internal Outpaint.Plan ApplyExtendAt(Outpaint.Format format, double fx, double fy, double extra)
    {
        int w = _image.PixelWidth, h = _image.PixelHeight;
        var plan = Outpaint.ComputeAt(w, h, format.Ratio, fx, fy, extra);
        if (!plan.Changed) throw new InvalidOperationException("Das Bild hat schon dieses Format.");
        BitmapSource src = _image;
        if (plan.ImgW != w || plan.ImgH != h) src = new TransformedBitmap(src, new ScaleTransform(plan.ImgW / (double)w, plan.ImgH / (double)h));
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        var px = new int[plan.ImgW * plan.ImgH];
        bgra.CopyPixels(px, plan.ImgW * 4, 0);
        var canvas = Outpaint.Compose(px, plan);
        var bmp = BitmapSource.Create(plan.CanvasW, plan.CanvasH, 96, 96, PixelFormats.Bgra32, null, canvas, plan.CanvasW * 4);
        string file = Path.Combine(ForeignImage.WorkDir(), $"{Path.GetFileNameWithoutExtension(_imagePath)}-erweitert-{DateTime.Now:HHmmss}.png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0)));
        using (var fs = File.Create(file)) enc.Save(fs);
        Ink.Strokes.Clear();
        _history.Clear(); _history.Add(new StrokeCollection()); _historyPos = 0;
        ExtendExpander.IsExpanded = false;   // Vorschau aus, bevor das neue Bild geladen wird
        _extFx = _extFy = 0.5;
        LoadImage(file);
        SetExtendMask(plan);
        _extendLabel = format.Ratio > 0 ? format.Label : "ringsum";
        StrengthSlider.Value = 1;
        ExtendExpander.IsExpanded = false;
        UpdateContextRect();
        Dispatcher.BeginInvoke(Fit);
        StatusText.Text = $"Leinwand auf {plan.CanvasW}×{plan.CanvasH} erweitert. Rot = wird neu gezeichnet (mit dem Pinsel ergänzbar). Dann „Neu zeichnen“.";
        return plan;
    }

    private void SetExtendMask(Outpaint.Plan? plan)
    {
        _extendKeep = null; _extendLabel = null; _pasteLabel = null;
        if (plan is not { } pl || _image == null) { SetSoftMask(null); return; }
        var kk = Outpaint.Keep(pl);
        _extendKeep = new Rect(kk.X, kk.Y, kk.W, kk.H);
        SetSoftMask(Outpaint.MaskGray(pl));
    }

    /// <summary>Weiche Maske (Graustufen in Bildgröße, 255 = neu zeichnen) setzen und als roten Verlauf anzeigen; null = entfernen.</summary>
    private void SetSoftMask(byte[]? gray)
    {
        _extendMaskBmp = null; _softBounds = null;
        if (gray == null || _image == null) { SoftMask.Source = null; SoftMask.Visibility = Visibility.Collapsed; return; }
        int w = _image.PixelWidth, h = _image.PixelHeight;
        _extendMaskBmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, gray, w);
        _extendMaskBmp.Freeze();
        var px = new int[w * h];
        for (int i = 0; i < px.Length; i++) px[i] = gray[i] == 0 ? 0 : (int)(gray[i] * 0.55) << 24 | 0xFF4D6D;
        var overlay = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        overlay.Freeze();
        SoftMask.Source = overlay;
        SoftMask.Width = w; SoftMask.Height = h;
        SoftMask.Visibility = Visibility.Visible;
        if (Inpaint.MaskBox(gray, w, h) is { } b) _softBounds = new Rect(b.X, b.Y, b.W, b.H);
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
        Ink.UseCustomCursor = true;
        if (ToolPan.IsChecked == true || _spaceDown)
        {
            Ink.EditingMode = InkCanvasEditingMode.None;
            Ink.Cursor = Cursors.Hand;
            BrushRing.Visibility = Visibility.Collapsed;
            return;
        }
        Ink.Cursor = Cursors.Cross;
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

    private void ShowMask_Click(object sender, RoutedEventArgs e) => Ink.Opacity = SoftMask.Opacity = ShowMaskCheck.IsChecked == true ? 1 : 0.0;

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
    private void Clear_Click(object sender, RoutedEventArgs e) { SetExtendMask(null); Ink.Strokes.Clear(); Snapshot(); UpdateContextRect(); }

    // ------------------------------------------------------------------ Ansicht

    private void Fit_Click(object sender, RoutedEventArgs e) => Fit();
    private void Actual_Click(object sender, RoutedEventArgs e) => SetZoom(1);

    private void Fit()
    {
        double w = Scroller.ActualWidth - 24, h = Scroller.ActualHeight - 24;
        if (w <= 0 || h <= 0 || _image == null) return;
        SetZoom(Math.Min(w / Stage.Width, h / Stage.Height));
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

    private bool PanTool => ToolPan.IsChecked == true || _spaceDown;

    private void Scroller_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Left && PanTool)
        {
            // nicht auf den Scrollbalken
            if (e.OriginalSource is DependencyObject d && FindParent<System.Windows.Controls.Primitives.ScrollBar>(d) != null) return;
            _panning = true;
            _panStart = e.GetPosition(Scroller);
            _panH = Scroller.HorizontalOffset; _panV = Scroller.VerticalOffset;
            Scroller.CaptureMouse();
            Scroller.Cursor = Cursors.SizeAll;
            e.Handled = true;
        }
    }

    private void Scroller_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_panning) return;
        var p = e.GetPosition(Scroller);
        Scroller.ScrollToHorizontalOffset(_panH - (p.X - _panStart.X));
        Scroller.ScrollToVerticalOffset(_panV - (p.Y - _panStart.Y));
        e.Handled = true;
    }

    private void Scroller_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_panning) return;
        _panning = false;
        Scroller.ReleaseMouseCapture();
        Scroller.Cursor = null;
        e.Handled = true;
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var x = d; x != null; x = x is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is T t) return t;
        return null;
    }

    /// <summary>Umriss des Pinsels unter der Maus.</summary>
    private void Ink_MouseMove(object sender, MouseEventArgs e)
    {
        if (PanTool) { BrushRing.Visibility = Visibility.Collapsed; return; }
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
        if (strokes.Count == 0 && _softBounds == null) { ContextRect.Visibility = Visibility.Collapsed; return; }
        var b = strokes.Count > 0 ? strokes.GetBounds() : Rect.Empty;
        if (_softBounds is { } sb) b.Union(sb);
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
            if (_extendMaskBmp != null) dc.DrawImage(_extendMaskBmp, new Rect(0, 0, w, h));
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
            Count = Variants,
            Seed = long.TryParse(SeedBox.Text?.Trim(), out var seed) ? seed : -1,
            Steps = int.TryParse(StepsBox.Text?.Trim(), out var st) ? Math.Max(0, st) : 0,
            Cfg = double.TryParse((CfgBox.Text ?? "").Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cfg) ? Math.Max(0, cfg) : 0,
            Model = ChosenModel,
            FamilyVae = ChosenFamilyVae,
            Extend = _extendKeep != null ? _extendLabel : null,
            NoExtraPeople = NoPeopleCheck.IsChecked == true,
            Pasted = _extendMaskBmp != null ? _pasteLabel : null,
            Fine = Inpaint.Resolutions[Resolution].Fine,
            Scale = Inpaint.Resolutions[Resolution].Scale,
        };
        if (Inpaint.ScaleProblem(_image.PixelWidth, _image.PixelHeight, o.Scale) is { } big) { problem = big; return null; }
        bool sketch = Ink.Strokes.Any(s => s.DrawingAttributes.ContainsPropertyData(ColorStroke));
        string init = sketch ? PngDataUrl(RenderInit()) : FileDataUrl(_imagePath);
        var p = Inpaint.Build(_baseParams, init, PngDataUrl(mask), _image.PixelWidth, _image.PixelHeight, box.Value, o);
        if (o.Seed < 0) p["seed"] = (long)Random.Shared.Next(1, int.MaxValue);
        return (p, o);
    }

    private void Go_Click(object sender, RoutedEventArgs e)
    {
        Snapshot();
        if (_pasteSrc != null) { StatusText.Text = "Das eingefügte Bild liegt noch lose auf – erst „Einsetzen“ oder „Verwerfen“."; return; }
        var job = BuildJob(out var problem);
        if (job is not { } j) { StatusText.Text = problem; return; }
        s_variants = j.O.Count;
        StatusText.Text = "Eingereiht – Fortschritt im SwarmUI-Fenster." + Inpaint.FineNote(j.P, j.O);
        _enqueue(j.P, j.O.Count, Inpaint.Caption(j.O) + (j.O.Model != "" ? ", Modell " + Path.GetFileName(j.O.Model) : ""), items =>
        {
            foreach (var it in items.Where(i => i.LocalPath != null && i.Image != null)) _strip.Insert(0, new StripItem(it.LocalPath!, it.Image!));
            StatusText.Text = items.Count > 0 ? $"Fertig: {items.Count} Bild(er). Klick auf ein Ergebnis arbeitet darauf weiter." : "Kein Ergebnis.";
        });
    }

    private void Result_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is StripItem s && File.Exists(s.Path)) UseResult(s.Path);
    }

    private void UseResult(string path)
    {
        int oldW = _image.PixelWidth;
        LoadImage(path);
        if (_image.PixelWidth > oldW && Resolution > 1) Resolution = 1;   // sonst würde das nächste Mal noch einmal vergrößert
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

    /// <summary>Testmodus: Hand-Werkzeug, Varianten, Modellwahl im Fenster.</summary>
    internal string ToolTest()
    {
        var sb = new System.Text.StringBuilder();
        ToolPan.IsChecked = true; SetTool();
        bool pan = Ink.EditingMode == InkCanvasEditingMode.None;
        ToolMask.IsChecked = true; _spaceDown = true; SetTool();
        bool space = Ink.EditingMode == InkCanvasEditingMode.None;
        _spaceDown = false; SetTool();
        bool back = Ink.EditingMode == InkCanvasEditingMode.Ink;
        sb.AppendLine($"Hand-Werkzeug malt nicht {pan}, Leertaste {space}, danach wieder Maske {back}" + (pan && space && back ? "" : " FEHLER"));
        Var3.IsChecked = true;
        bool v = Variants == 3; Var1.IsChecked = true; v &= Variants == 1;
        sb.AppendLine($"Varianten wählbar {v}" + (v ? "" : " FEHLER"));
        sb.AppendLine($"Modelle in der Auswahl: {ModelCombo.Items.Count - 1}");
        return sb.ToString();
    }

    /// <summary>Testmodus ohne Fenster: Metadaten fremder Bilder, Drehung/Verkleinerung, Grundlage und Modellwechsel.</summary>
    internal static string ForeignTest(string dir)
    {
        var sb = new System.Text.StringBuilder();
        Directory.CreateDirectory(dir);
        static BitmapSource Solid(int w, int h)
        {
            var px = new byte[w * h * 3];
            for (int i = 0; i < px.Length; i += 3) { px[i] = 40; px[i + 1] = 120; px[i + 2] = 200; }
            return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, px, w * 3);
        }
        // 1) SwarmUI-PNG, zu groß
        string json = "{\"sui_image_params\":{\"prompt\":\"1girl, red dress <lora:abc>\",\"negativeprompt\":\"bad\",\"model\":\"Illustrious/xyz\",\"loras\":[\"abc\"],\"loraweights\":[\"0.8\"],\"steps\":24,\"seed\":5}}";
        var meta = new BitmapMetadata("png");
        meta.SetQuery("/tEXt/{str=parameters}", json);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(Solid(3000, 1500), null, meta, null));
        string big = Path.Combine(dir, "swarm-gross.png");
        using (var fs = File.Create(big)) enc.Save(fs);
        var m1 = ImageMeta.Read(File.ReadAllBytes(big));
        bool ok1 = m1?["model"]?.ToString() == "Illustrious/xyz" && m1["steps"]?.ToString() == "24";
        sb.AppendLine($"SwarmUI-PNG gelesen: {ImageMeta.Describe(m1)}" + (ok1 ? "" : " FEHLER"));
        var (p1, n1) = ForeignImage.Prepare(big);
        var b1 = BitmapFrame.Create(new Uri(p1), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        bool ok2 = b1.PixelWidth == 2048 && b1.PixelHeight == 1024;
        sb.AppendLine($"Verkleinert: {b1.PixelWidth}×{b1.PixelHeight} ({n1})" + (ok2 ? "" : " FEHLER"));
        // 2) Gedrehtes Handyfoto (EXIF 6 = 90°)
        var jm = new BitmapMetadata("jpg");
        jm.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
        var je = new JpegBitmapEncoder();
        je.Frames.Add(BitmapFrame.Create(Solid(400, 200), null, jm, null));
        string rot = Path.Combine(dir, "foto-gedreht.jpg");
        using (var fs = File.Create(rot)) je.Save(fs);
        var (p2, n2) = ForeignImage.Prepare(rot);
        var b2 = BitmapFrame.Create(new Uri(p2), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        bool ok3 = b2.PixelWidth == 200 && b2.PixelHeight == 400;
        sb.AppendLine($"Gedrehtes Foto: {b2.PixelWidth}×{b2.PixelHeight} ({n2})" + (ok3 ? "" : " FEHLER"));
        bool noMeta = ImageMeta.Read(File.ReadAllBytes(rot)) == null;
        sb.AppendLine($"Foto ohne Bilddaten erkannt: {noMeta}" + (noMeta ? "" : " FEHLER"));
        // 3) SwarmUI-JPG (EXIF als UTF-16) und A1111-Text
        var fake = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1 };
        fake.AddRange(System.Text.Encoding.Unicode.GetBytes(json));
        bool ok4 = ImageMeta.Read(fake.ToArray())?["model"]?.ToString() == "Illustrious/xyz";
        var a1 = ImageMeta.Parse("a cat, hat\nNegative prompt: ugly\nSteps: 28, Sampler: Euler a, CFG scale: 6.5, Seed: 1, Model: foo");
        bool ok5 = a1?["prompt"]?.ToString() == "a cat, hat" && a1["negativeprompt"]?.ToString() == "ugly" && a1["steps"]?.ToString() == "28" && a1["cfgscale"]?.ToString() == "6.5" && !a1.ContainsKey("model");
        sb.AppendLine($"SwarmUI-JPG {ok4}, A1111-Text {ok5}" + (ok4 && ok5 ? "" : " FEHLER"));
        // 4) Grundlage: eigener Prompt fällt weg, Modell des Bildes ersetzt LoRAs der Einstellungen
        var profile = new JsonObject { ["prompt"] = "mein charakter", ["model"] = "Anima/a1", ["loras"] = new JsonArray("x"), ["sampler"] = "euler", ["steps"] = 30 };
        var fb0 = Inpaint.ForeignBase(profile, null);
        var fb1 = Inpaint.ForeignBase(profile, m1);
        bool ok6 = fb0["prompt"]!.ToString() == "" && fb0["model"]!.ToString() == "Anima/a1" && fb1["model"]!.ToString() == "Illustrious/xyz"
                   && fb1["loras"]!.ToJsonString() == "[\"abc\"]" && fb1["sampler"]!.ToString() == "euler" && fb1["steps"]!.ToString() == "24";
        sb.AppendLine($"Grundlage fremdes Bild: {ok6}" + (ok6 ? "" : " FEHLER"));
        // 5) Anderes Modell aus anderer Familie: LoRAs und <lora:…> weg, VAE gesetzt
        var o = new Inpaint.Options { Model = "Real/photo", FamilyVae = "None", Prompt = "hat" };
        var bp = Inpaint.Build(fb1, "data:x", "data:y", 100, 100, (10, 10, 20, 20), o);
        bool ok7 = bp["model"]!.ToString() == "Real/photo" && !bp.ContainsKey("loras") && !bp.ContainsKey("loraweights") && bp["vae"]!.ToString() == "None"
                   && !bp["prompt"]!.ToString().Contains("<lora") && bp["prompt"]!.ToString() == "1girl, red dress, hat";
        var same = Inpaint.Build(fb1, "data:x", "data:y", 100, 100, (10, 10, 20, 20), new Inpaint.Options { Model = "Illustrious/other" });
        ok7 &= same.ContainsKey("loras") && same["model"]!.ToString() == "Illustrious/other";
        sb.AppendLine($"Modellwechsel: {bp["prompt"]} | {ok7}" + (ok7 ? "" : " FEHLER"));
        return sb.ToString();
    }

    /// <summary>Testmodus: Planung und Erweitern im Fenster. Lässt das Fenster erweitert stehen (für einen echten Durchlauf).</summary>
    internal string ExtendTest(string? shotBase = null)
    {
        var sb = new System.Text.StringBuilder();
        // Planung ohne Fenster
        var p1 = Outpaint.Compute(832, 1216, 16.0 / 9, 0.5, 0);
        bool ok1 = p1.CanvasH == 1216 && p1.CanvasW == 2168 && p1.ImgW == 832 && p1.X == (2168 - 832) / 2 && p1.Y == 0 && p1.Horizontal;
        var p2 = Outpaint.Compute(2000, 3000, 16.0 / 9, 0, 0);
        bool ok2 = p2.CanvasW == Outpaint.MaxSide && p2.ImgH == p2.CanvasH && p2.X == 0 && p2.CanvasW % 8 == 0;
        var p3 = Outpaint.Compute(1216, 832, 2.0 / 3, 1, 0);
        bool ok3 = !p3.Horizontal && p3.CanvasW == 1216 && p3.Y == p3.CanvasH - 832 && p3.X == 0;
        var p4 = Outpaint.Compute(1000, 1000, 0, 0.5, 0.25);
        bool ok4 = p4.CanvasW == 1256 && p4.CanvasH == 1256 && p4.X == 128 && p4.Y == 128;
        var k3 = Outpaint.Keep(p3);
        bool ok5 = k3.X == 0 && k3.W == 1216 && k3.Y == p3.Y + Outpaint.Overlap(p3) && k3.Y + k3.H == p3.CanvasH;
        sb.AppendLine($"Planung: 16:9 aus Hochformat {ok1}, verkleinert {p2.CanvasW}×{p2.CanvasH} {ok2}, 2:3 Bild unten {ok3}, ringsum {ok4}, Rest-Bereich {ok5}"
                      + (ok1 && ok2 && ok3 && ok4 && ok5 ? "" : " FEHLER"));
        // Füllung: innen Original, außen Randfarbe
        var px = new int[4 * 2]; for (int i = 0; i < px.Length; i++) px[i] = unchecked((int)0xFF204080);
        var cp = Outpaint.Compose(px, Outpaint.Compute(4, 2, 4.0, 0.5, 0, 64));
        bool ok6 = cp.All(c => c == unchecked((int)0xFF204080));
        sb.AppendLine($"Rand übernimmt Randfarbe: {ok6}" + (ok6 ? "" : " FEHLER"));
        // im Fenster
        int w = _image.PixelWidth, h = _image.PixelHeight;
        Ink.Strokes.Clear(); Snapshot();
        var fmt = w < h ? Outpaint.Formats[0] : Outpaint.Formats[5];
        if (shotBase != null)
        {
            ExtendExpander.IsExpanded = true;
            _formatButtons[Array.IndexOf(Outpaint.Formats, fmt)].IsChecked = true;
            Shot(shotBase + ".erweitern-1.png");
        }
        var plan = ApplyExtend(fmt, 0.5, 0);
        if (shotBase != null) { Fit(); Shot(shotBase + ".erweitern-2.png"); }
        bool size = _image.PixelWidth == plan.CanvasW && _image.PixelHeight == plan.CanvasH;
        var mask = RenderMask();
        var g = Gray(mask);
        var k = Outpaint.Keep(plan);
        int midRow = (k.Y + k.H / 2) * plan.CanvasW;
        // Verlauf an der Seite prüfen, die wächst (Hochformat → links/rechts, Querformat → unten)
        bool horiz = plan.CanvasW > plan.ImgW;
        int ov = Outpaint.Overlap(plan);
        int band = horiz ? g[midRow + plan.X + ov / 2] : g[(plan.Y + plan.ImgH - 1 - ov / 2) * plan.CanvasW + plan.X + plan.ImgW / 2];
        bool m = (!horiz || g[0] > 200) && g[midRow + k.X + k.W / 2] < 50 && g[^1] > 200 && band > 60 && band < 200;
        var job = BuildJob(out var problem);
        bool j = job is { } jj && jj.P["width"]!.GetValue<int>() == plan.CanvasW && jj.P["height"]!.GetValue<int>() == plan.CanvasH
                 && jj.P["initimagecreativity"]!.GetValue<double>() == 1 && Inpaint.Caption(jj.O).StartsWith("Erweitert");
        // keine weiteren Personen: Negativ-Prompt ergänzt, bei Mehrzahl im Prompt ohne „2girls“
        string neg = job is { } jn ? jn.P["negativeprompt"]?.ToString() ?? "" : "";
        bool np = neg.Contains("extra person") && neg.Contains("2girls") == System.Text.RegularExpressions.Regex.IsMatch(jn_prompt(), @"\b(1girl|1boy|solo)\b")
                  && Inpaint.AddNoExtraPeople("bad", "2girls, park") == "bad, extra person, duplicate, clone, crowd"
                  && Inpaint.AddNoExtraPeople("bad, crowd", "1girl, solo") == "bad, crowd, multiple girls, multiple boys, 2girls, 2boys, extra person, duplicate, clone";
        string jn_prompt() => job?.P["prompt"]?.ToString() ?? "";
        string scene = Inpaint.SceneOnly("masterpiece, (1girl:1.2), solo, long silver hair, blue dress, standing, city street, evening, @artist, <lora:style:0.8>, frieren, sousou no frieren, lanterns");
        np &= scene == "masterpiece, city street, evening, @artist, <lora:style:0.8>, lanterns, scenery, no humans";
        sb.AppendLine("Nur Szene: " + scene);
        NoPeopleCheck.IsChecked = false;
        bool npOff = BuildJob(out _) is { } j2 && !(j2.P["negativeprompt"]?.ToString() ?? "").Contains("extra person");
        NoPeopleCheck.IsChecked = true;
        sb.AppendLine($"Keine weiteren Personen: Negativ „…{Tail(neg)}“ {np}, ausgeschaltet {npOff}" + (np && npOff ? "" : " FEHLER"));
        sb.AppendLine($"Fenster: {w}×{h} → {plan.CanvasW}×{plan.CanvasH} ({fmt.Label}) {size}, Maske Rand/Verlauf {band}/Mitte {m}, Auftrag {j} {problem}" + (size && m && j ? "" : " FEHLER"));
        return sb.ToString();
    }

    /// <summary>Testmodus: Vorschau beim Erweitern, Bild ziehen, Einrasten, Übernahme der Lage.</summary>
    internal string ExtendDragTest(string? shot = null)
    {
        var sb = new System.Text.StringBuilder();
        int w = _image.PixelWidth, h = _image.PixelHeight;
        bool core = Outpaint.Snap(0.02) == 0 && Outpaint.Snap(0.49) == 0.5 && Outpaint.Snap(0.3) == 0.3 && Outpaint.Snap(0.99) == 1
                    && Outpaint.ComputeAt(1000, 1000, 0, 0, 1, 0.5) is { X: 0 } c && c.Y == c.CanvasH - c.ImgH;
        sb.AppendLine($"Einrasten und freie Lage (Kern): {core}" + (core ? "" : " FEHLER"));
        var fmt = w < h ? Outpaint.Formats[0] : Outpaint.Formats[5];
        _formatButtons[Array.IndexOf(Outpaint.Formats, fmt)].IsChecked = true;
        Extra1.IsChecked = true;   // ringsum +25 %: Platz in beiden Richtungen
        ExtendExpander.IsExpanded = true;
        var p0 = CurrentPlan;
        bool preview = _extPreview && PreviewFrame.Visibility == Visibility.Visible && Math.Abs(Stage.Width - p0.CanvasW * w / (double)p0.ImgW) < 1;
        // ziehen wie mit der Maus: 30 % des freien Platzes nach links, ganz nach unten
        _extDrag = true; _extGrab = new Point(0, 0);
        double s = p0.ImgW / (double)w;
        var target = new Point(-0.3 * (p0.CanvasW - p0.ImgW) / s, 2.0 * (p0.CanvasH - p0.ImgH) / s);
        _extFx = Math.Clamp(_extFx + target.X * s / (p0.CanvasW - p0.ImgW), 0, 1);
        _extFy = Math.Clamp(_extFy + target.Y * s / (p0.CanvasH - p0.ImgH), 0, 1);
        _extDrag = false;
        _extFx = Outpaint.Snap(_extFx); _extFy = Outpaint.Snap(_extFy);
        MarkAnchor(); Extend_Changed(this, new RoutedEventArgs());
        double fxDone = _extFx, fyDone = _extFy;
        bool moved = Math.Abs(_extFx - 0.2) < 0.01 && _extFy == 1 && Anchor0.IsChecked != true && Anchor1.IsChecked != true && Anchor2.IsChecked != true;
        if (shot != null)
        {
            Fit(); UpdateLayout();
            Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
            var root = (FrameworkElement)Content;
            var rtb = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(shot); enc.Save(fs);
        }
        var plan = ApplyExtendAt(fmt, _extFx, _extFy, ChosenExtra);
        bool applied = plan.Y == plan.CanvasH - plan.ImgH && Math.Abs(plan.X - 0.2 * (plan.CanvasW - plan.ImgW)) <= 1 && !_extPreview
                       && Math.Abs(Stage.Width - plan.CanvasW) < 1 && Ink.Visibility == Visibility.Visible;
        var g = Gray(RenderMask());
        bool mask = g[(plan.CanvasH - 2) * plan.CanvasW + plan.X + plan.ImgW / 2] < 30 && g[plan.CanvasW / 2] > 200;   // unten bleibt Bild, oben Rand
        sb.AppendLine($"Vorschau {preview}, gezogen auf {fxDone:F2}/{fyDone:F2} {moved}, eingesetzt bei {plan.X},{plan.Y} von {plan.CanvasW}×{plan.CanvasH} {applied}, Maske unten frei {mask}"
                      + (preview && moved && applied && mask ? "" : " FEHLER"));
        Extra0.IsChecked = true;
        return sb.ToString();
    }

    internal void TestNoPeople(bool on) => NoPeopleCheck.IsChecked = on;
    internal string CurrentImagePath => _imagePath;

    private void Shot(string file)
    {
        UpdateLayout();
        Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
        var root = (FrameworkElement)Content;
        var rtb = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(file);
        enc.Save(fs);
    }
    internal Rect? ExtendKeep => _extendKeep;

    internal void TestPrompt(string prompt, bool prepend) { PromptBox.Text = prompt; PrependCheck.IsChecked = prepend; }

    internal bool TestStroke()
    {
        int w = _image.PixelWidth, h = _image.PixelHeight;
        ToolMask.IsChecked = true; SizeSlider.Value = 80; SetTool();
        Ink.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(w * 0.42, h * 0.12), new StylusPoint(w * 0.55, h * 0.14) }, Ink.DefaultDrawingAttributes.Clone()));
        Snapshot();
        PromptBox.Text = "straw hat"; Var2.IsChecked = true;
        return true;
    }

    internal int TestResolution { get => Resolution; set => Resolution = value; }
    internal void TestUse(string path) => UseResult(path);
    internal void TestStrokeAt(double x0, double y0, double x1, double y1, double size)
    {
        int w = _image.PixelWidth, h = _image.PixelHeight;
        SizeSlider.Value = size; ToolMask.IsChecked = true; SetTool();
        Ink.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(w * x0, h * y0), new StylusPoint(w * x1, h * y1) }, Ink.DefaultDrawingAttributes.Clone()));
        Snapshot();
    }
    internal void TestGo() => Go_Click(this, new RoutedEventArgs());
    internal int TestStripCount() => _strip.Count;

    private static string Tail(string s) => s.Length <= 30 ? s : s[^30..];
}
