using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PoseStudio.Swarm;

/// <summary>Was das SwarmUI-Fenster vom Hauptfenster braucht.</summary>
public interface ISwarmScene
{
    /// <summary>Seitenverhältnis der Vorschau (Breite/Höhe).</summary>
    double PreviewAspect { get; }
    /// <summary>Szene rendern; look = -1 wie im Hauptfenster, 0 Normal, 1 Cel, 2 2D flach, 3 Strichzeichnung.</summary>
    BitmapSource RenderInit(int w, int h, int look, NoiseSettings? noise = null);
    BitmapSource RenderControl(int w, int h, bool regions);
    /// <summary>Anzahl der Figuren in der Szene (Regional Prompt ab zwei).</summary>
    int FigureCount => 1;
    /// <summary>Ansicht je Figur von der Kamera aus („facing viewer“, „from side“, „from behind“), Index = Figur.</summary>
    string[] FigureViews() => Array.Empty<string>();
    void UseAsReference(string path);
    /// <summary>Referenzfoto der aktiven Figur (Pfad) oder null.</summary>
    string? ReferenceImagePath { get; }
    /// <summary>Export-Ordner des Hauptfensters (SwarmUI-Ergebnisse landen im Unterordner „SwarmUI“).</summary>
    string ExportFolder { get; }
    /// <summary>Einstellungen jetzt speichern (z. B. nach Änderungen an den Refinern), damit bei Absturz nichts verloren geht.</summary>
    void SaveSettingsNow() { }
}

/// <summary>Ein Ergebnis (oder Platzhalter während der Generierung).</summary>
public sealed class SwarmResultItem : INotifyPropertyChanged
{
    private ImageSource? _image; private string _caption = ""; private bool _done;
    public ImageSource? Image { get => _image; set { _image = value; Changed(nameof(Image)); } }
    public string Caption { get => _caption; set { _caption = value; Changed(nameof(Caption)); } }
    public bool Done { get => _done; set { _done = value; Changed(nameof(Done)); } }
    private string? _localPath;
    public string? LocalPath { get => _localPath; set { _localPath = value; Changed(nameof(IsVideo)); Changed(nameof(IsImage)); Changed(nameof(VideoMark)); } }
    /// <summary>Ergebnis ist ein Video (mp4/webm/gif): Kachel zeigt das Standbild mit ▶, Bildaktionen sind aus.</summary>
    public bool IsVideo => ResultStore.IsVideo(_localPath);
    public bool IsImage => _localPath != null && !IsVideo;
    public Visibility VideoMark => IsVideo ? Visibility.Visible : Visibility.Collapsed;
    private JsonObject? _sent;
    /// <summary>Gesendete Parameter. Bei geladenen Ergebnissen nicht im Speicher gehalten (mit eingebetteten Bildern oft Megabytes je Bild),
    /// sondern bei Bedarf aus der Begleitdatei gelesen.</summary>
    public JsonObject? Sent { get => _sent ?? (SentInFile && LocalPath != null ? ResultStore.ReadSent(LocalPath) : null); set => _sent = value; }
    public bool SentInFile { get; set; }
    /// <summary>Vorschaubild wird gerade geladen bzw. wurde schon angefordert.</summary>
    public bool ImageRequested { get; set; }
    public long Seed { get; set; } = -1;
    private string? _serverPath; private bool _starred;
    /// <summary>Pfad in SwarmUI (für den Stern); fehlt bei Ergebnissen vor 0.22.11.</summary>
    public string? ServerPath { get => _serverPath; set { _serverPath = value; Changed(nameof(CanStar)); } }
    public bool Starred { get => _starred; set { _starred = value; Changed(nameof(Starred)); Changed(nameof(StarText)); } }
    public bool CanStar => ServerPath != null;
    public string StarText => Starred ? "★ Stern" : "☆ Stern";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public partial class SwarmWindow : Window
{
    private readonly SwarmSettings _s;
    private readonly ISwarmScene _scene;
    private SwarmClient? _client;
    private CancellationTokenSource? _cts;
    private List<SwarmModel> _models = new(), _loras = new(), _cns = new();
    private readonly ObservableCollection<SwarmLora> _selectedLoras = new();
    private readonly ObservableCollection<SwarmResultItem> _results = new();
    private bool _suppress;
    private static readonly string[] LookNames = { "Wie im Hauptfenster", "Normal (3D)", "Cel-Shading", "2D flach", "Strichzeichnung" };
    /// <summary>Nur für Tests: anderer Ordner für Ergebnisse und Liste.</summary>
    internal static string? OutputOverride;
    /// <summary>Ordner für Bilder, Begleitdateien und Liste: Unterordner „SwarmUI“ im Export-Ordner (beim Öffnen festgelegt).</summary>
    public string OutputFolder { get; }
    public static string FolderFor(string? exportFolder) => Path.Combine(
        string.IsNullOrWhiteSpace(exportFolder) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "PoseStudio") : exportFolder.Trim(), "SwarmUI");
    private static string LegacyFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PoseStudio", "SwarmOutput");

    /// <summary>Ergebnisse aus dem alten Ordner (%LOCALAPPDATA%\PoseStudio\SwarmOutput, bis 0.21.3) in den neuen verschieben –
    /// nur wenn der neue noch keine Liste hat. Vorhandene Dateien im Ziel werden nicht überschrieben.</summary>
    public static string? MigrateLegacy(string target)
    {
        try
        {
            if (!Directory.Exists(LegacyFolder) || File.Exists(Path.Combine(target, "results.json"))) return null;
            Directory.CreateDirectory(target);
            int moved = 0;
            foreach (var f in Directory.GetFiles(LegacyFolder))
            {
                string dst = Path.Combine(target, Path.GetFileName(f));
                if (File.Exists(dst)) continue;
                File.Move(f, dst); moved++;
            }
            if (Directory.GetFileSystemEntries(LegacyFolder).Length == 0) Directory.Delete(LegacyFolder);
            return moved > 0 ? $"{moved} Datei(en) aus dem alten Ergebnisordner nach {target} verschoben." : null;
        }
        catch (Exception ex) { return "Alte Ergebnisse konnten nicht verschoben werden: " + ex.Message; }
    }

    internal void ShowStatus(string text) => StatusText.Text = text;

    /// <summary>Nur für Tests: fertiges Ergebnis hinzufügen (wie nach einer Generierung).</summary>
    internal void AddResultForTest(string path, string caption, long seed, JsonObject sent)
    {
        var item = new SwarmResultItem { LocalPath = path, Caption = caption, Seed = seed, Sent = sent, ServerPath = "View/local/raw/test.png", Starred = true, Done = true, Image = ThumbCache.Decode(File.ReadAllBytes(path), 200) };
        _results.Insert(0, item); SaveResult(item); SaveResultIndex();
    }
    /// <summary>Testmodus: Bildfenster mit zwei Bildern öffnen, per Pfeil weiterblättern.</summary>
    internal string TestViewer(string img1, string img2)
    {
        var items = new List<SwarmResultItem>
        {
            new() { LocalPath = img1, Caption = "eins", Done = true },
            new() { LocalPath = img2, Caption = "zwei", Done = true },
        };
        var w = ShowViewer(items, 0);
        try
        {
            string t0 = w.Title;
            var buttons = ((Grid)((DockPanel)w.Content).Children[1]).Children.OfType<Button>().ToList();
            string vis0 = $"{buttons[0].Visibility}/{buttons[1].Visibility}";
            buttons[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            string t1 = w.Title, vis1 = $"{buttons[0].Visibility}/{buttons[1].Visibility}";
            bool ok = t0.Contains("(1 / 2)") && t1.Contains("(2 / 2)") && vis0 == "Hidden/Visible" && vis1 == "Visible/Hidden";
            return $"{t0} [{vis0}] → {t1} [{vis1}]{(ok ? "" : " FEHLER")}";
        }
        finally { w.Close(); }
    }

    /// <summary>Gruppen hier etwas schmaler als im Hauptfenster; auf dem aktuellen Design-Stil aufbauen (auch nach dem Umschalten).</summary>
    private void ApplyGroupStyle()
    {
        var s = new Style(typeof(GroupBox), Application.Current.TryFindResource(typeof(GroupBox)) as Style);
        s.Setters.Add(new Setter(MarginProperty, new Thickness(0, 4, 0, 4)));
        s.Setters.Add(new Setter(PaddingProperty, new Thickness(6, 4, 6, 4)));
        Resources[typeof(GroupBox)] = s;
    }

    // ------------------------------------------------------------------ AnimaDex (Charakter- und Künstler-Finder)

    private AnimaDexWindow? _dex;

    private void AnimaDexChars_Click(object sender, RoutedEventArgs e) { _dexFigure = null; OpenAnimaDex(false); }
    private void AnimaDexArtists_Click(object sender, RoutedEventArgs e) => OpenAnimaDex(true);

    private void OpenAnimaDex(bool artists)
    {
        if (_dex is { IsLoaded: true }) { _dex.Activate(); return; }
        _dex = new AnimaDexWindow(_s, ApplyAnimaDex, artists);
        _dex.ShowFree(this);
    }

    /// <summary>AnimaDex-Auswahl übernehmen: Charakter bzw. Stil wird ersetzt (nicht in den Prompt eingefügt).</summary>
    private void ApplyAnimaDex(AnimaDexEntry entry, string text)
    {
        if (entry.IsArtist) { StyleBox.Text = text; _s.Style = text; }
        else if (_dexFigure is int fi) ApplyAnimaDexToFigure(fi, entry, text);
        else { _s.CharacterTags = entry.Tags.Select(AnimaDexClient.EscapeParens).ToList(); _s.CharacterTrigger = entry.PromptText(false); _s.Character = text; CharacterBox.Text = text; BuildCharacterChips(); }
    }

    private void CharacterClear_Click(object sender, RoutedEventArgs e) { _s.Character = ""; _s.CharacterTrigger = ""; _s.CharacterTags = new(); CharacterBox.Text = ""; BuildCharacterChips(); }
    private void StyleClear_Click(object sender, RoutedEventArgs e) { StyleBox.Text = ""; _s.Style = ""; }

    /// <summary>Text an der Cursorstelle des Prompts einfügen (ohne Cursor bzw. Cursor am Ende/im Refine-Teil: am Anfang), mit Kommas abgetrennt.</summary>
    private void InsertIntoPrompt(string text)
    {
        int pos = AnimaDexClient.SmartInsertPos(PromptBox.Text, _promptCaretKnown ? PromptBox.CaretIndex : 0);
        var (t, caret) = AnimaDexClient.InsertIntoPrompt(PromptBox.Text, pos, text);
        PromptBox.Text = t;
        PromptBox.CaretIndex = caret;
        _promptCaretKnown = true;
    }

    private bool _promptCaretKnown;

    internal int ResultCount => _results.Count;
    internal (string Caption, long Seed, bool HasSent, string? Server, bool Starred) FirstResult => (_results[0].Caption, _results[0].Seed, _results[0].Sent != null, _results[0].ServerPath, _results[0].Starred);

    public SwarmWindow(SwarmSettings settings, ISwarmScene scene)
    {
        InitializeComponent();
        ApplyGroupStyle();
        PromptBox.GotKeyboardFocus += (_, _) => _promptCaretKnown = true;
        // Init-Image- und ControlNet-Einstellungen nur zeigen, wenn sie aktiv sind
        void ShowDetails(object? s = null, RoutedEventArgs? e = null)
        {
            InitDetails.Visibility = InitCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            CnDetails.Visibility = CnCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
        InitCheck.Checked += ShowDetails; InitCheck.Unchecked += ShowDetails;
        CnCheck.Checked += ShowDetails; CnCheck.Unchecked += ShowDetails;
        ShowDetails();
        Theme.Changed += ApplyGroupStyle;
        Closed += (_, _) => Theme.Changed -= ApplyGroupStyle;
        // nie größer als der Bildschirm (sonst liegt „Generieren“ außerhalb)
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(Width, wa.Width - 20); Height = Math.Min(Height, wa.Height - 20);
        Left = wa.Left + (wa.Width - Width) / 2; Top = wa.Top + (wa.Height - Height) / 2;
        WindowStartupLocation = WindowStartupLocation.Manual;
        _s = settings; _scene = scene;
        OutputFolder = OutputOverride ?? FolderFor(scene.ExportFolder);
        LookCombo.ItemsSource = LookNames;
        SideCombo.ItemsSource = new[] { "1024", "1152", "1280", "1408", "1536" };
        CnKindCombo.ItemsSource = new[] { "3D-Pose (anima_3dpose)", "Regionen (anima_regional)" }.Concat(SwarmSettings.ImageControlKinds.Select(k => "Bild: " + k.Name)).ToList();
        _selectedLoras.CollectionChanged += (_, _) => BuildLoraRows();
        ResultList.ItemsSource = _shown;
        _results.CollectionChanged += SyncShown;
        Perf("Fenster: Aufbau");
        _ = LoadResultsAsync();
        _s.TakeSegmentsFromPrompt();   // alte Prompts mit <segment:…> in Refiner-Zeilen umwandeln
        ShowSettings(); Perf("Fenster: Einstellungen gezeigt");
        RefreshProfiles();
        PromptUndoHost.Content = _promptUndo = new UndoButtons(PromptBox);
        HookSegmentAutosave();
        Loaded += async (_, _) => await ConnectAsync();
        // erst nach ShowSettings anhängen (sonst feuert der Handler beim Füllen)
        CnKindCombo.SelectionChanged += CnKind_Changed;
        Activated += (_, _) => { ShowCnImage(); UpdateSizeText(); BuildFiguresPanel(); };   // Format der Szene kann sich im Hauptfenster geändert haben
        Closing += (_, e) =>
        {
            if (_running || _queue.Count > 0)
            {
                string state = (_running ? "1 läuft" : "") + (_queue.Count > 0 ? (_running ? ", " : "") + $"{_queue.Count} warten" : "");
                if (MessageBox.Show(this, $"Es sind noch Aufträge offen ({state}).\n\nFenster schließen und die Aufträge abbrechen?", "SwarmUI",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) { e.Cancel = true; return; }
            }
            _queue.Clear();
            ReadUi(); _cts?.Cancel();
        };
    }

    // ------------------------------------------------------------------ Einstellungen ↔ Oberfläche

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static double PD(string s, double fallback) => double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private void ShowSettings()
    {
        _suppress = true;
        _s.MigrateTriggers();   // alter gemeinsamer Trigger-Haken → je LoRA
        UrlBox.Text = _s.Url;
        PromptBox.Text = _s.Prompt;
        CharacterBox.Text = _s.Character;
        StyleBox.Text = _s.Style;
        BuildSegmentRows();
        BuildCharacterChips();
        BuildFiguresPanel(true);
        SetupTagSuggest();
        NegativeBox.Text = _s.Negative;
        PromptsOnlyCheck.IsChecked = _s.HistoryPromptsOnly;
        LookCombo.SelectedIndex = Math.Clamp(_s.Look + 1, 0, LookNames.Length - 1);
        InitCheck.IsChecked = _s.UseInitImage;
        InitSourceCombo.SelectedIndex = _s.InitFromFile ? 1 : 0;
        ShowInitFile();
        CreativitySlider.Value = _s.Creativity;
        NoiseSlider.Value = _s.InitNoise;
        NoiseGrainSlider.Value = Math.Clamp(_s.InitNoiseGrain, 1, 64);
        FileNoiseSlider.Value = _s.InitFileNoise;
        FileNoiseGrainSlider.Value = Math.Clamp(_s.InitFileNoiseGrain, 1, 64);
        NoiseFloorSlider.Value = _s.FloorNoise;
        NoiseFloorGrainSlider.Value = Math.Clamp(_s.InitNoiseFloorGrain, 1, 64);
        NoiseMonoCheck.IsChecked = _s.InitNoiseMono;
        SideCombo.Text = _s.SideLength.ToString(CultureInfo.InvariantCulture);
        CountBox.Text = _s.Count.ToString(CultureInfo.InvariantCulture);
        SeedBox.Text = _s.Seed.ToString(CultureInfo.InvariantCulture);
        StepsBox.Text = _s.Steps.ToString(CultureInfo.InvariantCulture);
        CfgBox.Text = F(_s.Cfg);
        SamplerCombo.Text = _s.Sampler;
        SchedulerCombo.Text = _s.Scheduler;
        VaeCombo.Text = _s.Vae;
        CnCheck.IsChecked = _s.UseControlNet;
        CnKindCombo.SelectedIndex = _s.ControlFromImage ? 2 + Math.Clamp(_s.ImageControlKind, 0, SwarmSettings.ImageControlKinds.Length - 1) : _s.ControlRegions ? 1 : 0;
        ShowCnImage();
        CnModelCombo.Text = _s.ControlModel;
        CnStrengthBox.Text = F(_s.ControlStrength); CnStartBox.Text = F(_s.ControlStart); CnEndBox.Text = F(_s.ControlEnd);
        RefControlBox.Text = F(_s.RefinerControl); RefUpscaleBox.Text = F(_s.RefinerUpscale);
        RefUpscaleMethodCombo.Text = _s.RefinerUpscaleMethod; RefMethodCombo.Text = _s.RefinerMethod;
        FillRefModelCombo();
        RefStepsBox.Text = _s.RefinerSteps.ToString(CultureInfo.InvariantCulture); RefCfgBox.Text = F(_s.RefinerCfg); RefTilingCheck.IsChecked = _s.RefinerTiling; RefTurboCheck.IsChecked = _s.RefineTurboAuto;
        var loras = _s.Loras.Select(l => l.Clone()).ToList();   // erst kopieren: Clear() löst BuildLoraRows aus
        _selectedLoras.Clear();
        foreach (var l in loras) _selectedLoras.Add(l);
        _suppress = false;
        ShowModel();
        UpdateSizeText();
        BaseText.Text = _s.Base is { Count: > 0 } b
            ? $"Übernommene weitere Einstellungen: {b.Count} ({string.Join(", ", b.Select(x => x.Key).Take(8))}{(b.Count > 8 ? " …" : "")})"
            : "Keine weiteren Einstellungen übernommen (SwarmUI-Standardwerte).";
    }

    private void ReadUi()
    {
        _s.Url = UrlBox.Text.Trim();
        _s.Prompt = PromptBox.Text;
        _s.Character = CharacterBox.Text;
        _s.Style = StyleBox.Text;
        _s.CharacterEdited();   // von Hand ein anderer Charakter?
        if (_s.TakeSegmentsFromPrompt(true)) { PromptBox.Text = _s.Prompt; BuildSegmentRows(); }   // eingefügte <segment:…> werden zu Refinern
        _s.Negative = NegativeBox.Text;
        _s.HistoryPromptsOnly = PromptsOnlyCheck.IsChecked == true;
        _s.Look = LookCombo.SelectedIndex - 1;
        _s.UseInitImage = InitCheck.IsChecked == true;
        _s.Creativity = CreativitySlider.Value;
        _s.InitNoise = NoiseSlider.Value;
        _s.InitNoiseGrain = (int)NoiseGrainSlider.Value;
        _s.InitFileNoise = FileNoiseSlider.Value;
        _s.InitFileNoiseGrain = (int)FileNoiseGrainSlider.Value;
        _s.InitNoiseFloor = NoiseFloorSlider.Value;
        _s.InitNoiseFloorGrain = (int)NoiseFloorGrainSlider.Value;
        _s.InitNoiseMono = NoiseMonoCheck.IsChecked == true;
        _s.SideLength = Math.Clamp((int)PD(SideCombo.Text, _s.SideLength), 256, 4096);
        _s.Count = Math.Clamp((int)PD(CountBox.Text, _s.Count), 1, 16);
        _s.Seed = long.TryParse(SeedBox.Text.Trim(), out var seed) ? seed : -1;
        _s.Steps = Math.Max(0, (int)PD(StepsBox.Text, 0));
        _s.Cfg = Math.Max(0, PD(CfgBox.Text, 0));
        _s.Sampler = SamplerCombo.Text.Trim(); _s.Scheduler = SchedulerCombo.Text.Trim(); _s.Vae = VaeCombo.Text.Trim();
        _s.UseControlNet = CnCheck.IsChecked == true;
        int cnKind = Math.Max(0, CnKindCombo.SelectedIndex);
        _s.ControlRegions = cnKind == 1;
        _s.ControlFromImage = cnKind >= 2;
        if (cnKind >= 2) _s.ImageControlKind = cnKind - 2;
        _s.ControlModel = CnModelCombo.Text.Trim();
        _s.ControlStrength = PD(CnStrengthBox.Text, 1); _s.ControlStart = PD(CnStartBox.Text, 0); _s.ControlEnd = PD(CnEndBox.Text, 1);
        _s.RefinerControl = PD(RefControlBox.Text, 0.1); _s.RefinerUpscale = PD(RefUpscaleBox.Text, 2);
        _s.RefinerUpscaleMethod = RefUpscaleMethodCombo.Text.Trim(); _s.RefinerMethod = RefMethodCombo.Text.Trim();
        _s.RefinerModel = RefModelCombo.SelectedIndex > 0 && RefModelCombo.SelectedItem is string rm ? rm : "";
        _s.RefinerSteps = Math.Max(0, (int)PD(RefStepsBox.Text, 0)); _s.RefinerCfg = Math.Max(0, PD(RefCfgBox.Text, 0)); _s.RefinerTiling = RefTilingCheck.IsChecked == true; _s.RefineTurboAuto = RefTurboCheck.IsChecked == true;
        _s.Loras = _selectedLoras.Select(l => l.Clone()).ToList();
    }

    private void UpdateSizeText()
    {
        int side = Math.Clamp((int)PD(SideCombo.Text, _s.SideLength), 256, 4096);
        var probe = new SwarmSettings { SideLength = side };
        var (w, h) = probe.SizeFor(_scene.PreviewAspect);
        SizeText.Text = $"→ {w} × {h} px";
        UpdateInitHint();   // Hinweis „passt / wird zugeschnitten“ zur neuen Größe (ohne Dateizugriff)
    }

    private void Side_Changed(object sender, RoutedEventArgs e) { if (!_suppress) Dispatcher.BeginInvoke(UpdateSizeText); }

    private SwarmModel? FindModel(string name) => string.IsNullOrWhiteSpace(name) ? null
        : _models.FirstOrDefault(x => x.Id.Equals(name, StringComparison.OrdinalIgnoreCase) || x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                      || Path.GetFileNameWithoutExtension(x.Name).Equals(name, StringComparison.OrdinalIgnoreCase));

    private void ShowModel()
    {
        var m = FindModel(_s.Model);
        ModelText.Text = string.IsNullOrWhiteSpace(_s.Model) ? "(Standardmodell von SwarmUI)" : m != null ? Path.GetFileNameWithoutExtension(m.Name) : _s.Model;
        if (m != null && m.Family != "") ModelText.Text += $"  ({SwarmModel.FamilyLabel(m.Family)})";
        ModelImage.Source = null;
        if (m?.PreviewUrl != null) _ = SetImageAsync(ModelImage, m.PreviewUrl);
        ShowBlocks(m);
        UpdateCnList();
        if (IsLoaded) BuildFiguresPanel();
    }

    /// <summary>ControlNet-Liste auf die Familie des gewählten Modells beschränken und einen Hinweis zeigen, wenn nichts passt.</summary>
    private void UpdateCnList()
    {
        if (_cns.Count == 0 && _models.Count == 0) { CnFamilyText.Visibility = Visibility.Collapsed; return; }
        string family = FindModel(_s.Model)?.Family ?? "";
        var fitting = family == "" ? _cns : _cns.Where(c => c.Family == family).ToList();
        KeepText(CnModelCombo, fitting.Select(c => c.Id).ToList());
        string cur = CnModelCombo.Text.Trim();
        var curCn = _cns.FirstOrDefault(c => c.Id.Equals(cur, StringComparison.OrdinalIgnoreCase) || c.Name.Equals(cur, StringComparison.OrdinalIgnoreCase));
        string label = SwarmModel.FamilyLabel(family);
        string hint = "";
        if (family != "" && fitting.Count == 0)
            hint = $"Für {label} ist in SwarmUI kein ControlNet installiert. Pose Studio ist vorbereitet: ein ControlNet dieser Familie (für SDXL/Illustrious z. B. ein Union-Modell wie „controlnet-union-sdxl-1.0 promax“ oder ein OpenPose-/Depth-/Lineart-Modell für SDXL) "
                 + "in SwarmUI unter Models/controlnet ablegen und neu verbinden – dann erscheint es hier und wird für die „Bild: …“-Arten vorgeschlagen. „3D-Pose“ (anima_3dpose) gibt es nur für Anima.";
        else if (family != "" && curCn != null && curCn.Family != family)
            hint = $"„{curCn.Id}“ gehört zu {SwarmModel.FamilyLabel(curCn.Family)} und passt nicht zum gewählten Modell ({label}).";
        CnFamilyText.Text = hint;
        CnFamilyText.Visibility = hint == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    private static async Task SetImageAsync(Image target, string url) => target.Source = await ThumbCache.LoadAsync(url, 112);

    // ------------------------------------------------------------------ Verbindung, Listen

    private async void Connect_Click(object sender, RoutedEventArgs e) => await ConnectAsync();

    /// <summary>Hinweis unter dem Modell bei Anima-Modellen mit 40/52 Blöcken (beim Server ausgelesen).</summary>
    private void ShowBlocks(SwarmModel? m)
    {
        BlocksText.Visibility = Visibility.Collapsed;
        if (m == null || !AnimaBlocks.IsAnima(m)) return;
        var client = _client;
        int b = AnimaBlocks.Of(m, _s.ModelBlocks, client == null ? null : client.Detected);
        string info = AnimaBlocks.Info(b, client?.Detected(m) != null || _s.ModelBlocks.ContainsKey(m.Id));
        BlocksText.Text = info;
        BlocksText.Visibility = info == "" ? Visibility.Collapsed : Visibility.Visible;
        // noch nicht beim Server abgefragt: im Hintergrund auslesen, dann Anzeige erneuern
        if (client != null && !client.BlocksQueried(m))
            _ = client.DetectBlocksAsync(m.Name).ContinueWith(_ => Dispatcher.BeginInvoke(() => { if (FindModel(_s.Model) == m) ShowBlocks(m); }));
    }

    /// <summary>Testmodus --theme-shot: ein 40-Block-Modell zeigen (nur im Speicher). Liefert den Text der Auswahl.</summary>
    internal async Task<string> ShowBlocksForShotAsync()
    {
        for (int i = 0; i < 40 && _models.Count == 0; i++) await Task.Delay(250);
        var m = _models.FirstOrDefault(x => x.Name.Contains("Valkyr", StringComparison.OrdinalIgnoreCase)) ?? _models.FirstOrDefault(x => AnimaBlocks.Guess(x.Name) == 40);
        if (m == null) return "kein 40-Block-Modell auf dem Server";
        _s.ModelBlocks.Remove(m.Id);
        _s.Model = m.Id; ShowModel();
        if (_client != null) await _client.DetectBlocksAsync(m.Name);
        ShowBlocks(m);
        ModelImage.BringIntoView();
        return $"{m.Id}: {BlocksText.Text}";
    }


    /// <summary>SwarmUI die Modell-Ordner neu einlesen lassen (neue LoRAs/Modelle auf der Platte erscheinen sonst erst nach Neustart/Refresh in SwarmUI).</summary>
    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        ReadUi();
        _client ??= new SwarmClient(_s.Url);
        int before = _loras.Count;
        ServerText.Text = "SwarmUI liest Modelle und LoRAs neu ein …";
        try { await _client.TriggerRefreshAsync(); }
        catch (Exception ex) { ServerText.Text = "Neu einlesen fehlgeschlagen: " + ex.Message; return; }
        await ConnectAsync();
        if (before > 0 && _loras.Count != before) ServerText.Text += $" ({_loras.Count - before:+0;-0} LoRAs)";
    }

    /// <summary>Testmodus --swarm-perf: Zeitpunkte beim Öffnen und Verbinden mitschreiben.</summary>
    internal static System.Text.StringBuilder? PerfLog;
    private static readonly System.Diagnostics.Stopwatch PerfClock = System.Diagnostics.Stopwatch.StartNew();
    internal static void Perf(string what) => PerfLog?.AppendLine($"{PerfClock.ElapsedMilliseconds,7} ms  {what}");

    private async Task ConnectAsync()
    {
        Perf("Connect: Start");
        ReadUi();
        _client?.Dispose();
        _client = new SwarmClient(_s.Url) { ModelBlocks = _s.ModelBlocks };
        ServerText.Text = "Verbinde …";
        try
        {
            // Alles Netzwerk im Hintergrund: der erste Aufruf sucht Proxy-Einstellungen und blockiert dabei sonst die Oberfläche
            // für Sekunden; auch das Auswerten der Modelllisten (viele LoRAs mit Metadaten) gehört nicht auf den UI-Thread.
            var client = _client;
            var (ver, models, loras, vaes, cns, values) = await Task.Run(async () =>
            {
                string v = await client.ConnectAsync();
                var m = await client.ListModelsAsync("Stable-Diffusion");
                var l = await client.ListModelsAsync("LoRA");
                var va = await client.ListModelsAsync("VAE");
                var c = await client.ListModelsAsync("ControlNet");
                var pv = await client.ListParamValuesAsync(new[] { "sampler", "scheduler", "refinerupscalemethod", "refinermethod", "vae", "yolomodelinternal" });
                return (v, m, l, va, c, pv);
            });
            if (!ReferenceEquals(client, _client)) return;   // inzwischen neu verbunden
            _models = models; _loras = loras; _cns = cns;
            Perf($"Connect: Server geantwortet ({_models.Count} Modelle, {_loras.Count} LoRAs)");
            _yolos = values.GetValueOrDefault("yolomodelinternal") ?? new();
            SwarmSettings.PersonYolo = SwarmSettings.FindPersonYolo(_yolos);
            BuildSegmentRows(); Perf("Connect: Refiner-Zeilen");
            BuildLoraRows();   // Kurzanzeige braucht die Metadaten
            Perf("Connect: LoRA-Zeilen");
            ServerText.Text = $"Verbunden mit SwarmUI {ver}: {_models.Count} Modelle, {_loras.Count} LoRAs.";
            KeepText(SamplerCombo, values.GetValueOrDefault("sampler"));
            KeepText(SchedulerCombo, values.GetValueOrDefault("scheduler"));
            KeepText(RefUpscaleMethodCombo, values.GetValueOrDefault("refinerupscalemethod"));
            KeepText(RefMethodCombo, values.GetValueOrDefault("refinermethod"));
            FillRefModelCombo();
            KeepText(VaeCombo, SwarmClient.VaeChoices(values.GetValueOrDefault("vae"), vaes));
            ModelFolderCombo.ItemsSource = new[] { "Alle Ordner" }.Concat(_models.Where(m => VideoModels.FamilyOf(m) == null).Select(m => m.Folder).Where(f => f != "").Distinct().OrderBy(f => f)).ToList();
            ModelFolderCombo.SelectedIndex = 0;
            FillModelList();
            LoraFolderCombo.ItemsSource = new[] { "Alle Ordner" }.Concat(_loras.Select(l => l.Folder).Where(f => f != "").Distinct().OrderBy(f => f)).ToList();
            LoraFolderCombo.SelectedIndex = 0;
            FillLoraList(); Perf("Connect: Listen gefüllt");
            ShowModel();
            AutoPickCn();
            _ = SyncStarsAsync();
            Perf("Connect: fertig");
        }
        catch (Exception ex)
        {
            ServerText.Text = "Keine Verbindung: " + ex.Message; Perf("Keine Verbindung: " + ex.Message);
        }
    }

    /// <summary>Auswahlliste setzen, den eingetragenen Text dabei behalten.</summary>
    private static void KeepText(ComboBox c, List<string>? items)
    {
        string t = c.Text;
        c.ItemsSource = items;
        c.Text = t;
    }

    private void FillModelList()
    {
        string q = ModelSearch.Text.Trim();
        string? folder = ModelFolderCombo.SelectedIndex > 0 ? ModelFolderCombo.SelectedItem as string : null;
        ModelList.ItemsSource = _models.Where(m => VideoModels.FamilyOf(m) == null && (folder == null || m.Folder == folder)
                                                   && (q == "" || m.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || m.Title.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Select(m => new ThumbItem
            {
                Key = m.Id, Label = Path.GetFileNameWithoutExtension(m.Name), Url = m.PreviewUrl, Tag = m,
                ToolTip = m.Name + (string.IsNullOrWhiteSpace(m.Title) ? "" : Environment.NewLine + m.Title) + (m.Family == "" ? "" : Environment.NewLine + "Familie: " + SwarmModel.FamilyLabel(m.Family))
            }).ToList();
    }

    private void FillLoraList()
    {
        string q = LoraSearch.Text.Trim();
        string? folder = LoraFolderCombo.SelectedIndex > 0 ? LoraFolderCombo.SelectedItem as string : null;
        LoraList.ItemsSource = _loras.Where(l => (folder == null || l.Folder == folder)
                                                 && (q == "" || l.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || l.Title.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Select(l => new ThumbItem
            {
                Key = l.Id, Label = l.Short, Url = l.PreviewUrl, Tag = l,
                ToolTip = l.Name + (string.IsNullOrWhiteSpace(l.Trigger) ? "" : "\nTrigger: " + l.Trigger)
            }).ToList();
    }

    private void ModelPick_Click(object sender, RoutedEventArgs e) => ModelPicker.Visibility = ModelPickToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    private void LoraPick_Click(object sender, RoutedEventArgs e) => LoraPicker.Visibility = LoraPickToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    private void ModelSearch_Changed(object sender, EventArgs e) { if (IsLoaded) FillModelList(); }
    private void LoraFilter_Changed(object sender, EventArgs e) { if (IsLoaded) FillLoraList(); }

    private void ModelList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModelList.SelectedItem is not ThumbItem t) return;
        ReadUi();
        string oldFamily = FindModel(_s.Model)?.Family ?? "";
        _s.Model = t.Key;
        if (_s.SwitchFamily(oldFamily, (t.Tag as SwarmModel)?.Family ?? ""))
        {
            // andere Familie (z. B. Anima → Illustrious): VAE und ControlNet der neuen Familie, neu = VAE None
            VaeCombo.Text = _s.Vae;
            CnModelCombo.Text = _s.ControlModel;
            StatusText.Text = $"Modellfamilie {SwarmModel.FamilyLabel((t.Tag as SwarmModel)!.Family)}: VAE „{(_s.Vae == "" ? "(Standard)" : _s.Vae)}“, ControlNet „{(_s.ControlModel == "" ? "(keins)" : _s.ControlModel)}“.";
        }
        ShowModel();
        AutoPickCn();
        ModelPickToggle.IsChecked = false;
        ModelPicker.Visibility = Visibility.Collapsed;
        ModelList.SelectedItem = null;
    }

    private void LoraList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LoraList.SelectedItem is not ThumbItem t) return;
        if (!_selectedLoras.Any(l => l.Name.Equals(t.Key, StringComparison.OrdinalIgnoreCase)))
            _selectedLoras.Add(new SwarmLora { Name = t.Key, Weight = 0.8, Trigger = true });
        LoraList.SelectedItem = null;
    }

    private void RemoveLora_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is SwarmLora l) _selectedLoras.Remove(l);
    }

    private Dictionary<string, string?> LoraTriggers() =>
        _loras.GroupBy(l => l.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Trigger, StringComparer.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ Historie übernehmen

    private bool _historyLoaded;
    private async void HistoryExpander_Expanded(object sender, RoutedEventArgs e) { if (!_historyLoaded) await LoadHistoryAsync(); }
    private async void RefreshHistory_Click(object sender, RoutedEventArgs e) => await LoadHistoryAsync();

    private async Task LoadHistoryAsync()
    {
        if (_client == null) return;
        try
        {
            var list = await _client.ListHistoryAsync(300);
            HistoryList.ItemsSource = list.Where(h => h.Params != null).Select(h => new ThumbItem
            {
                Key = h.Src, Label = h.Params?["model"]?.ToString() ?? "", Url = h.PreviewUrl, Tag = h, DecodeWidth = 160,
                ToolTip = (h.OriginalPrompt ?? h.Params?["prompt"]?.ToString() ?? "") + "\n\nLoRAs: " + string.Join(", ", h.Params?["loras"] as JsonArray ?? new JsonArray())
            }).ToList();
            _historyLoaded = true;
        }
        catch (Exception ex) { StatusText.Text = "Historie nicht lesbar: " + ex.Message; }
    }

    private void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryList.SelectedItem is not ThumbItem { Tag: SwarmHistoryImage h } || h.Params == null) return;
        ReadUi();
        bool promptsOnly = PromptsOnlyCheck.IsChecked == true;
        if (promptsOnly) _s.ImportPromptsFrom(h.Params, h.OriginalPrompt);
        else _s.ImportFrom(h.Params, h.OriginalPrompt);
        ShowSettings();
        StatusText.Text = (promptsOnly ? "Prompts übernommen aus " : "Einstellungen übernommen aus ") + Path.GetFileName(h.Src);
        HistoryList.SelectedItem = null;
    }

    // ------------------------------------------------------------------ Profile

    private void RefreshProfiles()
    {
        _suppress = true;
        ProfileCombo.ItemsSource = new[] { "–" }.Concat(_s.Profiles.Keys.OrderBy(k => k)).ToList();
        ProfileCombo.SelectedIndex = 0;
        _suppress = false;
    }

    private void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || ProfileCombo.SelectedIndex <= 0 || ProfileCombo.SelectedItem is not string name || !_s.Profiles.TryGetValue(name, out var p)) return;
        _s.ApplyProfile(p);
        ShowSettings();
        StatusText.Text = $"Profil „{name}“ geladen.";
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        ReadUi();
        string current = ProfileCombo.SelectedIndex > 0 ? ProfileCombo.SelectedItem as string ?? "" : "";
        var name = Ask("Profil speichern", "Name des Profils:", current == "" ? "Mein Profil" : current);
        if (string.IsNullOrWhiteSpace(name)) return;
        _s.Profiles[name.Trim()] = _s.CloneProfile();
        RefreshProfiles();
        _suppress = true; ProfileCombo.SelectedItem = name.Trim(); _suppress = false;
        StatusText.Text = $"Profil „{name.Trim()}“ gespeichert.";
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedIndex <= 0 || ProfileCombo.SelectedItem is not string name) return;
        if (MessageBox.Show(this, $"Profil „{name}“ löschen?", "Profil", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _s.Profiles.Remove(name);
        RefreshProfiles();
    }

    private string? Ask(string title, string label, string value)
    {
        var box = new TextBox { Text = value, Margin = new Thickness(0, 6, 0, 8), MinWidth = 280 };
        var ok = new Button { Content = "OK", IsDefault = true, Width = 80, HorizontalAlignment = HorizontalAlignment.Right };
        var w = new Window
        {
            Title = title, Owner = this, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(12), Children = { new TextBlock { Text = label }, box, ok } }
        };
        ok.Click += (_, _) => w.DialogResult = true;
        box.SelectAll(); box.Focus();
        return w.ShowDialog() == true ? box.Text : null;
    }

    // ------------------------------------------------------------------ Generieren

    private void RandomSeed_Click(object sender, RoutedEventArgs e) => SeedBox.Text = "-1";

    private static string ToDataUrl(BitmapSource bmp)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private async void Generate_Click(object sender, RoutedEventArgs e)
    {
        ReadUi();
        if (_client == null || !_client.BaseUrl.Equals(new SwarmClient(_s.Url).BaseUrl, StringComparison.OrdinalIgnoreCase)) await ConnectAsync();
        if (_client == null) return;
        JsonObject p; string what;
        try
        {
            if (!_s.UseInitImage && !_s.UseControlNet) StatusText.Text = "Hinweis: weder Init Image noch ControlNet – die Pose aus Pose Studio wird nicht verwendet.";
            (p, what) = BuildGenerateParams();
        }
        catch (Exception ex) { StatusText.Text = "Vorbereiten fehlgeschlagen: " + ex.Message; return; }
        Enqueue(p, _s.Count, what);
    }

    // ------------------------------------------------------------------ Warteschlange (wie in der Tablet-App)

    private sealed record QueuedJob(JsonObject P, int Count, string What, Action<IReadOnlyList<SwarmResultItem>>? Done = null, byte[]? Poster = null);
    private readonly List<QueuedJob> _queue = new();
    private bool _running;

    /// <summary>Auftrag einreihen; die Parameter (Szene, Einstellungen) sind zu diesem Zeitpunkt festgehalten.</summary>
    /// <param name="poster">Bei Videos: Standbild für die Kachel (meist das Startbild).</param>
    private void Enqueue(JsonObject p, int count, string what, Action<IReadOnlyList<SwarmResultItem>>? done = null, byte[]? poster = null)
    {
        _queue.Add(new QueuedJob(p, count, what, done, poster));
        if (_running) StatusText.Text = $"Eingereiht ({_queue.Count} wartend): {what}";
        UpdateQueueUi();
        if (!_running) _ = PumpAsync();
    }

    private async Task PumpAsync()
    {
        if (_running) return;
        _running = true;
        try
        {
            while (_queue.Count > 0)
            {
                var job = _queue[0];
                _queue.RemoveAt(0);
                UpdateQueueUi();
                var finished = await RunAsync(job.P, job.Count, job.What, job.Poster);
                try { job.Done?.Invoke(finished); } catch { }
            }
        }
        finally { _running = false; UpdateQueueUi(); }
    }

    private void UpdateQueueUi()
    {
        GenerateButton.Content = !_running ? "Generieren" : _queue.Count > 0 ? $"Einreihen ({_queue.Count} warten)" : "Einreihen";
        GenerateButton.ToolTip = _running ? "Läuft gerade etwas, wird der Auftrag mit dem jetzigen Stand der Szene eingereiht." : null;
        CancelButton.IsEnabled = _running;
        ClearQueueButton.Visibility = _queue.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearQueueButton.Content = $"Leeren ({_queue.Count})";
    }

    private void ClearQueue_Click(object sender, RoutedEventArgs e)
    {
        int n = _queue.Count;
        _queue.Clear();
        UpdateQueueUi();
        StatusText.Text = $"{n} wartende(r) Auftrag/Aufträge verworfen." + (_running ? " Der laufende läuft weiter." : "");
    }

    /// <summary>Testmodus: Warteschlange ohne Server – Einreihen, Anzeige, Leeren.</summary>
    internal string TestQueue()
    {
        _running = true;   // so tun, als liefe ein Auftrag
        try
        {
            Enqueue(new JsonObject(), 1, "A"); Enqueue(new JsonObject(), 2, "B");
            string t1 = $"{GenerateButton.Content} | {ClearQueueButton.Content} {ClearQueueButton.Visibility}";
            ClearQueue_Click(this, new RoutedEventArgs());
            string t2 = $"{GenerateButton.Content} | {ClearQueueButton.Visibility}";
            bool ok = t1 == "Einreihen (2 warten) | Leeren (2) Visible" && t2 == "Einreihen | Collapsed" && _queue.Count == 0;
            return $"{t1} → {t2}{(ok ? "" : " FEHLER")}";
        }
        finally { _running = false; _queue.Clear(); UpdateQueueUi(); }
    }

    /// <summary>Auftrag aus den aktuellen Einstellungen: Init Image aus der Szene, ControlNet aus der Szene oder aus einem Bild (mit Preprocessor).</summary>
    private (JsonObject P, string What) BuildGenerateParams()
    {
        string? cnPath = null;
        byte[]? cnBytes = null;
        bool cnScene = false;   // Bild-Art ohne Bild: die Szene selbst als Steuerbild, SwarmUI macht per Preprocessor Tiefe/Linien/Skelett daraus
        if (_s.UseControlNet && _s.ControlFromImage)
        {
            cnPath = CnImagePath();
            if (cnPath != null) cnBytes = File.ReadAllBytes(cnPath); else cnScene = true;
        }
        // Format bleibt das der Szene (auch mit eigenem Init-Bild, das wird angepasst); ohne Init Image bestimmt das Steuerbild das Format (sonst verzerrt)
        bool ownInit = _s.UseInitImage && _s.InitFromFile;
        byte[]? initBytes = null;
        if (ownInit)
        {
            if (!IsLocalPath(InitPath)) throw new InvalidOperationException("Das Init-Bild liegt noch auf einem Netzlaufwerk und wird gerade lokal übernommen – bitte gleich noch einmal senden.");
            if (!File.Exists(InitPath)) throw new InvalidOperationException("Kein eigenes Bild für das Init Image gewählt („Bild wählen …“).");
            initBytes = File.ReadAllBytes(InitPath);
        }
        double aspect = _scene.PreviewAspect;
        if (cnBytes != null && !_s.UseInitImage) aspect = ImageAspect(cnBytes) ?? aspect;
        var (w, h) = _s.SizeFor(aspect);
        string init = initBytes != null ? ToDataUrl(WithNoise(FitImage(initBytes, w, h), _s.InitFileNoiseSettings())) : _s.UseInitImage ? ToDataUrl(_scene.RenderInit(w, h, _s.Look, _s.InitNoiseSettings())) : "";
        string? cn = null;
        var kind = SwarmSettings.ImageControlKinds[Math.Clamp(_s.ImageControlKind, 0, SwarmSettings.ImageControlKinds.Length - 1)];
        if (_s.UseControlNet)
            cn = cnBytes != null ? BytesToDataUrl(cnBytes) : cnScene ? ToDataUrl(_scene.RenderInit(w, h, SceneLookFor(_s.ImageControlKind))) : ToDataUrl(_scene.RenderControl(w, h, _s.ControlRegions));
        _s.ControlPreprocessor = cnBytes != null || cnScene ? kind.Preprocessor : null;
        try
        {
            var regions = _s.Regional && _scene.FigureCount >= 2 ? SceneRegions(w, h) : null;
            var p = _s.BuildParams(init, w, h, cn, regions, CurrentFamily, _scene.FigureViews());
            string cnText = !_s.UseControlNet ? "" : cnBytes != null || cnScene ? $", {kind.Name.Split(' ')[0]} aus {(cnScene ? "Szene" : Path.GetFileName(cnPath))} {F(_s.ControlStrength)}" : $", ControlNet {F(_s.ControlStrength)}";
            if (_s.UsesRegional(regions)) cnText += _s.SameCharacter ? $", Character Sheet ({regions!.Count})" : $", Prompt je Figur ({regions!.Count})";
            return (p, $"{w}×{h}, " + (ownInit ? $"Init {Path.GetFileName(_s.InitFile)}, Creativity {F(_s.Creativity)}" + (_s.InitFileNoise > 0 ? $", Rauschen {F(_s.InitFileNoise)}" : "")
                                     : _s.UseInitImage ? $"Creativity {F(_s.Creativity)}" + (_s.InitNoiseSettings().Active ? $", Rauschen {F(_s.InitNoise)}/{F(_s.FloorNoise)}" : "") : "ohne Init Image") + cnText);
        }
        finally { _s.ControlPreprocessor = null; }
    }

    private static string BytesToDataUrl(byte[] data) =>
        (data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 ? "data:image/jpeg;base64," : data.Length > 3 && data[0] == 'R' && data[1] == 'I' ? "data:image/webp;base64," : "data:image/png;base64,")
        + Convert.ToBase64String(data);

    // ------------------------------------------------------------------ ControlNet aus einem Bild

    private string? _cnImagePath;   // null = Referenzfoto der aktiven Figur
    private bool _cnScene;          // „Szene nehmen“: Steuerbild aus der Szene statt aus einem Foto

    /// <summary>Darstellung der Szene als Steuerbild je Art: Linien/Skizze als Strichzeichnung, Tiefe/Pose normal schattiert.</summary>
    private static int SceneLookFor(int kind) => kind <= 1 ? 3 : 0;

    /// <summary>Steuerbild-Datei; null = die Szene (kein Foto vorhanden oder „Szene nehmen“).</summary>
    private string? CnImagePath() => _cnScene ? null : _cnImagePath != null && File.Exists(_cnImagePath) ? _cnImagePath : _scene.ReferenceImagePath;

    private void ShowCnImage()
    {
        bool fromImage = CnKindCombo.SelectedIndex >= 2;
        CnImagePanel.Visibility = fromImage ? Visibility.Visible : Visibility.Collapsed;
        if (!fromImage) return;
        string? path = CnImagePath();
        CnImageText.Text = path == null ? "Steuerbild: die Szene aus Pose Studio – SwarmUI macht daraus mit dem Preprocessor Linien, Skizze, Tiefe oder ein Skelett (z. B. für Illustrious/SDXL)."
            : _cnImagePath != null && File.Exists(_cnImagePath) ? $"Steuerbild: {Path.GetFileName(path)}"
            : $"Steuerbild: Referenzfoto der aktiven Figur ({Path.GetFileName(path)})";
    }

    private void CnKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        int k = CnKindCombo.SelectedIndex;
        var models = (CnModelCombo.ItemsSource as IEnumerable<string>)?.ToList() ?? new List<string>();
        // passendes Modell vorschlagen: Bild-Arten → LLLite nach Art, Szene → anima_3dpose
        string? suggest = k >= 2 ? SwarmSettings.SuggestImageControlModel(k - 2, models)
            : k == 0 ? models.FirstOrDefault(m => m.Contains("3dpose", StringComparison.OrdinalIgnoreCase)) : null;
        if (suggest != null) CnModelCombo.Text = suggest;
        ShowCnImage();
    }

    private void CnPickImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Bilder|*.png;*.jpg;*.jpeg;*.webp;*.bmp|Alle Dateien|*.*", Title = "Steuerbild für ControlNet" };
        if (dlg.ShowDialog(this) == true) { _cnImagePath = dlg.FileName; _cnScene = false; ShowCnImage(); }
    }

    private void CnUseReference_Click(object sender, RoutedEventArgs e) { _cnImagePath = null; _cnScene = false; ShowCnImage(); }
    private void CnUseScene_Click(object sender, RoutedEventArgs e) { _cnScene = true; ShowCnImage(); }

    /// <summary>Kein (passendes) ControlNet eingetragen: eines zur Modellfamilie wählen. Ohne anima_3dpose (z. B. Illustrious) auf „Bild: Tiefe“ aus der Szene wechseln.</summary>
    private void AutoPickCn()
    {
        var models = (CnModelCombo.ItemsSource as IEnumerable<string>)?.ToList() ?? new List<string>();
        if (models.Count == 0) return;
        string cur = CnModelCombo.Text.Trim();
        if (cur != "" && models.Contains(cur, StringComparer.OrdinalIgnoreCase)) return;
        if (CnKindCombo.SelectedIndex < 2 && !models.Any(m => m.Contains("3dpose", StringComparison.OrdinalIgnoreCase))) CnKindCombo.SelectedIndex = 2 + 2;
        CnKind_Changed(CnKindCombo, null!);
    }

    /// <summary>Testmodus: Parameter für ControlNet aus einem Bild (ohne Server).</summary>
    internal string TestControlImage(string imagePath)
    {
        _cnImagePath = imagePath;
        bool cn = _s.UseControlNet, fromImg = _s.ControlFromImage, init = _s.UseInitImage; int kind = _s.ImageControlKind; string model = _s.ControlModel;
        try
        {
            _s.UseControlNet = true; _s.ControlFromImage = true; _s.UseInitImage = false; _s.ImageControlKind = 0; _s.ControlModel = "anima-lllite-any-test-like-v2.safetensors";
            var (p, what) = BuildGenerateParams();
            string r = $"Preprocessor {p["controlnetpreprocessor"]}, Modell {p["controlnetmodel"]}, Steuerbild {p.ContainsKey("controlnetimageinput")}, initimage {p.ContainsKey("initimage")}, Größe {p["width"]}×{p["height"]} | {what}";
            // Szene als Steuerbild (Illustrious: Tiefe per Preprocessor)
            _cnScene = true; _s.ImageControlKind = 2; _s.ControlModel = "Illustrious/noob-depth";
            var (p2, what2) = BuildGenerateParams();
            bool ok = p2["controlnetpreprocessor"]?.ToString() == "DepthAnythingV2Preprocessor" && p2.ContainsKey("controlnetimageinput") && what2.Contains("aus Szene");
            return r + $" || Szene: {p2["controlnetpreprocessor"]}, {p2["controlnetmodel"]} | {what2}{(ok ? "" : " FEHLER")}";
        }
        finally { _s.UseControlNet = cn; _s.ControlFromImage = fromImg; _s.UseInitImage = init; _s.ImageControlKind = kind; _s.ControlModel = model; _cnImagePath = null; _cnScene = false; }
    }

    /// <summary>Testmodus: Inpaint über die echte Warteschlange – Ergebnis kommt im Fenster und in der Ergebnisliste an.</summary>
    internal async Task<string> TestInpaintAsync(string imagePath, JsonObject baseParams)
    {
        if (_client == null) await ConnectAsync();
        var tcs = new TaskCompletionSource<IReadOnlyList<SwarmResultItem>>();
        var w = new InpaintWindow(imagePath, baseParams, (p, count, what, done) => Enqueue(p, count, what, items => { done(items); tcs.TrySetResult(items); })) { Owner = this };
        w.Show();
        await Task.Delay(500);
        var job = w.TestStroke();
        w.TestGo();
        var items = await Task.WhenAny(tcs.Task, Task.Delay(300000)) == tcs.Task ? tcs.Task.Result : Array.Empty<SwarmResultItem>();
        int inList = _results.Count(r => items.Contains(r) && r.Caption.StartsWith("Inpaint"));
        string strip = w.TestStripCount().ToString();
        w.Close();
        bool ok = items.Count == 2 && inList == 2 && strip == "2" && items.All(i => i.LocalPath != null && File.Exists(i.LocalPath));
        return $"Warteschlange: {items.Count} Ergebnis(se), in der Liste {inList}, im Fenster {strip}, Unterschrift „{items.FirstOrDefault()?.Caption}“" + (ok ? "" : " FEHLER");
    }

    /// <summary>Ergebnis im Inpaint-Fenster bearbeiten (Bereich übermalen und neu zeichnen lassen).</summary>
    private void Inpaint_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not SwarmResultItem { LocalPath: { } path } item || !File.Exists(path)) return;
        ReadUi();
        JsonObject baseParams;
        try { baseParams = item.Sent ?? BuildGenerateParams().P; }
        catch (Exception ex) { StatusText.Text = "Vorbereiten fehlgeschlagen: " + ex.Message; return; }
        OpenInpaint(path, baseParams, null);
    }

    private void OpenInpaint(string path, JsonObject baseParams, string? note)
    {
        var w = new InpaintWindow(path, baseParams, async (p, count, what, done) =>
        {
            if (_client == null) await ConnectAsync();
            if (_client == null) { done(Array.Empty<SwarmResultItem>()); return; }
            Enqueue(p, count, what, done);
        }, _models.Where(m => VideoModels.FamilyOf(m) == null).ToList(), InpaintFamilyVae, note);
        w.ShowFree(this);
    }

    /// <summary>VAE fürs Bearbeiten mit einem Modell aus einer anderen Familie als das Bild; null = gleiche Familie.</summary>
    private string? InpaintFamilyVae(string imageModel, string newModel)
    {
        string oldFam = FamilyOf(imageModel) ?? "", newFam = FamilyOf(newModel) ?? "";
        if (newFam == "" || oldFam == newFam) return null;
        return _s.VaeByFamily.GetValueOrDefault(newFam) ?? (FamilyOf(_s.Model) == newFam ? _s.Vae : SwarmSettings.AutoVae);
    }

    private static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };

    private void EditForeign_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Bild bearbeiten", Filter = "Bilder|*.png;*.jpg;*.jpeg;*.webp;*.bmp|Alle Dateien|*.*" };
        if (dlg.ShowDialog(this) == true) EditForeign(dlg.FileName);
    }

    private void Results_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0 && ImageExts.Contains(Path.GetExtension(f[0]).ToLowerInvariant())
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Results_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0 && ImageExts.Contains(Path.GetExtension(f[0]).ToLowerInvariant()))
            EditForeign(f[0]);
    }

    /// <summary>Fremdes Bild im Bearbeiter öffnen: Prompt, Modell und LoRAs aus den Metadaten (SwarmUI, A1111), sonst die
    /// aktuellen Einstellungen ohne deren Prompt.</summary>
    private void EditForeign(string file)
    {
        try
        {
            ReadUi();
            var meta = ImageMeta.Read(File.ReadAllBytes(file));
            var (path, note) = ForeignImage.Prepare(file);
            var prof = _s.CloneProfile();
            prof.UseInitImage = false; prof.UseControlNet = false;
            var baseParams = Inpaint.ForeignBase(prof.BuildParams("", 1024, 1024, null), meta);
            string info = meta != null ? ImageMeta.Describe(meta) : "Keine Bilddaten gefunden: Modell aus den aktuellen Einstellungen, Prompt leer.";
            string full = string.Join(" · ", new[] { Path.GetFileName(file), note, info }.Where(x => !string.IsNullOrEmpty(x)));
            OpenInpaint(path, baseParams, full);
        }
        catch (Exception ex) { StatusText.Text = "Bild bearbeiten: " + ex.Message; }
    }

    private async void Refine_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not SwarmResultItem { Sent: { } sent } item) return;
        ReadUi();
        if (_client == null) await ConnectAsync();
        if (_client == null) return;
        var turbo = TurboModels.Lookup(_models);
        JsonObject p;
        try
        {
            string? img = Inpaint.IsInpaint(sent) && item.LocalPath is { } lp && File.Exists(lp) ? BytesToDataUrl(File.ReadAllBytes(lp)) : null;
            p = _s.BuildRefine(sent, item.Seed, FamilyOf, turbo, img);
        }
        catch (Exception ex) { StatusText.Text = "Nachbessern: " + ex.Message; return; }
        Enqueue(p, 1, $"Nachgebessert (Seed {item.Seed}, ×{F(_s.RefinerUpscale)}, Refiner {F(_s.RefinerControl * 100)} %"
                      + (_s.RefinerModel != "" ? $", Modell {Path.GetFileName(_s.RefinerModel)}" : "")
                      + (_s.RefineTurbo(sent, turbo) ? _s.RefineTurboNote(p) : "") + ")");
    }

    private async Task<IReadOnlyList<SwarmResultItem>> RunAsync(JsonObject p, int count, string what, byte[]? poster = null)
    {
        var finished = new List<SwarmResultItem>();
        // Zufallsseed selbst würfeln: so ist der Seed jedes Bildes bekannt (Nachbessern braucht ihn)
        if ((p["seed"]?.GetValue<long>() ?? -1) < 0) p["seed"] = (long)Random.Shared.Next(1, int.MaxValue);
        long baseSeed = p["seed"]!.GetValue<long>();
        _cts = new CancellationTokenSource();
        var pending = new List<SwarmResultItem>();
        for (int i = 0; i < count; i++) { var it = new SwarmResultItem { Caption = "Warte auf SwarmUI …" }; pending.Add(it); _results.Insert(i, it); }
        Progress.Value = 0;
        // Anima 2.9B/3.8B: LoRAs/ControlNets durch die umgebauten Kopien ersetzen (GenerateAsync macht es sonst selbst)
        if (_client != null) await _client.DetectBlocksAsync(p["model"]?.ToString());
        var blockNotes = _client?.AdaptBlocks(p) ?? new List<string>();
        string blockNote = blockNotes.Count > 0 ? "  ⚠ " + string.Join(" ", blockNotes) : "";
        StatusText.Text = "Generiere: " + what + blockNote;
        var sw = Stopwatch.StartNew();
        var progress = new Progress<SwarmProgress>(pr =>
        {
            Progress.Value = pr.Overall;
            if (pr.Status != null) StatusText.Text = pr.Status;
            if (pr.PreviewDataUrl != null && pending.FirstOrDefault(x => !x.Done) is { } first)
            {
                try { first.Image = ThumbCache.Decode(Convert.FromBase64String(pr.PreviewDataUrl[(pr.PreviewDataUrl.IndexOf(',') + 1)..]), 0); first.Caption = $"läuft … {pr.Overall:P0}"; }
                catch { }
            }
        });
        try
        {
            var res = await _client!.GenerateAsync(p, progress, _cts.Token);
            Directory.CreateDirectory(OutputFolder);
            for (int i = 0; i < res.Count; i++)
            {
                var item = i < pending.Count ? pending[i] : new SwarmResultItem();
                if (i >= pending.Count) _results.Insert(i, item);
                var bytes = await _client.DownloadAsync(res[i].Path);
                string ext = ResultStore.ExtensionOf(res[i].Path);
                item.LocalPath = Path.Combine(OutputFolder, $"swarm_{DateTime.Now:yyyyMMdd_HHmmss}_{i}{ext}");
                await File.WriteAllBytesAsync(item.LocalPath, bytes);
                if (ResultStore.IsVideo(item.LocalPath))
                {
                    if (poster != null) { await File.WriteAllBytesAsync(ResultStore.PosterOf(item.LocalPath), poster); item.Image = ThumbCache.Decode(poster, 600); }
                }
                else item.Image = ThumbCache.Decode(bytes, 600);
                long? known = ResultStore.SeedFrom(res[i].Metadata);
                if (known is null or < 0) known = await _client.LookupSeedAsync(res[i].Path);
                item.Seed = known is >= 0 ? known.Value : baseSeed + i;
                item.Sent = p;
                item.Caption = what.Contains("Seed") ? what : $"{what} · Seed {item.Seed}";
                item.ServerPath = res[i].Path;
                item.Done = true;
                SaveResult(item);
                finished.Add(item);
            }
            foreach (var left in pending.Where(x => !x.Done)) _results.Remove(left);
            SaveResultIndex();
            StatusText.Text = $"Fertig: {res.Count} {(res.Any(r => ResultStore.IsVideo(r.Path)) ? "Video(s)" : "Bild(er)")} in {sw.Elapsed.TotalSeconds:F0} s – auch in der SwarmUI-Historie." + blockNote;
        }
        catch (OperationCanceledException)
        {
            foreach (var left in pending.Where(x => !x.Done)) _results.Remove(left);
            StatusText.Text = "Abgebrochen.";
        }
        catch (Exception ex)
        {
            foreach (var left in pending.Where(x => !x.Done)) _results.Remove(left);
            StatusText.Text = "Fehler: " + ex.Message;
        }
        finally
        {
            Progress.Value = 0;
        }
        return finished;
    }

    private async void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_client != null) await _client.InterruptAsync();
        _cts?.Cancel();
    }

    // ------------------------------------------------------------------ Ergebnisse dauerhaft (Format gemeinsam mit der Tablet-App)

    private static void SaveResult(SwarmResultItem item)
    {
        if (item.LocalPath != null) ResultStore.Save(item.LocalPath, item.Caption, item.Seed, item.Sent, item.ServerPath, item.Starred);
    }

    private bool _resultsLoaded, _indexDirty, _clearedWhileLoading;

    /// <summary>Reihenfolge der Liste speichern (nur fertige Bilder). Solange die alten Ergebnisse noch laden, erst danach –
    /// sonst fehlten sie im Index.</summary>
    private void SaveResultIndex()
    {
        if (!_resultsLoaded) { _indexDirty = true; return; }
        ResultStore.SaveIndex(OutputFolder, _results.Where(r => r.Done && r.LocalPath != null).Select(r => r.LocalPath!));
    }

    /// <summary>Gespeicherte Ergebnisse laden: Metadaten und Vorschaubilder im Hintergrund (bei vielen Bildern dauert das,
    /// und das Fenster soll dabei nicht hängen), danach hinten an die Liste.</summary>
    private Task LoadResultsAsync() => LoadResultsCore(false);

    /// <summary>Testmodus: synchron laden.</summary>
    internal void LoadResultsNow() => LoadResultsCore(true).GetAwaiter().GetResult();

    private async Task LoadResultsCore(bool sync)
    {
        string folder = OutputFolder;
        // ohne „sent“ (bei Bedarf aus der Begleitdatei) und ohne Vorschaubild (kommt erst, wenn die Kachel angezeigt wird)
        List<SwarmResultItem> Load() => ResultStore.LoadLight(folder).Select(r => new SwarmResultItem
        {
            LocalPath = r.Path, Caption = r.Caption, Seed = r.Seed, SentInFile = true, ServerPath = r.ServerPath, Starred = r.Starred, Done = true,
        }).ToList();
        List<SwarmResultItem> items;
        try { items = sync ? Load() : await Task.Run(Load); } catch { items = new(); }
        if (!_clearedWhileLoading)
            foreach (var it in items)
                if (!_results.Any(x => x.LocalPath != null && x.LocalPath.Equals(it.LocalPath, StringComparison.OrdinalIgnoreCase))) _results.Add(it);
        _resultsLoaded = true;
        if (_indexDirty) SaveResultIndex();
        Perf($"Fenster: Ergebnisse geladen ({items.Count})");
    }

    // ------------------------------------------------------------------ Ergebnis-Aktionen

    private async void Star_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not SwarmResultItem { ServerPath: { } sp } item) { StatusText.Text = "Für dieses Bild ist der Pfad in SwarmUI unbekannt (vor 0.22.11 erzeugt)."; return; }
        if (_client == null) await ConnectAsync();
        if (_client == null) return;
        try
        {
            item.Starred = await _client.ToggleStarAsync(sp);
            SaveResult(item);
            StatusText.Text = item.Starred ? "Stern gesetzt – in SwarmUI unter „Starred“." : "Stern entfernt.";
        }
        catch (Exception ex) { StatusText.Text = "Stern nicht gesetzt: " + ex.Message; }
    }

    /// <summary>Sterne aus SwarmUI übernehmen (auch dort gesetzte oder entfernte).</summary>
    private async Task SyncStarsAsync()
    {
        if (_client == null) return;
        try
        {
            var starred = await _client.ListStarredAsync();
            foreach (var r in _results.Where(x => x.Done && x.ServerPath != null))
            {
                bool s = starred.Contains(_client.RelativePath(r.ServerPath!));
                if (s == r.Starred) continue;
                r.Starred = s;
                SaveResult(r);
            }
        }
        catch { }
    }

    private void ResultImage_Click(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not SwarmResultItem { LocalPath: { } } clicked) return;
        if (clicked.IsVideo) { if (clicked.Done) ShowVideo(clicked); return; }
        var items = _results.Where(r => r.Done && r.IsImage && File.Exists(r.LocalPath)).ToList();
        int index = items.IndexOf(clicked);
        if (index < 0) { items = new List<SwarmResultItem> { clicked }; index = 0; }
        ShowViewer(items, index);
    }

    /// <summary>Ergebnis groß zeigen; Pfeile am Rand bzw. ←/→ (auch Bild↑/Bild↓, Pos1/Ende) wechseln das Bild, Esc oder Klick schließt.</summary>
    private Window ShowViewer(List<SwarmResultItem> items, int index)
    {
        var img = new Image { Stretch = Stretch.Uniform };
        var caption = new TextBlock { Foreground = Brushes.Gainsboro, Margin = new Thickness(8, 4, 8, 6), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Button Arrow(string text, HorizontalAlignment side)
        {
            var b = new Button
            {
                Content = text, FontSize = 34, Width = 48, Height = 84, Margin = new Thickness(8, 0, 8, 0), Cursor = Cursors.Hand,
                HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Center, Focusable = false,
                Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), BorderThickness = new Thickness(0),
            };
            return b;
        }
        var prev = Arrow("‹", HorizontalAlignment.Left);
        var next = Arrow("›", HorizontalAlignment.Right);
        var stage = new Grid();
        stage.Children.Add(img); stage.Children.Add(prev); stage.Children.Add(next);
        var root = new DockPanel { Background = Brushes.Black };
        DockPanel.SetDock(caption, Dock.Bottom);
        root.Children.Add(caption); root.Children.Add(stage);
        var w = new Window { Width = 1300, Height = 900, Background = Brushes.Black, Content = root, WindowStartupLocation = WindowStartupLocation.CenterOwner };

        void Show()
        {
            var it = items[index];
            try { img.Source = ThumbCache.Decode(File.ReadAllBytes(it.LocalPath!), 0); }
            catch (Exception ex) { img.Source = null; caption.Text = ex.Message; }
            w.Title = $"{Path.GetFileName(it.LocalPath)}  ({index + 1} / {items.Count})";
            caption.Text = (items.Count > 1 ? $"{index + 1} / {items.Count} · " : "") + it.Caption;
            prev.Visibility = index > 0 ? Visibility.Visible : Visibility.Hidden;
            next.Visibility = index < items.Count - 1 ? Visibility.Visible : Visibility.Hidden;
        }
        void Go(int to) { to = Math.Clamp(to, 0, items.Count - 1); if (to != index) { index = to; Show(); } }

        prev.Click += (_, _) => Go(index - 1);
        next.Click += (_, _) => Go(index + 1);
        img.MouseLeftButtonUp += (_, _) => w.Close();
        w.PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Left: case Key.PageUp: Go(index - 1); break;
                case Key.Right: case Key.PageDown: case Key.Space: Go(index + 1); break;
                case Key.Home: Go(0); break;
                case Key.End: Go(items.Count - 1); break;
                case Key.Escape: w.Close(); break;
                default: return;
            }
            e.Handled = true;
        };
        w.MouseWheel += (_, e) => Go(index + (e.Delta < 0 ? 1 : -1));
        Show();
        if (IsVisible) w.ShowFree(this); else w.Show();
        return w;
    }

    private void UseSeed_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is SwarmResultItem item) SeedBox.Text = item.Seed.ToString(CultureInfo.InvariantCulture);
    }

    private void UseAsReference_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is SwarmResultItem { LocalPath: { } path }) { _scene.UseAsReference(path); StatusText.Text = "Als Referenzbild der aktiven Figur gesetzt."; }
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is SwarmResultItem { LocalPath: { } path } && File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private void Details_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is SwarmResultItem item) new ResultDetailsWindow(item).ShowFree(this);
    }

    /// <summary>Nur für Tests: Details-Fenster des ersten Ergebnisses öffnen.</summary>
    internal ResultDetailsWindow ShowDetailsForTest(int index = 0)
    {
        var w = new ResultDetailsWindow(_results[index]) { Owner = this };
        w.Show();
        return w;
    }

    private async void ClearResults_Click(object sender, RoutedEventArgs e)
    {
        string folder = OutputFolder;
        // Bilddateien im Ergebnisordner einmal erfassen (auch alte, die nicht mehr in der Liste stehen)
        var files = await Task.Run(() => FolderInfos(folder));
        int listed = _results.Count(r => r.Done);
        if (listed == 0 && files.Count == 0) { StatusText.Text = "Liste und Ergebnisordner sind leer."; return; }
        if (AskClearOptions(files) is not var (days, starred)) return;
        _s.ClearKeepDays = days; _s.ClearKeepStarred = starred;
        StatusText.Text = "Räume auf …";
        var (removed, deleted) = await PruneResultsAsync(days, starred, DateTime.Now, recycle: true);
        StatusText.Text = $"{removed} Bild(er) aus der Liste entfernt, {deleted} Datei(en) aus {folder} in den Papierkorb verschoben. "
                        + $"{_results.Count(r => r.Done)} bleiben in der Liste. Die Bilder auf dem SwarmUI-Server sind unverändert.";
    }

    /// <summary>Alle Ergebnisbilder im Ordner mit Datum und Stern (aus der Begleitdatei).</summary>
    private static List<(string Path, DateTime Date, bool Starred)> FolderInfos(string folder)
    {
        var res = new List<(string, DateTime, bool)>();
        if (!Directory.Exists(folder)) return res;
        foreach (var f in Directory.EnumerateFiles(folder).Where(f => ResultPrune.IsResultImage(Path.GetFileName(f))))
        {
            string? side = null;
            try { if (File.Exists(f + ".json")) side = File.ReadAllText(f + ".json"); } catch { }
            var (d, st) = ResultPrune.InfoOf(side, File.GetLastWriteTime(f));
            res.Add((f, d, st));
        }
        return res;
    }

    /// <summary>Aufräumen: fertige Ergebnisse aus der Liste nehmen und Bilddateien (mit Begleitdatei) im Ergebnisordner löschen,
    /// die nicht behalten werden – auch alte, die nicht mehr in der Liste stehen. Laufende Aufträge bleiben.
    /// recycle = in den Papierkorb (sonst endgültig, für Tests). Liefert (aus der Liste, Dateien gelöscht).</summary>
    internal async Task<(int Removed, int Deleted)> PruneResultsAsync(int keepDays, bool keepStarred, DateTime now, bool recycle, bool sync = false)
    {
        var drop = _results.Where(r => r.Done && !ResultPrune.Keep(ResultPrune.DateOf(r.LocalPath, r.ServerPath), r.Starred, keepDays, keepStarred, now)).ToList();
        foreach (var r in drop) _results.Remove(r);
        if (!_resultsLoaded && keepDays <= 0 && !keepStarred) _clearedWhileLoading = true;
        SaveResultIndex();
        string folder = OutputFolder;
        var keepPaths = _results.Where(r => r.LocalPath != null).Select(r => r.LocalPath!).ToList();   // auch laufende/wartende
        int Work()
        {
            var victims = ResultPrune.FilesToPrune(folder, keepDays, keepStarred, now, keepPaths);
            var all = victims.Concat(victims.Select(v => v + ".json").Where(File.Exists)).Concat(victims.Select(ResultStore.PosterOf).Where(File.Exists)).ToList();
            if (all.Count == 0) return 0;
            if (recycle) RecycleBin.Delete(all);
            else foreach (var f in all) try { File.Delete(f); } catch { }
            return victims.Count(v => !File.Exists(v));
        }
        int deleted = sync ? Work() : await Task.Run(Work);
        return (drop.Count, deleted);
    }

    /// <summary>Kleines Fenster: was soll bleiben? Null = abgebrochen.</summary>
    private (int Days, bool Starred)? AskClearOptions(List<(string Path, DateTime Date, bool Starred)> files)
    {
        var w = new Window
        {
            Title = "Liste leeren", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
        };
        w.SetResourceReference(BackgroundProperty, "WindowBg");
        var days = new TextBox { Text = _s.ClearKeepDays.ToString(CultureInfo.InvariantCulture), Width = 44, Margin = new Thickness(6, 0, 6, 0), HorizontalContentAlignment = HorizontalAlignment.Right };
        var star = new CheckBox { Content = "Bilder mit Stern immer behalten", IsChecked = _s.ClearKeepStarred, Margin = new Thickness(0, 8, 0, 0) };
        var hint = new TextBlock { Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 380, FontSize = 11 };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedText");
        int Days() => int.TryParse(days.Text.Trim(), out var d) ? Math.Clamp(d, 0, 3650) : 0;
        var listedPaths = new HashSet<string>(_results.Where(r => r.LocalPath != null).Select(r => r.LocalPath!), StringComparer.OrdinalIgnoreCase);
        var go = new Button { Content = "Aufräumen", IsDefault = true, Padding = new Thickness(14, 2, 14, 2), Margin = new Thickness(0, 0, 6, 0) };
        void Update()
        {
            var now = DateTime.Now; bool st = star.IsChecked == true; int d = Days();
            var done = _results.Where(r => r.Done).ToList();
            int dropList = done.Count(r => !ResultPrune.Keep(ResultPrune.DateOf(r.LocalPath, r.ServerPath), r.Starred, d, st, now));
            var keptList = new HashSet<string>(_results.Where(r => r.LocalPath != null && (!r.Done || ResultPrune.Keep(ResultPrune.DateOf(r.LocalPath, r.ServerPath), r.Starred, d, st, now)))
                                                       .Select(r => r.LocalPath!), StringComparer.OrdinalIgnoreCase);
            int dropFiles = files.Count(f => !keptList.Contains(f.Path) && !ResultPrune.Keep(f.Date, f.Starred, d, st, now));
            hint.Text = $"{ResultPrune.Describe(d, st)}.\n\nListe: {dropList} von {done.Count} Einträgen werden entfernt.\n"
                      + $"Ordner {OutputFolder}: {dropFiles} von {files.Count} Bilddateien kommen in den Papierkorb (mit Begleitdateien, auch ältere, die nicht mehr in der Liste stehen).\n\n"
                      + "Die Bilder auf dem SwarmUI-Server werden nicht angefasst.";
            go.IsEnabled = dropList + dropFiles > 0;
        }
        days.TextChanged += (_, _) => Update(); star.Click += (_, _) => Update();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = "Bilder der letzten", VerticalAlignment = VerticalAlignment.Center }, days,
                                                                                      new TextBlock { Text = "Tage behalten (0 = keine)", VerticalAlignment = VerticalAlignment.Center } } };
        bool ok = false;
        go.Click += (_, _) => { ok = true; w.Close(); };
        var cancel = new Button { Content = "Abbrechen", IsCancel = true, Padding = new Thickness(14, 2, 14, 2) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { go, cancel } };
        w.Content = new StackPanel { Margin = new Thickness(16), Children = { new TextBlock { Text = "Was soll bleiben?", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) }, row, star, hint, buttons } };
        Update();
        w.Loaded += (_, _) => { days.Focus(); days.SelectAll(); };
        w.ShowDialog();
        return ok ? (Days(), star.IsChecked == true) : null;
    }
}

/// <summary>Dateien in den Windows-Papierkorb verschieben (eine Shell-Operation für alle, ohne Rückfragen).</summary>
internal static class RecycleBin
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc; public string pFrom; public string? pTo; public ushort fFlags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings; public string? lpszProgressTitle;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

    public static void Delete(IReadOnlyList<string> paths)
    {
        foreach (var chunk in paths.Chunk(500))
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE, pFrom = string.Join("\0", chunk.Select(Path.GetFullPath)) + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
            };
            SHFileOperation(ref op);
        }
    }
}
