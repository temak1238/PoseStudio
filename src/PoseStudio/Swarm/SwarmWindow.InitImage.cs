using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PoseStudio.Swarm;

/// <summary>Init Image aus einem eigenen Bild (statt der Szene). Die Pose kommt dann über ControlNet aus der Szene,
/// gerendert im Seitenverhältnis des Bildes, damit beides zusammenpasst.</summary>
public partial class SwarmWindow
{
    private bool InitFromFileActive => InitCheck.IsChecked == true && InitSourceCombo.SelectedIndex == 1;

    private void InitSource_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || !IsLoaded) return;
        _s.InitFromFile = InitSourceCombo.SelectedIndex == 1;
        if (_s.InitFromFile && !File.Exists(_s.InitFile)) InitFile_Click(sender, new RoutedEventArgs());
        ShowInitFile();
    }

    private void InitFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Bild als Init Image wählen",
            Filter = "Bilder|*.png;*.jpg;*.jpeg;*.webp;*.bmp|Alle Dateien|*.*",
        };
        if (File.Exists(_s.InitFile)) dlg.InitialDirectory = Path.GetDirectoryName(_s.InitFile);
        if (dlg.ShowDialog(this) != true) return;
        _s.InitFile = dlg.FileName;
        _s.InitFromFile = true;
        _suppress = true; InitSourceCombo.SelectedIndex = 1; _suppress = false;
        ShowInitFile();
    }

    /// <summary>Vorschau und Hinweise; Darstellung und Rauschen gibt es nur für die Szene.</summary>
    private void ShowInitFile()
    {
        bool own = InitSourceCombo.SelectedIndex == 1;
        InitFilePanel.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        LookRow.Visibility = own ? Visibility.Collapsed : Visibility.Visible;
        NoiseRows.Visibility = own ? Visibility.Collapsed : Visibility.Visible;
        InitFileButton.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        if (own)
        {
            InitFileThumb.Source = null;
            if (File.Exists(_s.InitFile))
            {
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 144; bi.UriSource = new Uri(_s.InitFile); bi.EndInit(); bi.Freeze();
                    InitFileThumb.Source = bi;
                    InitFileText.Text = $"{Path.GetFileName(_s.InitFile)} – die Pose kommt über ControlNet aus der Szene (im Format dieses Bildes). ControlNet sollte dafür an sein.";
                }
                catch (Exception ex) { InitFileText.Text = "Bild nicht lesbar: " + ex.Message; }
            }
            else InitFileText.Text = "Noch kein Bild gewählt – „Bild wählen …“.";
        }
        UpdateSizeText();
    }

    /// <summary>Seitenverhältnis des eigenen Init-Bildes, wenn es verwendet wird.</summary>
    private double? InitFileAspect()
    {
        if (!InitFromFileActive || !File.Exists(_s.InitFile)) return null;
        try { return ImageAspect(File.ReadAllBytes(_s.InitFile)); } catch { return null; }
    }

    private static double? ImageAspect(byte[] data)
    {
        using var ms = new MemoryStream(data);
        var fr = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        return fr.PixelWidth > 0 && fr.PixelHeight > 0 ? (double)fr.PixelWidth / fr.PixelHeight : null;
    }

    /// <summary>Bild auf genau w×h bringen: mittig auf das Seitenverhältnis zuschneiden, dann skalieren (kleinere Übertragung, keine Verzerrung).</summary>
    private static BitmapSource FitImage(byte[] data, int w, int h)
    {
        var bi = new BitmapImage();
        using (var ms = new MemoryStream(data))
        {
            bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = ms; bi.EndInit();
        }
        bi.Freeze();
        int iw = bi.PixelWidth, ih = bi.PixelHeight;
        double target = (double)w / h;
        int cw = iw, ch = ih;
        if ((double)iw / ih > target) cw = Math.Max(1, (int)Math.Round(ih * target)); else ch = Math.Max(1, (int)Math.Round(iw / target));
        BitmapSource src = new CroppedBitmap(bi, new Int32Rect((iw - cw) / 2, (ih - ch) / 2, cw, ch));
        var scaled = new TransformedBitmap(src, new ScaleTransform((double)w / cw, (double)h / ch));
        scaled.Freeze();
        return scaled;
    }

    /// <summary>Für Bildschirmfotos: eigenes Init-Bild gewählt (nur im Speicher).</summary>
    internal void ShowInitForShot(string path)
    {
        _s.InitFile = path; _s.InitFromFile = true;
        _suppress = true; InitCheck.IsChecked = true; InitSourceCombo.SelectedIndex = 1; _suppress = false;
        ShowInitFile();
        InitFilePanel.BringIntoView();
    }

    /// <summary>Testmodus: Größe und Zuschnitt eines eigenen Init-Bildes, Parameter ohne Server.</summary>
    internal string TestInitFile(string imagePath)
    {
        bool fromFile = _s.InitFromFile, init = _s.UseInitImage; string file = _s.InitFile; int idx = InitSourceCombo.SelectedIndex; bool chk = InitCheck.IsChecked == true;
        try
        {
            _s.InitFile = imagePath; _s.InitFromFile = true; _s.UseInitImage = true;
            _suppress = true; InitCheck.IsChecked = true; InitSourceCombo.SelectedIndex = 1; _suppress = false;
            var (p, what) = BuildGenerateParams();
            double a = ImageAspect(File.ReadAllBytes(imagePath)) ?? 0;
            int w = p["width"]!.GetValue<int>(), h = p["height"]!.GetValue<int>();
            var fit = FitImage(File.ReadAllBytes(imagePath), w, h);
            bool ok = p.ContainsKey("initimage") && Math.Abs((double)w / h - a) < 0.08 && fit.PixelWidth == w && fit.PixelHeight == h && what.Contains(Path.GetFileName(imagePath));
            return $"Bild {a:0.00}:1 → {w}×{h}, Init {fit.PixelWidth}×{fit.PixelHeight}, „{what}“{(ok ? "" : " FEHLER")}";
        }
        catch (Exception ex) { return "FEHLER " + ex.Message; }
        finally
        {
            _s.InitFromFile = fromFile; _s.UseInitImage = init; _s.InitFile = file;
            _suppress = true; InitCheck.IsChecked = chk; InitSourceCombo.SelectedIndex = idx; _suppress = false;
        }
    }
}
