using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PoseStudio.Swarm;

/// <summary>Bild einfügen: PNG (am besten freigestellt) als verschiebbare Ebene aufs Bild legen, dann einsetzen – das Eingefügte wird
/// ins Bild gemalt und bekommt eine weiche Maske (nur Übergang oder ganzes Objekt), die das Modell danach einpasst.</summary>
public partial class InpaintWindow
{
    private BitmapSource? _pasteSrc;   // eingefügtes Bild, Bgra32, Originalgröße
    private string _pasteName = "";
    private PasteImage.Info _pasteInfo;
    private double _pasteFit = 1, _pasteX, _pasteY;
    private bool _pasteDrag;
    private Point _pasteGrab;

    private static readonly string[] PasteExts = { ".png", ".webp", ".jpg", ".jpeg", ".bmp", ".gif" };

    private double PasteScale => _pasteFit * PasteSize.Value;
    private int PasteW => _pasteSrc == null ? 0 : Math.Max(1, (int)Math.Round(_pasteSrc.PixelWidth * PasteScale));
    private int PasteH => _pasteSrc == null ? 0 : Math.Max(1, (int)Math.Round(_pasteSrc.PixelHeight * PasteScale));

    private void PastePick_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Bilder|*.png;*.webp;*.jpg;*.jpeg;*.bmp;*.gif|Alle Dateien|*.*", Title = "Bild einfügen" };
        if (dlg.ShowDialog(this) == true) StartPaste(dlg.FileName);
    }

    private void Scroller_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedFile(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Scroller_Drop(object sender, DragEventArgs e)
    {
        if (DroppedFile(e) is not { } f) return;
        // Ablageort = Mitte des eingefügten Bildes
        var pt = e.GetPosition(Stage);
        StartPaste(f, pt);
        e.Handled = true;
    }

    private static string? DroppedFile(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && PasteExts.Contains(Path.GetExtension(files[0]).ToLowerInvariant()) ? files[0] : null;

    /// <summary>Bild laden und als Ebene anzeigen (mittig bzw. an <paramref name="at"/>).</summary>
    internal void StartPaste(string file, Point? at = null)
    {
        try
        {
            var dec = BitmapDecoder.Create(new Uri(file), BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            var src = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight;
            var px = new int[w * h];
            src.CopyPixels(px, w * 4, 0);
            _pasteInfo = PasteImage.Analyze(px, w, h);
            if (_pasteInfo.Cutout) (px, w, h) = PasteImage.Trim(px, w, h);
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            bmp.Freeze();
            _pasteSrc = bmp;
            _pasteName = Path.GetFileNameWithoutExtension(file);
            _pasteFit = PasteImage.FitScale(_image.PixelWidth, _image.PixelHeight, w, h);
            PasteSize.Value = 1;
            var c = at ?? new Point(_image.PixelWidth / 2.0, _image.PixelHeight / 2.0);
            _pasteX = c.X - PasteW / 2.0; _pasteY = c.Y - PasteH / 2.0;
            PasteOverlay.Source = bmp;
            PasteInfo.Text = _pasteInfo.Describe();
            PasteInfo.SetResourceReference(TextBlock.ForegroundProperty, _pasteInfo.Cutout ? "MutedText" : "WarnText");
            if (!_pasteInfo.Cutout) PasteWhole.IsChecked = false;
            PastePanel.Visibility = Visibility.Visible;
            PasteLayer.Visibility = Visibility.Visible;
            PasteExpander.IsExpanded = true;
            ShowExtendPreview();
            ShowPaste();
            StatusText.Text = $"„{Path.GetFileName(file)}“ liegt auf dem Bild – verschieben, Größe einstellen, dann „Einsetzen“.";
        }
        catch (Exception ex) { StatusText.Text = "Einfügen: " + ex.Message; }
    }

    private void ShowPaste()
    {
        if (_pasteSrc == null) return;
        PasteOverlay.Width = PasteW; PasteOverlay.Height = PasteH;
        Canvas.SetLeft(PasteOverlay, _pasteX); Canvas.SetTop(PasteOverlay, _pasteY);
        PasteFrame.Width = PasteW; PasteFrame.Height = PasteH;
        Canvas.SetLeft(PasteFrame, _pasteX); Canvas.SetTop(PasteFrame, _pasteY);
        PasteFrame.StrokeThickness = 1.5 / Zoom.ScaleX;
        PasteSizeText.Text = $"{PasteW}×{PasteH}";
    }

    private void PasteSize_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_pasteSrc == null || !_ready) return;
        // um die Mitte skalieren
        double cx = _pasteX + PasteOverlay.Width / 2, cy = _pasteY + PasteOverlay.Height / 2;
        _pasteX = cx - PasteW / 2.0; _pasteY = cy - PasteH / 2.0;
        ShowPaste();
    }

    private void Paste_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (PanTool) return;
        _pasteDrag = true;
        _pasteGrab = e.GetPosition(Stage);
        PasteOverlay.CaptureMouse();
        e.Handled = true;
    }

    private void Paste_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_pasteDrag) return;
        var p = e.GetPosition(Stage);
        _pasteX += p.X - _pasteGrab.X; _pasteY += p.Y - _pasteGrab.Y;
        _pasteGrab = p;
        ShowPaste();
    }

    private void Paste_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pasteDrag) return;
        _pasteDrag = false;
        PasteOverlay.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void Paste_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control) return;   // Strg + Rad zoomt die Ansicht
        PasteSize.Value = Math.Clamp(PasteSize.Value * (e.Delta > 0 ? 1.08 : 1 / 1.08), PasteSize.Minimum, PasteSize.Maximum);
        e.Handled = true;
    }

    private void PasteCancel_Click(object sender, RoutedEventArgs e) => EndPaste();

    private void EndPaste()
    {
        _pasteSrc = null;
        PasteOverlay.Source = null;
        PasteLayer.Visibility = Visibility.Collapsed;
        PastePanel.Visibility = Visibility.Collapsed;
        ShowExtendPreview();
    }

    private void PasteApply_Click(object sender, RoutedEventArgs e)
    {
        try { ApplyPaste(); }
        catch (Exception ex) { StatusText.Text = "Einsetzen: " + ex.Message; }
    }

    /// <summary>Eingefügtes Bild ins Arbeitsbild malen, als neues Arbeitsbild laden und die weiche Maske setzen.</summary>
    internal void ApplyPaste()
    {
        if (_pasteSrc == null) throw new InvalidOperationException("Kein Bild zum Einsetzen.");
        int bw = _image.PixelWidth, bh = _image.PixelHeight, ow = PasteW, oh = PasteH;
        var scaled = new FormatConvertedBitmap(new TransformedBitmap(_pasteSrc, new ScaleTransform(ow / (double)_pasteSrc.PixelWidth, oh / (double)_pasteSrc.PixelHeight)), PixelFormats.Bgra32, null, 0);
        ow = scaled.PixelWidth; oh = scaled.PixelHeight;
        var over = new int[ow * oh];
        scaled.CopyPixels(over, ow * 4, 0);
        var basePx = new int[bw * bh];
        new FormatConvertedBitmap(_image, PixelFormats.Bgra32, null, 0).CopyPixels(basePx, bw * 4, 0);
        int x = (int)Math.Round(_pasteX), y = (int)Math.Round(_pasteY);
        var mode = PasteWhole.IsChecked == true ? PasteImage.Mode.Whole : PasteImage.Mode.Edge;
        var merged = PasteImage.Composite(basePx, bw, bh, over, ow, oh, x, y);
        var mask = PasteImage.Mask(over, ow, oh, x, y, bw, bh, mode, _pasteInfo.Cutout);
        if (Inpaint.MaskBox(mask, bw, bh) == null) throw new InvalidOperationException("Das eingefügte Bild liegt außerhalb des Bildes.");
        var bmp = BitmapSource.Create(bw, bh, 96, 96, PixelFormats.Bgra32, null, merged, bw * 4);
        string file = Path.Combine(ForeignImage.WorkDir(), $"{Path.GetFileNameWithoutExtension(_imagePath)}-eingefuegt-{DateTime.Now:HHmmss}.png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0)));
        using (var fs = File.Create(file)) enc.Save(fs);
        Ink.Strokes.Clear();
        _history.Clear(); _history.Add(new StrokeCollection()); _historyPos = 0;
        LoadImage(file);
        _extendKeep = null; _extendLabel = null;
        SetSoftMask(mask);
        _pasteLabel = (mode == PasteImage.Mode.Whole ? "ganzes Objekt" : "Übergang") + (_pasteName != "" ? $", {_pasteName}" : "");
        StrengthSlider.Value = mode == PasteImage.Mode.Whole ? 0.45 : 0.6;
        EndPaste();
        PasteExpander.IsExpanded = false;
        UpdateContextRect();
        StatusText.Text = mode == PasteImage.Mode.Whole
            ? "Eingesetzt. Rot = wird im Stil des Bildes nachgezeichnet (Stärke 0,45; höher = freier). Im Prompt kurz beschreiben, was eingefügt wurde, dann „Neu zeichnen“."
            : "Eingesetzt. Rot = Übergang, der neu gezeichnet wird (Stärke 0,6). Mit dem Pinsel ergänzbar, z. B. für einen Schatten. Dann „Neu zeichnen“.";
    }

    /// <summary>Testmodus (echter Durchlauf): Bild an eine Stelle setzen, Einpass-Art wählen, einsetzen; Bildschirmfoto davor.</summary>
    internal void TestPlacePaste(string png, double fx, double fy, double size, bool whole, string? shot)
    {
        StartPaste(png);
        PasteSize.Value = size;
        _pasteX = _image.PixelWidth * fx; _pasteY = _image.PixelHeight * fy;
        (whole ? PasteWhole : PasteEdge).IsChecked = true;
        ShowPaste();
        if (shot != null)
        {
            Fit();
            UpdateLayout();
            Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
            var root = (FrameworkElement)Content;
            var rtb = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(shot); enc.Save(fs);
        }
        ApplyPaste();
        PromptBox.Text = "red paper lantern, glowing";
    }

    /// <summary>Testmodus: Einfügen eines freigestellten und eines deckenden Bildes.</summary>
    internal string PasteTest(string dir)
    {
        var sb = new System.Text.StringBuilder();
        Directory.CreateDirectory(dir);
        // freigestellter roter Kreis 200×200
        int n = 200;
        var px = new int[n * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            px[y * n + x] = (x - 100) * (x - 100) + (y - 100) * (y - 100) < 80 * 80 ? unchecked((int)0xFFE53935) : 0;
        string cut = Path.Combine(dir, "kreis.png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(n, n, 96, 96, PixelFormats.Bgra32, null, px, n * 4)));
        using (var fs = File.Create(cut)) enc.Save(fs);
        var info = PasteImage.Analyze(px, n, n);
        var opaque = Enumerable.Repeat(unchecked((int)0xFF2040A0), n * n).ToArray();
        var info2 = PasteImage.Analyze(opaque, n, n);
        bool ok1 = info.Cutout && !info2.Cutout && !info2.HasAlpha;
        sb.AppendLine($"Transparenz: Kreis freigestellt {info.Cutout} ({info.OpaqueShare:P0} Motiv), deckendes Bild erkannt {!info2.Cutout}" + (ok1 ? "" : " FEHLER"));
        // Masken: Übergang hat die Spitze auf der Kante, innen wenig; Ganzes Objekt deckt die Mitte
        int bw = 400, bh = 300;
        var edge = PasteImage.Mask(px, n, n, 100, 50, bw, bh, PasteImage.Mode.Edge, true);
        var whole = PasteImage.Mask(px, n, n, 100, 50, bw, bh, PasteImage.Mode.Whole, true);
        byte E(byte[] m, int x, int y) => m[y * bw + x];
        bool ok2 = E(edge, 200, 150) < 30 && E(edge, 280, 150) > 200 && E(edge, 20, 20) == 0 && E(whole, 200, 150) == 255 && E(whole, 285, 150) > 100 && E(whole, 20, 20) == 0;
        sb.AppendLine($"Masken: Übergang Mitte {E(edge, 200, 150)}, Kante {E(edge, 280, 150)}; Ganzes Objekt Mitte {E(whole, 200, 150)}, Saum {E(whole, 285, 150)}" + (ok2 ? "" : " FEHLER"));
        // im Fenster
        int w0 = _image.PixelWidth, h0 = _image.PixelHeight;
        StartPaste(cut);
        bool shown = PasteLayer.Visibility == Visibility.Visible && PasteW > 0;
        bool trimmed = _pasteSrc!.PixelWidth < n && _pasteSrc.PixelWidth >= 160;
        double rFrac = 80.0 / _pasteSrc.PixelWidth;
        PasteSize.Value = 1.5;
        int want = PasteW;
        _pasteX = 10; _pasteY = 10; ShowPaste();
        ApplyPaste();
        var job = BuildJob(out var problem);
        var g = Gray(RenderMask());
        int cx = 10 + want / 2, cy = 10 + want / 2;
        bool ok3 = shown && _image.PixelWidth == w0 && _image.PixelHeight == h0 && job is { } j && Inpaint.Caption(j.O).StartsWith("Eingefügt (Übergang")
                   && j.P["maskbehavior"]?.ToString() == "Differential" && g[cy * w0 + cx] < 40 && g[cy * w0 + 10 + want / 2 + (int)(want * rFrac)] > 150 && trimmed;
        sb.AppendLine($"Fenster: eingefügt {want}×{want} bei 10,10, Bild bleibt {_image.PixelWidth}×{_image.PixelHeight}, Auftrag {job != null} {problem}, Maske Mitte {g[cy * w0 + cx]}, Rand abgeschnitten {trimmed}" + (ok3 ? "" : " FEHLER"));
        return sb.ToString();
    }
}
