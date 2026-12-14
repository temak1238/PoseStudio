using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PoseStudio.Swarm;

/// <summary>Regional Prompt: bei mehreren Figuren je Figur ein einklappbarer Abschnitt mit Charakter, Prompt und Nachbessern.</summary>
public partial class SwarmWindow
{
    private int? _dexFigure;   // AnimaDex-Auswahl geht an diese Figur (null = Haupt-Charakter)
    private string _figuresKey = "";

    /// <summary>Bereiche der Figuren in einem Bild dieser Größe (von links nach rechts), leer bei nur einer Figur.</summary>
    internal List<FigureRegions.Region> SceneRegions(int w, int h)
    {
        int n = _scene.FigureCount;
        if (n < 2) return new();
        var map = _scene.RenderControl(w, h, true);
        var px = new int[w * h];
        new FormatConvertedBitmap(map, PixelFormats.Bgra32, null, 0).CopyPixels(px, w * 4, 0);
        return FigureRegions.Detect(px, w, h, n);
    }

    private string CurrentFamily => FindModel(_s.Model)?.Family ?? "";

    /// <summary>Abschnitte neu aufbauen (nach Öffnen, Profilwechsel, Aktivieren des Fensters – Figuren können sich geändert haben).</summary>
    private void BuildFiguresPanel(bool force = false)
    {
        var panel = FiguresPanel;
        int n = _scene.FigureCount;
        List<FigureRegions.Region> regions;
        try
        {
            double aspect = _scene.PreviewAspect;
            int w = 320, h = Math.Max(64, (int)Math.Round(320 / aspect));
            regions = n >= 2 ? SceneRegions(w, h) : new();
        }
        catch { regions = new(); }
        string[] views;
        try { views = _scene.FigureViews(); } catch { views = Array.Empty<string>(); }
        string key = $"{n}|{string.Join(",", regions.Select(r => r.Figure))}|{CurrentFamily}|{_s.Regional}|{_s.SameCharacter}|{_s.SheetViews}|{string.Join(",", views)}";
        if (!force && key == _figuresKey && panel.Children.Count > 0) return;
        _figuresKey = key;
        panel.Children.Clear();
        panel.Visibility = n >= 2 ? Visibility.Visible : Visibility.Collapsed;
        if (n < 2) return;

        var on = new CheckBox { Content = "Prompt je Figur (Regional Prompt)", IsChecked = _s.Regional, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
        on.Click += (_, _) => { _s.Regional = on.IsChecked == true; BuildFiguresPanel(true); };
        panel.Children.Add(on);
        if (_s.Regional)
        {
            var modes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
            var diff = new RadioButton { Content = "Verschiedene Charaktere", GroupName = "FigMode", IsChecked = !_s.SameCharacter, Margin = new Thickness(0, 0, 14, 0) };
            var same = new RadioButton { Content = "Gleicher Charakter (Character Sheet)", GroupName = "FigMode", IsChecked = _s.SameCharacter,
                                         ToolTip = "Alle Figuren sind derselbe Charakter in verschiedenen Posen – Charakter und Aussehen oben eintragen, je Figur nur Ansicht und Zusatz." };
            diff.Click += (_, _) => { _s.SameCharacter = false; BuildFiguresPanel(true); };
            same.Click += (_, _) => { _s.SameCharacter = true; BuildFiguresPanel(true); };
            modes.Children.Add(diff); modes.Children.Add(same);
            panel.Children.Add(modes);
        }
        bool sentences = FigureRegions.ModeFor(CurrentFamily) == FigureRegions.Mode.Sentences;
        var hint = new TextBlock
        {
            FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4),
            Text = sentences
                ? "Anima: wird als Ortssätze an den Prompt gehängt („On the left: …“). Der Prompt oben beschreibt Szene und Stil."
                : $"SDXL: jede Figur bekommt ihren Bildbereich (<region>, Stärke {_s.RegionStrength.ToString("0.0#", CultureInfo.GetCultureInfo("de-DE"))}). Der Prompt oben beschreibt Szene und Stil.",
        };
        if (_s.Regional && _s.SameCharacter)
            hint.Text = "Character Sheet: Charakter und Aussehen oben eintragen (gilt für alle Figuren, auch Charakter-LoRAs). Pose Studio ergänzt „multiple views“"
                        + (sentences ? " und einen Satz, dass es dieselbe Figur ist; je Figur ihre Ansicht und ein optionaler Zusatz als Ortssatz." : "; je Figur ihre Ansicht und ein optionaler Zusatz als <region>.");
        else if (SwarmSettings.PersonYolo == null && _yolos.Count > 0)
            hint.Text += " Für „Nachbessern“ je Figur fehlt auf dem Server ein YOLO-Personenmodell (z. B. person_yolov8s-seg.pt in Models/yolov8)" + (sentences ? "." : " – ersatzweise <object>.");
        hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedText");
        panel.Children.Add(hint);
        if (!_s.Regional) return;
        if (_s.SameCharacter)
        {
            var auto = new CheckBox { Content = "Ansicht je Figur automatisch (von vorne / seitlich / von hinten)", IsChecked = _s.SheetViews, Margin = new Thickness(0, 0, 0, 4),
                                      ToolTip = "Aus der Drehung der Figur zur Kamera: „facing viewer“, „from side“, „from behind“." };
            auto.Click += (_, _) => { _s.SheetViews = auto.IsChecked == true; BuildFiguresPanel(true); };
            panel.Children.Add(auto);
        }

        // sichtbare Figuren von links nach rechts, dahinter die außerhalb des Bildes
        var order = regions.Select(r => r.Figure).Concat(Enumerable.Range(0, n).Where(i => regions.All(r => r.Figure != i))).ToList();
        foreach (int fi in order)
            panel.Children.Add(_s.SameCharacter ? SheetSection(fi, FigureRegions.GermanLocation(regions, fi), fi < views.Length ? views[fi] : "")
                                                : FigureSection(fi, FigureRegions.GermanLocation(regions, fi)));
        if (regions.Count < 2)
        {
            var warn = new TextBlock { Text = "Weniger als zwei Figuren im Bildausschnitt – die Prompts je Figur werden gerade nicht verwendet.", FontSize = 11, TextWrapping = TextWrapping.Wrap };
            warn.SetResourceReference(TextBlock.ForegroundProperty, "MutedText");
            panel.Children.Add(warn);
        }
    }

    /// <summary>Abschnitt im Character Sheet: nur Ansicht (automatisch) und Zusatz für diese Figur.</summary>
    private Expander SheetSection(int fi, string location, string view)
    {
        var fp = _s.FigurePromptAt(fi);
        string viewText = _s.SheetViews && view != "" ? FigureRegions.GermanView(view) : "";
        var header = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        void Head() => header.Text = $"Figur {fi + 1} ({location})" + (viewText != "" ? $" – {viewText}" : "") + (fp.SheetText.Trim() != "" ? " – " + Short(fp.SheetText.Trim(), 50) : "");
        Head();
        var ex = new Expander { Header = header, IsExpanded = fp.Open, Margin = new Thickness(0, 2, 0, 2) };
        ex.Expanded += (_, _) => fp.Open = true;
        ex.Collapsed += (_, _) => fp.Open = false;
        var body = new StackPanel { Margin = new Thickness(18, 4, 0, 6) };
        var box = new TextBox { Text = fp.SheetText, ToolTip = "Nur für diese Figur, z. B. „arms crossed, smile“ oder „holding sword“ (englische Tags)" };
        box.TextChanged += (_, _) => { fp.SheetText = box.Text; Head(); };
        var lbl = new TextBlock { Text = "Zusatz für diese Figur (Pose, Ausdruck …)" + (viewText != "" ? $" – Ansicht „{view}“ kommt automatisch dazu" : ""), FontSize = 11, Margin = new Thickness(0, 0, 0, 2) };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "MutedText");
        body.Children.Add(lbl);
        body.Children.Add(box);
        ex.Content = body;
        return ex;
    }

    private Expander FigureSection(int fi, string location)
    {
        var fp = _s.FigurePromptAt(fi);
        var header = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        void Head() => header.Text = $"Figur {fi + 1} ({location})" + (fp.IsEmpty ? " – leer" : " – " + Short(fp.Full, 60));
        Head();
        var ex = new Expander { Header = header, IsExpanded = fp.Open, Margin = new Thickness(0, 2, 0, 2) };
        ex.Expanded += (_, _) => fp.Open = true;
        ex.Collapsed += (_, _) => fp.Open = false;
        var body = new StackPanel { Margin = new Thickness(18, 4, 0, 6) };
        ex.Content = body;

        // Charakter
        var charRow = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
        var charBox = new TextBox { Text = fp.Character, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Center,
                                    ToolTip = "Charakter dieser Figur – steht vor ihrem Prompt; die Gesichts-Refiner mit „Charakter“ bekommen ihn auch (je Figur)." };
        var clear = new Button { Content = "✕", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 0, 6, 0), ToolTip = "Charakter leeren" };
        var dex = new Button { Content = "Charakter …", Width = 104, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Charakter aus AnimaDex für diese Figur suchen" };
        DockPanel.SetDock(clear, Dock.Right); DockPanel.SetDock(dex, Dock.Right);
        charRow.Children.Add(clear); charRow.Children.Add(dex);
        charRow.Children.Add(new TextBlock { Text = "Charakter", Width = 62, VerticalAlignment = VerticalAlignment.Center });
        charRow.Children.Add(charBox);
        charBox.TextChanged += (_, _) =>
        {
            fp.Character = charBox.Text;
            if (fp.CharacterTrigger != "" && !fp.Character.Contains(fp.CharacterTrigger, StringComparison.OrdinalIgnoreCase)) fp.CharacterTrigger = "";
            Head();
        };
        clear.Click += (_, _) => { charBox.Text = ""; fp.CharacterTrigger = ""; };
        dex.Click += (_, _) => { _dexFigure = fi; OpenAnimaDex(false); };
        charBox.Tag = fi;
        body.Children.Add(charRow);

        // Prompt
        var promptBox = new TextBox { Text = fp.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 52, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                                      ToolTip = "Was diese Figur ausmacht: Haare, Kleidung, Ausdruck … (englische Tags)" };
        promptBox.TextChanged += (_, _) => { fp.Text = promptBox.Text; Head(); };
        body.Children.Add(promptBox);

        // Nachbessern
        var refRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var refCheck = new CheckBox { Content = "Nachbessern", IsChecked = fp.Refine > 0, VerticalAlignment = VerticalAlignment.Center, Width = 100,
                                      ToolTip = "Nach dem Bild diese Figur in ihrem Bereich noch einmal mit ihrem eigenen Prompt zeichnen (YOLO-Personenmodell, Figuren von links gezählt) – trennt Charaktere sauberer." };
        var refSlider = new Slider { Minimum = 0.2, Maximum = 0.8, Value = fp.Refine > 0 ? fp.Refine : 0.45, SmallChange = 0.05, LargeChange = 0.1, VerticalAlignment = VerticalAlignment.Center,
                                     IsEnabled = fp.Refine > 0, ToolTip = "Kreativität: 0,3 behutsam · 0,6 zeichnet deutlich neu" };
        var refValue = new TextBlock { Width = 34, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
        var refText = new TextBox { Text = fp.RefineText, Margin = new Thickness(0, 3, 0, 0), Visibility = fp.Refine > 0 ? Visibility.Visible : Visibility.Collapsed,
                                    ToolTip = "Eigener Prompt fürs Nachbessern, z. B. mit <lora:…> des Charakters (gilt nur in diesem Bereich). Leer = Charakter + Prompt der Figur." };
        void ShowRef() => refValue.Text = refSlider.Value.ToString("0.00", CultureInfo.GetCultureInfo("de-DE"));
        ShowRef();
        refCheck.Click += (_, _) =>
        {
            bool onRef = refCheck.IsChecked == true;
            fp.Refine = onRef ? Math.Round(refSlider.Value, 2) : 0;
            refSlider.IsEnabled = onRef;
            refText.Visibility = onRef ? Visibility.Visible : Visibility.Collapsed;
        };
        refSlider.ValueChanged += (_, _) => { ShowRef(); if (refCheck.IsChecked == true) fp.Refine = Math.Round(refSlider.Value, 2); };
        refText.TextChanged += (_, _) => fp.RefineText = refText.Text;
        DockPanel.SetDock(refCheck, Dock.Left); DockPanel.SetDock(refValue, Dock.Right);
        refRow.Children.Add(refCheck); refRow.Children.Add(refValue); refRow.Children.Add(refSlider);
        var refLabel = new TextBlock { Text = "Prompt fürs Nachbessern (leer = Charakter + Prompt oben, z. B. für eine <lora:…> nur dieser Figur)", FontSize = 11,
                                       TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), Visibility = refText.Visibility };
        refLabel.SetResourceReference(TextBlock.ForegroundProperty, "MutedText");
        refCheck.Click += (_, _) => refLabel.Visibility = refText.Visibility;
        body.Children.Add(refRow);
        body.Children.Add(refLabel);
        body.Children.Add(refText);
        return ex;
    }

    /// <summary>AnimaDex-Auswahl für eine Figur übernehmen.</summary>
    private void ApplyAnimaDexToFigure(int fi, AnimaDexEntry entry, string text)
    {
        var fp = _s.FigurePromptAt(fi);
        fp.Character = text;
        fp.CharacterTrigger = entry.PromptText(false);
        BuildFiguresPanel(true);
    }

    /// <summary>Testmodus: Character Sheet einschalten (für ein Bildschirmfoto).</summary>
    internal void ShowSheetForShot() { _s.Regional = true; _s.SameCharacter = true; BuildFiguresPanel(true); }

    /// <summary>Testmodus: Bildschirmfoto mit sichtbaren Abschnitten.</summary>
    internal void ShotFigures(string file)
    {
        FiguresPanel.BringIntoView();
        UpdateLayout();
        Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
        var root = (FrameworkElement)Content;
        var rtb = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = System.IO.File.Create(file);
        enc.Save(fs);
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    /// <summary>Testmodus: Abschnitte und zusammengesetzter Prompt mit den Bereichen der Szene.</summary>
    internal string FiguresTest()
    {
        var sb = new System.Text.StringBuilder();
        BuildFiguresPanel(true);
        int sections = FiguresPanel.Children.OfType<Expander>().Count();
        sb.AppendLine($"Abschnitte je Figur: {sections} bei {_scene.FigureCount} Figuren" + (sections == _scene.FigureCount ? "" : " FEHLER"));
        var regions = SceneRegions(608, 416);
        var t = _s.CloneProfile();
        t.Prompt = "2girls, park"; t.Character = ""; t.Style = "";
        t.FigurePrompts = new();
        t.FigurePromptAt(regions[0].Figure).Character = "frieren, sousou no frieren, white hair";
        t.FigurePromptAt(regions[0].Figure).CharacterTrigger = "frieren, sousou no frieren";
        t.FigurePromptAt(regions[0].Figure).Text = "white capelet";
        t.FigurePromptAt(regions[^1].Figure).Text = "1girl, blue hair, hoodie";
        t.FigurePromptAt(regions[^1].Figure).Refine = 0.5;
        var keepYolo = SwarmSettings.PersonYolo; SwarmSettings.PersonYolo = "person_yolov8s-seg.pt";
        t.Segments = new() { new SegmentRefiner { Name = "Gesicht", Target = "yolo-face_yolov8m.pt", Prompt = "detailed face", WithCharacter = true, Creativity = 0.4 } };
        string anima = t.BuildParams("data:x", 608, 416, null, regions, "anima")["prompt"]!.ToString();
        string sdxl = t.BuildParams("data:x", 608, 416, null, regions, "stable-diffusion-xl-v1-base")["prompt"]!.ToString();
        sb.AppendLine("Anima: " + anima);
        sb.AppendLine("SDXL: " + sdxl);
        bool a = anima.StartsWith("2girls, park. On the left: frieren, sousou no frieren, white hair, white capelet. On the right: 1girl, blue hair, hoodie.")
                 && anima.Contains("<segment:yolo-face_yolov8m.pt-1,0.4,0.25> frieren, sousou no frieren, white hair, detailed face")
                 && anima.Contains("<segment:yolo-face_yolov8m.pt-2,0.4,0.25> detailed face") && anima.Contains("<segment:yolo-person_yolov8s-seg.pt-2,0.5,0.25> 1girl, blue hair, hoodie")
                 && anima.IndexOf("yolo-person") < anima.IndexOf("yolo-face");
        bool s = sdxl.Contains("<region:") && !sdxl.Contains("On the left") && sdxl.Contains("<segment:yolo-person_yolov8s-seg.pt-2,0.5,0.25> 1girl, blue hair, hoodie");
        SwarmSettings.PersonYolo = null;
        string noPerson = t.BuildParams("data:x", 608, 416, null, regions, "anima")["prompt"]!.ToString();
        s &= !noPerson.Contains("<object") && !noPerson.Contains("yolo-person");
        SwarmSettings.PersonYolo = keepYolo;
        // Character Sheet: gleicher Charakter, Ansicht + Zusatz je Figur, Gesichts-Refiner nicht aufgeteilt
        t.Regional = true; t.SameCharacter = true; t.SheetViews = true;
        t.Character = "frieren, sousou no frieren"; t.CharacterTrigger = "frieren, sousou no frieren";
        t.FigurePromptAt(regions[^1].Figure).SheetText = "arms crossed";
        var views = new string[Math.Max(regions.Max(r => r.Figure) + 1, 2)];
        for (int i = 0; i < views.Length; i++) views[i] = "facing viewer";
        views[regions[^1].Figure] = "from behind";
        string sheet = t.BuildParams("data:x", 608, 416, null, regions, "anima", views)["prompt"]!.ToString();
        var sheetP = t.BuildParams("data:x", 608, 416, null, regions, "anima", views);
        bool sh = (sheetP["negativeprompt"]?.ToString() ?? "").Contains("english text")
                  && sheet.StartsWith("frieren, sousou no frieren, 2girls, park, multiple views. The same character is shown two times, in different poses. On the left: facing viewer. On the right: from behind, arms crossed.")
                  && sheet.Contains("<segment:yolo-face_yolov8m.pt,0.4,0.25> frieren, sousou no frieren, detailed face") && !sheet.Contains("yolo-person");
        t.SheetViews = false;
        string sheetNoView = t.BuildParams("data:x", 608, 416, null, regions, "anima", views)["prompt"]!.ToString();
        sh &= sheetNoView.Contains("On the right: arms crossed.") && !sheetNoView.Contains("facing viewer");
        sb.AppendLine("Character Sheet: " + sheet);
        sb.AppendLine($"Character Sheet zusammengesetzt: {sh}" + (sh ? "" : " FEHLER"));
        t.Regional = false;
        bool off = !t.BuildParams("data:x", 608, 416, null, regions, "anima")["prompt"]!.ToString().Contains("On the left");
        sb.AppendLine($"Regional: Anima {a}, SDXL {s}, ausgeschaltet {off}" + (a && s && off ? "" : " FEHLER"));
        return sb.ToString();
    }
}
