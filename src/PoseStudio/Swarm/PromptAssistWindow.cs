using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PoseStudio.Swarm;

/// <summary>API-Schlüssel der Sprachmodelle, mit DPAPI für diesen Windows-Benutzer verschlüsselt. Liegt immer im Benutzerprofil –
/// auch bei portabler Ablage, denn auf einem anderen PC ließe er sich ohnehin nicht lesen.</summary>
internal static class LlmKeyFile
{
    internal static string? FileOverride;   // Test
    private static string FilePath => FileOverride ?? Path.Combine(AppPaths.RoamingDir, "llm-keys.dat");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PoseStudio/LlmKeys/v1");

    public static void Register()
    {
        LlmKeys.Load = name => Task.FromResult(Read().GetValueOrDefault(name));
        LlmKeys.Save = (name, key) => { Write(name, key); return Task.CompletedTask; };
    }

    private static Dictionary<string, string> Read()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Dictionary<string, string>>(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser)) ?? new();
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    private static void Write(string name, string? key)
    {
        var d = Read();
        if (string.IsNullOrWhiteSpace(key)) d.Remove(name); else d[name] = key.Trim();
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllBytes(FilePath, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(d), Entropy, DataProtectionScope.CurrentUser));
    }
}

/// <summary>„✨ Verbessern …“ und „Bild → Prompt …“: Prompt mit einem Sprachmodell überarbeiten oder aus einem Bild schreiben lassen – alt und neu nebeneinander, übernommen wird erst per Klick.</summary>
public sealed class PromptAssistWindow : Window
{
    private readonly LlmSettings _s;
    private readonly Func<AssistMode, string, AssistRequest> _request;
    private readonly Action<string> _apply;
    private CancellationTokenSource? _cts;
    private AssistResult? _result;
    private readonly UndoButtons _history;                              // Zurück/Vor durch die Vorschläge
    private readonly Dictionary<string, AssistResult> _byText = new();  // Hinweise (neu/entfallen/unbekannt) zu jedem Vorschlag
    private byte[]? _jpeg;
    private readonly RadioButton _tabText = new() { Content = "Prompt verbessern", IsChecked = true, Margin = new Thickness(0, 0, 16, 0) };
    private readonly RadioButton _tabImage = new() { Content = "Bild → Prompt" };
    private readonly ComboBox _format = new() { Width = 200, ToolTip = "Form des Vorschlags. „Passend zum Modell“: Illustrious/SDXL = Tags, Anima = Tags + Beschreibung." };
    private readonly WrapPanel _partsRow = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly CheckBox[] _parts = PromptAssist.PartNames.Select(n => new CheckBox { Content = n, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center }).ToArray();
    private readonly Image _image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly TextBlock _imageHint = new() { Text = "Bild hierher ziehen, mit Strg+V einfügen\noder eine Datei wählen", TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly DockPanel _imagePane = new() { AllowDrop = true, Background = Brushes.Transparent };
    private readonly TextBlock _leftTitle = new() { Margin = new Thickness(0, 0, 0, 3) };
    private readonly Button _append = new() { Content = "An Prompt anhängen", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(6, 0, 0, 0), IsEnabled = false, ToolTip = "Den bisherigen Prompt behalten und nur ergänzen, was noch fehlt" };
    private static string? s_previous;   // vor der letzten Übernahme

    private readonly ComboBox _mode = new() { Width = 200 };
    private readonly TextBox _instruction = new() { VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Optional, auch auf Deutsch – z. B. „mach daraus eine Regennacht in Tokio“." };
    private readonly TextBox _old = Box(true), _new = Box(false);
    private readonly TextBlock _changes = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly Button _run = new() { Content = "Vorschlag holen", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(6, 0, 0, 0), IsDefault = true };
    private readonly Button _take = new() { Content = "Übernehmen", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(6, 0, 0, 0), IsEnabled = false };
    private readonly Button _undo = new() { Content = "Vorheriger Prompt", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Den Prompt von vor der letzten Übernahme zurückholen" };
    private readonly Button _dropUnknown = new() { Content = "Unbekannte entfernen", Padding = new Thickness(10, 1, 10, 1), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };

    private readonly Expander _setup = new() { Header = "Anbindung", Margin = new Thickness(0, 8, 0, 0) };
    private readonly ComboBox _provider = new() { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _url = new() { VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "z. B. 192.168.188.2 (Ollama, Port 11434) oder 192.168.188.2:1234 (LM Studio)" };
    private readonly PasswordBox _key = new() { VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _model = new() { IsEditable = true };
    private readonly TextBlock _keyState = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly DockPanel _urlRow = new();
    private bool _filling;

    private static TextBox Box(bool ro) => new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsReadOnly = ro, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    public PromptAssistWindow(LlmSettings settings, Func<AssistMode, string, AssistRequest> request, Action<string> apply)
    {
        _s = settings; _request = request; _apply = apply;
        Title = "Prompt verbessern";
        Width = 900; Height = 640; MinWidth = 620; MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBg"); SetResourceReference(ForegroundProperty, "WindowFg");
        FontSize = 12;
        foreach (var t in new[] { _keyState, _changes, _imageHint }) t.SetResourceReference(TextBlock.ForegroundProperty, "MutedText");

        _mode.ItemsSource = PromptAssist.Modes;
        _mode.SelectedIndex = Math.Clamp((int)_s.Mode, 0, PromptAssist.Modes.Length - 1);
        _instruction.Text = _s.Instruction;

        var top = new DockPanel();
        void AddTo(DockPanel p, UIElement e, Dock d) { DockPanel.SetDock(e, d); p.Children.Add(e); }
        AddTo(top, _mode, Dock.Left); AddTo(top, _format, Dock.Left);
        AddTo(top, _run, Dock.Right);
        AddTo(top, new TextBlock { Text = "Anweisung", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) }, Dock.Left);
        top.Children.Add(_instruction);

        var texts = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        texts.ColumnDefinitions.Add(new()); texts.ColumnDefinitions.Add(new() { Width = new GridLength(10) }); texts.ColumnDefinitions.Add(new());
        texts.RowDefinitions.Add(new() { Height = GridLength.Auto }); texts.RowDefinitions.Add(new());
        void Cell(UIElement e, int c, int r) { Grid.SetColumn(e, c); Grid.SetRow(e, r); texts.Children.Add(e); }
        Cell(_leftTitle, 0, 0);
        _history = new UndoButtons(_new, skipEmpty: true) { Margin = new Thickness(0, 0, 0, 3) };
        _history.Moved += t => { _result = _byText.GetValueOrDefault(TextHistory.Norm(t)); ShowChanges(); };
        var newHead = new DockPanel();
        AddTo(newHead, _history, Dock.Right);
        newHead.Children.Add(new TextBlock { Text = "Vorschlag (änderbar)", VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) });
        _leftTitle.VerticalAlignment = VerticalAlignment.Bottom;
        Cell(newHead, 2, 0);
        Cell(_old, 0, 1); Cell(BuildImagePane(), 0, 1); Cell(_new, 2, 1);

        _setup.Content = BuildSetup();
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        AddTo(bottom, _take, Dock.Right); AddTo(bottom, _append, Dock.Right); AddTo(bottom, _undo, Dock.Right);
        bottom.Children.Add(_status);

        var root = new DockPanel { Margin = new Thickness(10) };
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        tabs.Children.Add(_tabText); tabs.Children.Add(_tabImage);
        _partsRow.Children.Add(new TextBlock { Text = "Beschreiben:", Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        for (int i = 0; i < _parts.Length; i++) { _parts[i].IsChecked = ((int)_s.Parts & (1 << i)) != 0; _partsRow.Children.Add(_parts[i]); }
        _format.ItemsSource = PromptAssist.FormatNames;
        _format.SelectedIndex = Math.Clamp((int)_s.Format, 0, PromptAssist.FormatNames.Length - 1);
        AddTo(root, tabs, Dock.Top); AddTo(root, top, Dock.Top); AddTo(root, _partsRow, Dock.Top);
        AddTo(root, bottom, Dock.Bottom); AddTo(root, _setup, Dock.Bottom); AddTo(root, _dropUnknown, Dock.Bottom); AddTo(root, _changes, Dock.Bottom);
        root.Children.Add(texts);
        Content = root;

        _run.Click += async (_, _) => { if (_cts != null) _cts.Cancel(); else await RunAsync(); };
        _new.TextChanged += (_, _) => _take.IsEnabled = _append.IsEnabled = _new.Text.Trim() != "";
        _tabImage.Checked += (_, _) => ShowTab(); _tabText.Checked += (_, _) => ShowTab();
        _append.Click += (_, _) =>
        {
            string old = s_previous = _request(Mode, "").Prompt;
            _apply(PromptAssist.Append(old, _new.Text)); ShowOld(); _status.Text = "Angehängt.";
        };
        PreviewKeyDown += (_, e) =>
        {
            // Strg+V mit einem Bild in der Zwischenablage; Text landet weiter im Textfeld
            if (ImageTab && e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && !Clipboard.ContainsText() && PasteImage()) e.Handled = true;
        };
        ShowTab();
        _take.Click += (_, _) => { s_previous = _request(Mode, "").Prompt; _apply(_new.Text); ShowOld(); _status.Text = "Übernommen."; };
        _undo.Click += (_, _) => { if (s_previous is not { } p) return; s_previous = null; _apply(p); ShowOld(); _status.Text = "Vorheriger Prompt ist zurück."; };
        _dropUnknown.Click += (_, _) =>
        {
            if (_result == null) return;
            _new.Text = PromptAssist.Without(_new.Text, _result.Unknown);
            _result = _result with { Added = _result.Added.Except(_result.Unknown).ToList(), Unknown = new() };
            ShowChanges();
        };
        Activated += (_, _) => { if (_result == null && _cts == null) ShowOld(); };   // Prompt kann sich inzwischen geändert haben
        Closed += (_, _) => { _cts?.Cancel(); ReadUi(); };
        Loaded += async (_, _) => { ShowOld(); await ShowProviderAsync(true); };
    }

    private bool ImageTab => _tabImage.IsChecked == true;
    private AssistMode Mode => ImageTab ? AssistMode.Image : (AssistMode)Math.Max(0, _mode.SelectedIndex);

    // ------------------------------------------------------------------ Bild

    private void ShowTab()
    {
        if (_cts != null) _cts.Cancel();
        static Visibility V(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        bool img = ImageTab;
        _mode.Visibility = _old.Visibility = V(!img);
        _format.Visibility = _partsRow.Visibility = _imagePane.Visibility = _append.Visibility = V(img);
        _leftTitle.Text = img ? "Bild" : "Bisher";
        _take.Content = img ? "Prompt ersetzen" : "Übernehmen";
        _result = null; _new.Text = ""; _status.Text = ""; ShowChanges();
        if (IsLoaded) ShowOld();
    }

    private DockPanel BuildImagePane()
    {
        var file = new Button { Content = "Datei wählen …", Padding = new Thickness(10, 1, 10, 1) };
        file.Click += (_, _) =>
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "Bild wählen", Filter = "Bilder|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.tif;*.tiff|Alle Dateien|*.*" };
            if (d.ShowDialog(this) == true) LoadFile(d.FileName);
        };
        var paste = new Button { Content = "Einfügen", Padding = new Thickness(10, 1, 10, 1), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Bild aus der Zwischenablage (Strg+V)" };
        paste.Click += (_, _) => { if (!PasteImage()) _status.Text = "In der Zwischenablage ist kein Bild."; };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(file); row.Children.Add(paste);
        DockPanel.SetDock(row, Dock.Bottom); _imagePane.Children.Add(row);
        var frame = new Border { BorderThickness = new Thickness(1), Child = new Grid { Children = { _imageHint, _image } } };
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        frame.SetResourceReference(Border.BackgroundProperty, "ResultBg");
        _imagePane.Children.Add(frame);
        _imagePane.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        _imagePane.Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f) LoadFile(f[0]); };
        return _imagePane;
    }

    /// <summary>Auf „Bild → Prompt“ wechseln, wenn angegeben gleich mit diesem Bild.</summary>
    internal void OpenImage(string? file)
    {
        _tabImage.IsChecked = true;
        if (file != null) LoadFile(file);
    }

    internal void OpenText() => _tabText.IsChecked = true;

    private void LoadFile(string file)
    {
        try { SetImage(ForeignImage.ToJpeg(File.ReadAllBytes(file))); }
        catch (Exception ex) { _status.Text = "Bild lässt sich nicht lesen: " + ex.Message; }
    }

    private bool PasteImage()
    {
        try
        {
            if (Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList() is { Count: > 0 } files) { LoadFile(files[0]!); return true; }
            if (Clipboard.GetImage() is not { } bmp) return false;
            SetImage(ForeignImage.ToJpeg(bmp, 0));
            return true;
        }
        catch (Exception ex) { _status.Text = "Einfügen fehlgeschlagen: " + ex.Message; return true; }
    }

    private void SetImage(byte[] jpeg)
    {
        _cts?.Cancel();   // läuft noch eine Anfrage zum vorigen Bild?
        _jpeg = jpeg;
        _image.Source = ThumbCache.Decode(jpeg, 1024);
        _imageHint.Visibility = Visibility.Collapsed;
        _result = null; _new.Text = ""; ShowChanges();
        _status.Text = "Bild geladen.";
    }

    private void ShowOld()
    {
        _old.Text = _request(Mode, "").Prompt;
        _undo.Visibility = s_previous != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ReadUi()
    {
        if (!ImageTab) _s.Mode = Mode;
        _s.Format = (AssistFormat)Math.Max(0, _format.SelectedIndex);
        _s.Parts = (ImageParts)_parts.Select((c, i) => c.IsChecked == true ? 1 << i : 0).Sum();
        _s.Instruction = _instruction.Text.Trim();
        _s.LocalUrl = _url.Text.Trim();
        _s.Model = _model.Text.Trim();
    }

    // ------------------------------------------------------------------ Vorschlag

    private async Task RunAsync()
    {
        ReadUi();
        await SaveKeyAsync();
        var r = _request(Mode, _s.Instruction);
        if (ImageTab) r = r with { Jpeg = _jpeg, Parts = _s.Parts, Format = _s.Format };
        _old.Text = r.Prompt;
        _result = null; _new.Text = ""; ShowChanges();
        var cts = _cts = new CancellationTokenSource();
        _run.Content = "Abbrechen";
        _status.Text = $"{_s.Model} {(ImageTab ? "sieht sich das Bild an" : "schreibt")} …";
        try
        {
            var res = await PromptAssist.RunAsync(_s, r, cts.Token);
            _result = res;
            _new.Text = res.Prompt;
            _status.Text = res.Notes == "" ? "Fertig." : res.Notes;
            ShowChanges();
        }
        catch (OperationCanceledException) { _status.Text = "Abgebrochen."; }
        catch (LlmException ex) { _status.Text = ex.Message; }
        catch (Exception ex) { _status.Text = "Fehler: " + ex.Message; }
        finally { cts.Dispose(); _cts = null; _run.Content = "Vorschlag holen"; }
    }

    private void ShowChanges()
    {
        var l = new List<string>();
        if (_result is { } r)
        {
            _byText[TextHistory.Norm(_new.Text)] = r;
            if (r.Added.Except(r.Unknown).ToList() is { Count: > 0 } add) l.Add("Neu: " + string.Join(", ", add));
            if (r.Removed.Count > 0) l.Add("Entfallen: " + string.Join(", ", r.Removed));
            if (r.Unknown.Count > 0) l.Add("⚠ Keine Danbooru-Tags: " + string.Join(", ", r.Unknown));
        }
        _changes.Text = string.Join("\n", l);
        _changes.Visibility = l.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _dropUnknown.Visibility = _result is { Unknown.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ Anbindung

    private UIElement BuildSetup()
    {
        var p = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        static DockPanel Row(DockPanel d, string label, FrameworkElement main, params FrameworkElement[] right)
        {
            d.Margin = new Thickness(0, 0, 0, 5);
            var t = new TextBlock { Text = label, Width = 90, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(t, Dock.Left); d.Children.Add(t);
            foreach (var r in right.Reverse()) { r.Margin = new Thickness(6, 0, 0, 0); DockPanel.SetDock(r, Dock.Right); d.Children.Add(r); }
            d.Children.Add(main);
            return d;
        }
        _provider.ItemsSource = new[] { "OpenAI (API)", "Eigener Server (Ollama, LM Studio …)" };
        _provider.SelectedIndex = _s.Local ? 1 : 0;
        _provider.SelectionChanged += async (_, _) =>
        {
            if (_filling) return;
            await SaveKeyAsync();   // noch für die bisherige Anbindung
            ReadUi();
            _s.Local = _provider.SelectedIndex == 1;
            await ShowProviderAsync(false);
        };
        var clear = new Button { Content = "Löschen", Padding = new Thickness(8, 0, 8, 0), ToolTip = "Gespeicherten Schlüssel löschen" };
        clear.Click += async (_, _) => { _key.Clear(); await LlmKeys.Save(_s.KeyName, null); await ShowKeyStateAsync(); };
        var load = new Button { Content = "Modelle laden", Padding = new Thickness(8, 0, 8, 0), ToolTip = "Prüft Adresse und Schlüssel und holt die Liste der Modelle" };
        load.Click += async (_, _) => await LoadModelsAsync();
        p.Children.Add(Row(new(), "Anbieter", _provider));
        p.Children.Add(Row(_urlRow, "Adresse", _url));
        p.Children.Add(Row(new(), "API-Schlüssel", _key, clear));
        p.Children.Add(Row(new(), "Modell", _model, load));
        p.Children.Add(_keyState);
        return p;
    }

    private async Task ShowProviderAsync(bool first)
    {
        _filling = true;
        _url.Text = _s.LocalUrl;
        _urlRow.Visibility = _s.Local ? Visibility.Visible : Visibility.Collapsed;
        _model.ItemsSource = null;
        _model.Text = _s.Model;
        _key.Clear();
        _filling = false;
        bool hasKey = await ShowKeyStateAsync();
        if (first && (_s.Local ? _s.LocalModel == "" : !hasKey)) _setup.IsExpanded = true;   // noch nicht eingerichtet
    }

    private async Task<bool> ShowKeyStateAsync()
    {
        bool has = !string.IsNullOrEmpty(await LlmKeys.Load(_s.KeyName));
        _keyState.Text = (has ? "Schlüssel ist gespeichert (verschlüsselt, nur für diesen Windows-Benutzer). " : _s.Local ? "Ein Schlüssel ist meist nicht nötig. " : "Schlüssel unter platform.openai.com → API keys anlegen; das Guthaben dafür ist unabhängig vom ChatGPT-Abo. ")
                       + (_s.Local ? "" : "Prompt, Charakter, Stil, Anweisung und gewählte Bilder werden an OpenAI geschickt.");
        return has;
    }

    private async Task SaveKeyAsync()
    {
        if (_key.Password.Trim() == "") return;
        try { await LlmKeys.Save(_s.KeyName, _key.Password); _key.Clear(); }
        catch (Exception ex) { _status.Text = "Schlüssel nicht gespeichert: " + ex.Message; return; }
        await ShowKeyStateAsync();
    }

    private async Task LoadModelsAsync()
    {
        ReadUi();
        await SaveKeyAsync();
        _status.Text = "Lade Modelle …";
        try
        {
            using var c = new LlmClient(_s, await LlmKeys.Load(_s.KeyName));
            var list = await c.ModelsAsync();
            string cur = _s.Model;
            _model.ItemsSource = list;
            _model.Text = cur != "" ? cur : list.FirstOrDefault() ?? "";
            _status.Text = $"Verbunden, {list.Count} Modelle." + (cur != "" && !list.Contains(cur) ? $" „{cur}“ ist nicht dabei – bitte eines wählen." : "");
        }
        catch (LlmException ex) { _status.Text = ex.Message; }
        catch (Exception ex) { _status.Text = "Fehler: " + ex.Message; }
    }

    // ------------------------------------------------------------------ Test

    internal async Task<string> TestAsync(string key)
    {
        _key.Password = key;
        await LoadModelsAsync();
        string s = _status.Text;
        await RunAsync();
        return s + " | " + _status.Text + " | " + _new.Text.Replace("\n", "⏎");
    }
    internal async Task<string> TestImageAsync(byte[] jpeg)
    {
        OpenImage(null); SetImage(jpeg);
        await RunAsync();
        return _status.Text + " | " + _new.Text.Replace("\n", "⏎");
    }
    internal void TestBack() => _history.Undo();
    internal void TestForward() => _history.Redo();
    internal string TestChanges => _changes.Text;
    internal string TestNew => _new.Text;
    internal void TestAppend() => _append.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal void TestTake() => _take.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal void TestUndo() => _undo.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal void TestDrop() => _dropUnknown.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal void TestSetup() => _setup.IsExpanded = true;
}
