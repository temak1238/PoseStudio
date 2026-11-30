using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PoseStudio.Swarm;

/// <summary>Init Image aus einem eigenen Bild (statt der Szene). Die Pose kommt dann über ControlNet aus der Szene; das Format bleibt
/// das der Szene (z. B. immer 16:9), das Bild wird angepasst (InitFit: kleine Abweichung strecken, große mittig zuschneiden).</summary>
public partial class SwarmWindow
{
    /// <summary>Speicher für das eigene Init-Bild: Unterordner „InitBild“ im SwarmCache neben dem Programm. Das gewählte Bild wird hierher
    /// kopiert, gearbeitet wird nur mit der Kopie (ein Bild auf einem Netzlaufwerk ließ sonst Klicks, Aktivieren und Generieren hängen).
    /// In den Einstellungen steht der Pfad relativ zum SwarmCache („InitBild\bild.png“) – so übersteht er auch den Sync auf andere Rechner.</summary>
    internal const string InitCacheSub = "InitBild";
    internal static string InitCacheDir => Path.Combine(ThumbCache.Folder, InitCacheSub);

    /// <summary>Eingestellter Init-Bild-Pfad als echter Dateipfad (relative Angaben gelten zum SwarmCache).</summary>
    internal static string ResolveInitFile(string f) => f == "" || Path.IsPathRooted(f) ? f : Path.Combine(ThumbCache.Folder, f);
    private string InitPath => ResolveInitFile(_s.InitFile);

    /// <summary>Liegt die Datei auf einer lokalen Platte? (Ohne Zugriff aufs Netz: nur Pfad und Laufwerkstyp.)</summary>
    internal static bool IsLocalPath(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\") || path.StartsWith("//") || !Path.IsPathRooted(path)) return false;
            return new DriveInfo(Path.GetPathRoot(path)!).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram;
        }
        catch { return false; }
    }

    /// <summary>Bild in den Init-Bild-Speicher kopieren (im Hintergrund aufrufen). Liefert den Pfad für die Einstellungen (relativ zum SwarmCache).</summary>
    internal static string CopyToInitCache(string source)
    {
        Directory.CreateDirectory(InitCacheDir);
        string target = Path.Combine(InitCacheDir, Path.GetFileName(source));
        string rel = Path.Combine(InitCacheSub, Path.GetFileName(source));
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return rel;
        string tmp = target + ".tmp";
        File.Copy(source, tmp, true);
        foreach (var old in Directory.GetFiles(InitCacheDir)) if (!old.Equals(tmp, StringComparison.OrdinalIgnoreCase)) try { File.Delete(old); } catch { }
        File.Move(tmp, target, true);
        return rel;
    }

    private void InitSource_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || !IsLoaded) return;
        _s.InitFromFile = InitSourceCombo.SelectedIndex == 1;
        // nur lokale Pfade prüfen; ein Netzpfad wird von ShowInitFile im Hintergrund übernommen
        if (_s.InitFromFile && (_s.InitFile == "" || IsLocalPath(InitPath) && !File.Exists(InitPath))) InitFile_Click(sender, new RoutedEventArgs());
        ShowInitFile();
    }

    private async void InitFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Bild als Init Image wählen",
            Filter = "Bilder|*.png;*.jpg;*.jpeg;*.webp;*.bmp|Alle Dateien|*.*",
            // nie im Ordner eines Netzlaufwerks starten (der Dialog hängt, solange es nicht antwortet) – dann im Bilder-Ordner
            InitialDirectory = _initOriginalDir != null && IsLocalPath(_initOriginalDir) && Directory.Exists(_initOriginalDir) ? _initOriginalDir
                             : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dlg.ShowDialog(this) != true) return;
        string src = dlg.FileName;
        _initOriginalDir = Path.GetDirectoryName(src);
        InitFileText.Text = "Kopiere Bild …";
        try { _s.InitFile = await Task.Run(() => CopyToInitCache(src)); }
        catch (Exception ex) { InitFileText.Text = "Bild nicht lesbar: " + ex.Message; return; }
        _s.InitFromFile = true;
        _suppress = true; InitSourceCombo.SelectedIndex = 1; _suppress = false;
        ShowInitFile();
    }

    private string? _initOriginalDir;

    /// <summary>Vorschau und Hinweise; Darstellung und Rauschen gibt es nur für die Szene.</summary>
    // Vorschau und Größe des eigenen Init-Bildes: nur beim Wechsel der Datei lesen, im Hintergrund (die Datei kann auf einem
    // Netzlaufwerk liegen – schon File.Exists kann dort Sekunden dauern; früher lief das bei jeder Aktivierung des Fensters)
    private string? _initInfoFor;
    private (int W, int H)? _initDims;
    private bool _initMissing;

    private async void ShowInitFile()
    {
        bool own = InitSourceCombo.SelectedIndex == 1;
        InitFilePanel.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        LookRow.Visibility = own ? Visibility.Collapsed : Visibility.Visible;
        NoiseRows.Visibility = own ? Visibility.Collapsed : Visibility.Visible;
        OwnNoiseRows.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        InitFileButton.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        if (!own) return;
        string setting = _s.InitFile, file = InitPath;
        if (_initInfoFor != setting)
        {
            _initInfoFor = setting; _initDims = null; _initMissing = false;
            InitFileThumb.Source = null;
            InitFileText.Text = file == "" ? "" : "Lese Bild …";
            string useSetting = setting;
            var (thumb, dims, missing, error) = await Task.Run(() =>
            {
                try
                {
                    if (file == "" || !File.Exists(file)) return ((ImageSource?)null, ((int, int)?)null, true, (string?)null);
                    if (!IsLocalPath(file)) { useSetting = CopyToInitCache(file); file = ResolveInitFile(useSetting); }   // Netzpfad (alte Einstellung): ab jetzt nur die lokale Kopie
                    var bi = new BitmapImage();
                    bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 144; bi.UriSource = new Uri(file); bi.EndInit(); bi.Freeze();
                    return (bi, PixelSize(file), false, null);
                }
                catch (Exception ex) { return (null, null, false, ex.Message); }
            });
            if (_initInfoFor != _s.InitFile) return;   // inzwischen anderes Bild gewählt
            if (useSetting != _s.InitFile) { _s.InitFile = useSetting; _initInfoFor = useSetting; }
            InitFileThumb.Source = thumb; _initDims = dims; _initMissing = missing;
            if (error != null) { InitFileText.Text = "Bild nicht lesbar: " + error; return; }
        }
        UpdateInitHint();
    }

    /// <summary>Hinweis „passt / wird zugeschnitten“ aus der gemerkten Bildgröße (ohne Dateizugriff).</summary>
    private void UpdateInitHint()
    {
        if (InitSourceCombo.SelectedIndex != 1 || _initInfoFor != _s.InitFile) return;
        if (_initMissing) { InitFileText.Text = "Noch kein Bild gewählt – „Bild wählen …“."; return; }
        if (_initDims is not { } d) return;
        var (ow, oh) = OutputSize();
        InitFileText.Text = $"{Path.GetFileName(_s.InitFile)} ({d.W}×{d.H}) – {InitFit.Describe(d.W, d.H, ow, oh)} Die Pose kommt über ControlNet aus der Szene, ControlNet sollte dafür an sein.";
    }

    /// <summary>Ausgabegröße wie beim Senden (Format der Szene, eingestellte Seitenlänge).</summary>
    private (int W, int H) OutputSize()
    {
        var probe = new SwarmSettings { SideLength = Math.Clamp((int)PD(SideCombo.Text, _s.SideLength), 256, 4096) };
        return probe.SizeFor(_scene.PreviewAspect);
    }

    private static (int W, int H) PixelSize(string path)
    {
        using var fs = File.OpenRead(path);
        var fr = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        return (fr.PixelWidth, fr.PixelHeight);
    }

    private static double? ImageAspect(byte[] data)
    {
        using var ms = new MemoryStream(data);
        var fr = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        return fr.PixelWidth > 0 && fr.PixelHeight > 0 ? (double)fr.PixelWidth / fr.PixelHeight : null;
    }

    /// <summary>Bild auf genau w×h bringen (InitFit: bei kleiner Abweichung nur skalieren, sonst mittig zuschneiden).</summary>
    private static BitmapSource FitImage(byte[] data, int w, int h)
    {
        var bi = new BitmapImage();
        using (var ms = new MemoryStream(data))
        {
            bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = ms; bi.EndInit();
        }
        bi.Freeze();
        var (cx, cy, cw, ch) = InitFit.Crop(bi.PixelWidth, bi.PixelHeight, w, h);
        BitmapSource src = cw == bi.PixelWidth && ch == bi.PixelHeight ? bi : new CroppedBitmap(bi, new Int32Rect(cx, cy, cw, ch));
        var scaled = new TransformedBitmap(src, new ScaleTransform((double)w / cw, (double)h / ch));
        scaled.Freeze();
        return scaled;
    }

    /// <summary>Gleichmäßiges Rauschen über ein Bild (eigenes Init-Bild).</summary>
    private static BitmapSource WithNoise(BitmapSource src, NoiseSettings ns, int? seed = null)
    {
        if (!ns.Active) return src;
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bgra.CopyPixels(px, stride, 0);
        NoiseMixer.Apply(px, w, h, null, SwarmSettings.NoHorizon, ns, seed);
        var outBmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
        outBmp.Freeze();
        return outBmp;
    }

    /// <summary>Testmodus: Oberfläche in die Einstellungen zurückschreiben (wie beim Schließen).</summary>
    internal void ReadUiForTest() => ReadUi();

    /// <summary>Für Bildschirmfotos: eigenes Init-Bild gewählt (nur im Speicher).</summary>
    internal void ShowInitForShot(string path)
    {
        _s.InitFile = path; _s.InitFromFile = true;
        _suppress = true; InitCheck.IsChecked = true; InitSourceCombo.SelectedIndex = 1; _suppress = false;
        ShowInitFile();
        NoiseMonoCheck.BringIntoView();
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
            var (sw, sh) = _s.SizeFor(_scene.PreviewAspect);
            var fit = FitImage(File.ReadAllBytes(imagePath), w, h);
            // Regel bei 16:9-Ausgabe: Bild 16:10 bzw. 17:10 (bis 10 %) → nur skaliert; Bild 2:3 hoch → oben/unten zugeschnitten
            var c1 = InitFit.Crop(1600, 1000, 1920, 1080); var c2 = InitFit.Crop(800, 1200, 1920, 1080); var c3 = InitFit.Crop(1700, 1000, 1920, 1080);
            bool ruleOk = c1 == (0, 0, 1600, 1000) && c3 == (0, 0, 1700, 1000) && c2.W == 800 && c2.H == 450 && c2.Y == 375;
            var plain = FitImage(File.ReadAllBytes(imagePath), 64, 36);
            var noisy = WithNoise(plain, new NoiseSettings(0.5, 4, 0, 1, false), 7);
            byte[] a1 = new byte[64 * 36 * 4], a2 = new byte[64 * 36 * 4];
            new FormatConvertedBitmap(plain, PixelFormats.Bgra32, null, 0).CopyPixels(a1, 64 * 4, 0);
            new FormatConvertedBitmap(noisy, PixelFormats.Bgra32, null, 0).CopyPixels(a2, 64 * 4, 0);
            int changedTop = 0, changedBottom = 0;
            for (int i = 0; i < a1.Length; i += 4) if (Math.Abs(a1[i] - a2[i]) + Math.Abs(a1[i + 1] - a2[i + 1]) + Math.Abs(a1[i + 2] - a2[i + 2]) > 6) { if (i < a1.Length / 2) changedTop++; else changedBottom++; }
            bool noiseOk = changedTop > 400 && changedBottom > 400;
            what += $" | Rauschen oben/unten {changedTop}/{changedBottom} px";
            bool ok = noiseOk && p.ContainsKey("initimage") && w == sw && h == sh && fit.PixelWidth == w && fit.PixelHeight == h && what.Contains(Path.GetFileName(imagePath)) && ruleOk;
            return $"Bild {a:0.00}:1 → Ausgabe {w}×{h} (Szene), Init {fit.PixelWidth}×{fit.PixelHeight}, {InitFit.Describe(800, 1200, 1920, 1080)}, „{what}“{(ok ? "" : " FEHLER")}";
        }
        catch (Exception ex) { return "FEHLER " + ex.Message; }
        finally
        {
            _s.InitFromFile = fromFile; _s.UseInitImage = init; _s.InitFile = file;
            _suppress = true; InitCheck.IsChecked = chk; InitSourceCombo.SelectedIndex = idx; _suppress = false;
        }
    }
}
