using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PoseStudio.Swarm;

/// <summary>„▶ Video“: aus einem Ergebnisbild einen Clip erzeugen – Prompt (Bewegung), Modell, Turbo-LoRA, Größe, Länge, Ton,
/// optional ein Endbild. Baut die Parameter mit <see cref="VideoRequest"/> und reiht sie über den Rückruf ein.</summary>
public sealed class VideoWindow : Window
{
    /// <summary>Rückruf: Parameter, Beschriftung, Standbild (JPG) und ob eine LoRA benutzt wird.</summary>
    public delegate Task Submit(JsonObject p, string what, byte[] poster, bool usesLora);

    private readonly SwarmResultItem _start;
    private readonly List<SwarmModel> _models, _loras;
    private readonly VideoSettings _vs;
    private readonly string _imageModel;
    private readonly Submit _submit;
    private readonly int _imgW, _imgH;

    private readonly TextBox _prompt = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _sound = new();
    private readonly CheckBox _withSound = new() { Content = "Ton erzeugen", VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _model = new(), _lora = new(), _size = new(), _end = new();
    private readonly Slider _seconds = new() { Minimum = 1, Maximum = 15, TickFrequency = 0.5, IsSnapToTickEnabled = true, Width = 220 };
    private readonly TextBox _secondsBox = new() { Width = 48, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right,
        ToolTip = "Länge in Sekunden, z. B. 3,2. Wird auf die nächste Bildzahl gerundet, die das Modell kann." };
    private double _secs = 3;
    private bool _syncSecs;
    private readonly TextBlock _secondsText = new() { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _endHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 3, 0, 0) };
    private readonly StackPanel _soundRow = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly Image _endPreview = new() { Stretch = Stretch.Uniform };
    private string? _endFile;
    private Border _endTile = null!;
    private bool _ready;

    private static (string Label, string Text)[] Moves => VideoModels.Moves;

    public VideoWindow(SwarmResultItem start, List<SwarmResultItem> endCandidates, List<SwarmModel> videoModels, List<SwarmModel> loras,
                       VideoSettings vs, string imageModel, Submit submit)
    {
        _start = start; _models = videoModels; _loras = loras; _vs = vs; _imageModel = imageModel; _submit = submit;
        (_imgW, _imgH) = PixelSize(start.LocalPath!);
        Title = "Video erzeugen – " + Path.GetFileName(start.LocalPath);
        Width = 860; Height = 720; MinWidth = 640; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBg"); SetResourceReference(ForegroundProperty, "WindowFg");
        FontSize = 12;

        var root = new DockPanel { Margin = new Thickness(10) };

        // links: Start- und Endbild
        var left = new StackPanel { Width = 230, Margin = new Thickness(0, 0, 12, 0) };
        left.Children.Add(Label("Startbild"));
        left.Children.Add(Tile(new Image { Source = start.Image, Stretch = Stretch.Uniform }, 260));
        left.Children.Add(Label("Endbild (optional)", 10));
        _end.Items.Add(new ComboBoxItem { Content = "Kein Endbild", Tag = null });
        foreach (var c in endCandidates)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Image { Source = c.Image, Width = 36, Height = 36, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 6, 0) });
            row.Children.Add(new TextBlock { Text = c.Caption, Width = 150, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            _end.Items.Add(new ComboBoxItem { Content = row, Tag = c.LocalPath, ToolTip = c.Caption });
        }
        _end.Items.Add(new ComboBoxItem { Content = "Datei wählen …", Tag = "?" });
        _end.SelectedIndex = 0;
        _end.SelectionChanged += End_Changed;
        left.Children.Add(_end);
        _endTile = Tile(_endPreview, 170); _endTile.Visibility = Visibility.Collapsed;
        left.Children.Add(_endTile);
        _endHint.SetResourceReference(TextBlock.ForegroundProperty, "MutedText");
        left.Children.Add(_endHint);
        DockPanel.SetDock(left, Dock.Left);
        root.Children.Add(left);

        // unten: Knöpfe
        var foot = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var go = new Button { Content = "▶ Video erzeugen", Padding = new Thickness(14, 5, 14, 5), FontWeight = FontWeights.SemiBold, IsDefault = true };
        go.Click += Go_Click;
        var cancel = new Button { Content = "Schließen", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 0), IsCancel = true };
        cancel.Click += (_, _) => Close();
        DockPanel.SetDock(cancel, Dock.Right); DockPanel.SetDock(go, Dock.Right);
        foot.Children.Add(cancel); foot.Children.Add(go);
        _info.SetResourceReference(TextBlock.ForegroundProperty, "StatusText");
        foot.Children.Add(_info);
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);

        // rechts: Einstellungen
        var form = new StackPanel();
        form.Children.Add(Label("Bewegung (Prompt, am besten Englisch)"));
        _prompt.Text = vs.LastPrompt;
        _prompt.ToolTip = "Was sich bewegt: Figur, Haare, Kleidung, Kamera. Das Bild selbst muss nicht beschrieben werden, eine kurze Beschreibung hilft aber.\n"
                        + "MiniMax H3 versteht auch lange Texte und Zeitangaben („[Shot 1] …“).";
        form.Children.Add(_prompt);
        var chips = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        foreach (var (label, text) in Moves)
        {
            var b = new Button { Content = "+ " + label, Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 4, 4), ToolTip = text };
            b.Click += (_, _) => { _prompt.Text = (_prompt.Text.TrimEnd() + " " + text).Trim(); _prompt.Focus(); _prompt.CaretIndex = _prompt.Text.Length; };
            chips.Children.Add(b);
        }
        form.Children.Add(chips);

        _withSound.IsChecked = vs.WithSound;
        _withSound.Checked += (_, _) => UpdateInfo(); _withSound.Unchecked += (_, _) => UpdateInfo();
        _sound.Text = vs.Sound;
        _sound.ToolTip = "Geräusche, Musik, Sprache (Englisch), z. B. „soft breeze, rustling leaves, gentle piano music“. Leer = das Modell entscheidet.";
        var soundHead = new DockPanel();
        soundHead.Children.Add(_withSound);
        var soundLabel = new TextBlock { Text = "  –  Geräusche, Musik, Sprache (optional, Englisch)", VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
        soundLabel.SetResourceReference(TextBlock.ForegroundProperty, "MutedText");
        soundHead.Children.Add(soundLabel);
        _soundRow.Children.Add(soundHead);
        _soundRow.Children.Add(_sound);
        form.Children.Add(_soundRow);

        form.Children.Add(Grid2(("Modell", _model), ("Beschleunigung", _lora), ("Größe", _size)));
        var lenRow = new StackPanel { Orientation = Orientation.Horizontal };
        lenRow.Children.Add(_seconds); lenRow.Children.Add(_secondsBox);
        lenRow.Children.Add(new TextBlock { Text = "s", Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        lenRow.Children.Add(_secondsText);
        form.Children.Add(Grid2(("Länge", lenRow)));

        var tip = new TextBlock
        {
            Text = "Tipp: Eine einzelne Geste braucht etwa 2–3 s. Ist das Video länger, bleibt die Figur danach oft stehen – dann im Prompt sagen, "
                 + "was danach passiert („keeps waving“, „holds the pose and smiles“).",
            TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 6, 0, 0),
        };
        tip.SetResourceReference(TextBlock.ForegroundProperty, "MutedText");
        form.Children.Add(tip);
        root.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        // Auswahl füllen
        foreach (var m in _models) _model.Items.Add(new ComboBoxItem { Content = $"{Path.GetFileNameWithoutExtension(m.Name)}  ({VideoModels.FamilyOf(m)!.Label})", Tag = m });
        int sel = _models.FindIndex(m => m.Id.Equals(vs.Model, StringComparison.OrdinalIgnoreCase));
        if (sel < 0) sel = Math.Max(0, _models.FindIndex(m => VideoModels.FamilyOf(m) == VideoModels.MiniMaxH3));
        _model.SelectionChanged += (_, _) => ModelChanged();
        foreach (int s in new[] { 480, 544, 720 }) _size.Items.Add(new ComboBoxItem { Tag = s });
        _size.SelectionChanged += (_, _) => UpdateInfo();
        _lora.SelectionChanged += (_, _) => UpdateInfo();
        _seconds.ValueChanged += (_, _) => { if (!_syncSecs) SetSeconds(_seconds.Value, true); };
        _secondsBox.TextChanged += (_, _) => { if (!_syncSecs && ParseSeconds(_secondsBox.Text) is double v) SetSeconds(v, false); };
        _secondsBox.LostFocus += (_, _) => SetSeconds(_secs, true);
        _secondsBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { SetSeconds(_secs, true); _secondsBox.SelectAll(); e.Handled = true; } };
        SetSeconds(vs.Seconds, true);
        _ready = true;
        _model.SelectedIndex = sel;
        int sizeIdx = new[] { 480, 544, 720 }.ToList().IndexOf(vs.ShortSide);
        _size.SelectedIndex = sizeIdx < 0 ? 1 : sizeIdx;
        UpdateInfo();
    }

    private static double? ParseSeconds(string s) =>
        double.TryParse(s.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;

    /// <summary>Länge setzen (begrenzt auf das Modell), Schieber und Zahlenfeld abgleichen.</summary>
    private void SetSeconds(double v, bool updateBox)
    {
        _secs = Math.Round(Math.Clamp(v, _seconds.Minimum, _seconds.Maximum), 2);
        _syncSecs = true;
        try
        {
            _seconds.Value = _secs;
            if (updateBox) _secondsBox.Text = _secs.ToString("0.##");
        }
        finally { _syncSecs = false; }
        UpdateInfo();
    }

    /// <summary>Nur für Tests: Länge wie über das Zahlenfeld eingeben.</summary>
    internal void TestTypeSeconds(string text) { _secondsBox.Text = text; SetSeconds(_secs, true); }

    private SwarmModel? SelectedModel => (_model.SelectedItem as ComboBoxItem)?.Tag as SwarmModel;
    private SwarmModel? SelectedLora => (_lora.SelectedItem as ComboBoxItem)?.Tag as SwarmModel;
    private int ShortSide => (_size.SelectedItem as ComboBoxItem)?.Tag is int s ? s : 544;

    private void ModelChanged()
    {
        if (!_ready || SelectedModel is not { } m) return;
        var fam = VideoModels.FamilyOf(m) ?? VideoModels.Other;
        _lora.Items.Clear();
        _lora.Items.Add(new ComboBoxItem { Content = $"ohne ({fam.Steps} Schritte)", Tag = null });
        var auto = VideoModels.DefaultTurbo(m, _loras);
        int pick = 0;
        foreach (var l in VideoModels.LorasFor(m, _loras))
        {
            int? steps = VideoModels.TurboSteps(l.Name);
            _lora.Items.Add(new ComboBoxItem { Content = Path.GetFileNameWithoutExtension(l.Name) + (steps != null ? $"  ({steps} Schritte)" : ""), Tag = l });
            if (_vs.Lora == l.Name || (_vs.Lora == "" && l == auto)) pick = _lora.Items.Count - 1;
        }
        if (_vs.Lora == "-") pick = 0;
        _lora.SelectedIndex = pick;
        _seconds.Maximum = fam.MaxSeconds;
        SetSeconds(_secs, true);
        _soundRow.Visibility = fam.Audio ? Visibility.Visible : Visibility.Collapsed;
        UpdateInfo();
    }

    private VideoRequest? Request() => SelectedModel is { } m ? new VideoRequest
    {
        Prompt = _prompt.Text, Model = m, Lora = SelectedLora, Seconds = _secs, ShortSide = ShortSide,
        WithSound = _withSound.IsChecked == true, Sound = _sound.Text, ImageModel = _imageModel,
    } : null;

    private void UpdateInfo()
    {
        if (!_ready || Request() is not { } r) return;
        foreach (ComboBoxItem it in _size.Items)
        {
            var (w, h) = VideoRequest.SizeFor(_imgW, _imgH, (int)it.Tag, r.Family.Align);
            it.Content = $"{(int)it.Tag}p  ({w}×{h})";
        }
        var (vw, vh) = VideoRequest.SizeFor(_imgW, _imgH, ShortSide, r.Family.Align);
        _secondsText.Text = $"→ {r.Frames} Bilder bei {r.Family.Fps} fps = {r.Family.SecondsOf(r.Frames):0.00} s";
        double est = VideoRequest.EstimateSeconds(r.Family, vw, vh, r.Frames, r.Steps);
        _info.Text = $"{vw}×{vh}, {r.Steps} Schritte, CFG {r.Cfg:0.#} · geschätzt ≈ {Math.Ceiling(est / 60):0} min (RTX 3060; beim ersten Lauf eines Modells länger)";
    }

    private void End_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_end.SelectedItem is not ComboBoxItem it) return;
        if (it.Tag is "?")
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Endbild wählen", Filter = "Bilder|*.png;*.jpg;*.jpeg;*.webp|Alle Dateien|*.*" };
            if (dlg.ShowDialog(this) == true) _endFile = dlg.FileName; else { _end.SelectedIndex = 0; return; }
        }
        else _endFile = it.Tag as string;
        _endPreview.Source = null;
        _endTile.Visibility = _endFile != null ? Visibility.Visible : Visibility.Collapsed;
        if (_endFile != null)
            try { _endPreview.Source = ThumbCache.Decode(File.ReadAllBytes(_endFile), 300); } catch { }
        _endHint.Text = _endFile == null ? "" :
            "Das Endbild muss zum Startbild passen (gleicher Hintergrund, gleiche Kleidung) – sonst springt oder überblendet das Video. "
            + "Am besten mit „✎ Bearbeiten“ aus dem Startbild ableiten (nur die Figur neu zeichnen).";
    }

    private async void Go_Click(object sender, RoutedEventArgs e)
    {
        if (Request() is not { } r) return;
        if (r.Prompt.Trim() == "") { _info.Text = "Bitte beschreiben, was sich bewegen soll."; _prompt.Focus(); return; }
        var (w, h) = VideoRequest.SizeFor(_imgW, _imgH, r.ShortSide, r.Family.Align);
        JsonObject p; byte[] poster;
        try
        {
            var start = FitTo(_start.LocalPath!, w, h);
            string? end = _endFile != null ? "data:image/png;base64," + Convert.ToBase64String(Encode(FitTo(_endFile, w, h), false)) : null;
            p = r.Build("data:image/png;base64," + Convert.ToBase64String(Encode(start, false)), w, h, end);
            poster = Encode(start, true);
        }
        catch (Exception ex) { _info.Text = "Bild konnte nicht vorbereitet werden: " + ex.Message; return; }
        _vs.Model = r.Model.Id; _vs.Lora = r.Lora?.Name ?? "-"; _vs.Seconds = _secs; _vs.ShortSide = r.ShortSide;
        _vs.Sound = _sound.Text; _vs.WithSound = r.WithSound; _vs.LastPrompt = _prompt.Text;
        await _submit(p, r.Describe(w, h, _endFile != null), poster, r.Lora != null);
        Close();
    }

    // ------------------------------------------------------------------ Hilfen

    /// <summary>Bild auf w×h bringen: füllend skaliert, Überstand mittig abgeschnitten.</summary>
    internal static BitmapSource FitTo(string path, int w, int h)
    {
        var src = ThumbCache.Decode(File.ReadAllBytes(path), 0);
        double scale = Math.Max(w / (double)src.PixelWidth, h / (double)src.PixelHeight);
        double dw = src.PixelWidth * scale, dh = src.PixelHeight * scale;
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        using (var dc = dv.RenderOpen()) dc.DrawImage(src, new Rect((w - dw) / 2, (h - dh) / 2, dw, dh));
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    internal static byte[] Encode(BitmapSource bmp, bool jpeg)
    {
        BitmapEncoder enc = jpeg ? new JpegBitmapEncoder { QualityLevel = 90 } : new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static (int W, int H) PixelSize(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var f = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            return (f.PixelWidth, f.PixelHeight);
        }
        catch { return (832, 1216); }
    }

    private static TextBlock Label(string text, double top = 0)
    {
        var t = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 3) };
        return t;
    }

    private static Border Tile(UIElement child, double height)
    {
        var b = new Border { Height = height, Margin = new Thickness(0, 2, 0, 0), Child = child };
        b.SetResourceReference(Border.BackgroundProperty, "TileBg");
        return b;
    }

    private static Grid Grid2(params (string Label, FrameworkElement Ctl)[] rows)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < rows.Length; i++)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = rows[i].Label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 8, 4) };
            Grid.SetRow(l, i); g.Children.Add(l);
            rows[i].Ctl.Margin = new Thickness(0, 3, 0, 3);
            Grid.SetRow(rows[i].Ctl, i); Grid.SetColumn(rows[i].Ctl, 1); g.Children.Add(rows[i].Ctl);
        }
        return g;
    }

    // ------------------------------------------------------------------ Testmodus

    internal void TestSet(string prompt, double seconds, int shortSide, int endIndex = 0)
    {
        _prompt.Text = prompt; SetSeconds(seconds, true);
        _size.SelectedIndex = Math.Max(0, new[] { 480, 544, 720 }.ToList().IndexOf(shortSide));
        _end.SelectedIndex = endIndex;
    }

    internal Task TestGo() { Go_Click(this, new RoutedEventArgs()); return Task.Delay(300); }

    internal string TestState() => $"Modell={SelectedModel?.Name}, LoRA={SelectedLora?.Name ?? "ohne"}, Größe={ShortSide}, Länge={_secs}, Info={_info.Text}";
}
