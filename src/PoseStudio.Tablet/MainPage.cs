using System.Collections.ObjectModel;
using System.Diagnostics;
using Switch = Microsoft.Maui.Controls.Switch;
using System.Text.Json.Nodes;
using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>Hauptseite: links (quer) bzw. unten (hoch) die Einstellungen, daneben Generieren und die Ergebnisse.</summary>
public sealed partial class MainPage : ContentPage
{
    private readonly TabletSettings _t;
    private SwarmSettings S => _t.Swarm;
    private SwarmClient? _client;
    private CancellationTokenSource? _cts;
    private List<SwarmModel> _models = new(), _loras = new(), _videoModels = new();
    private bool _videoRescanned;
    private List<TemplateInfo> _templates = new();
    private readonly ObservableCollection<ResultItem> _results = new();
    private bool _suppress;

    // Bedienelemente
    private readonly Entry _url = new() { Keyboard = Keyboard.Url };
    private readonly Label _server = new() { TextColor = Ui.Muted, FontSize = 12 };
    private readonly Picker _profile = new() { Title = "Profil" };
    private readonly Image _modelImg = new() { WidthRequest = 72, HeightRequest = 72, Aspect = Aspect.AspectFill, BackgroundColor = Ui.PanelLight };
    private readonly Label _modelName = new() { TextColor = Colors.White, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 2 };
    private readonly VerticalStackLayout _loraRows = new() { Spacing = 4 };
    private readonly Entry _character = new() { Placeholder = "Charakter (z. B. aus AnimaDex)" }, _style = new() { Placeholder = "Stil / Künstler (@name)" };
    private readonly Editor _prompt = new() { HeightRequest = 180, Placeholder = "Prompt (Szene, Pose, Kleidung …)" };
    private readonly Editor _negative = new() { HeightRequest = 90, Placeholder = "Negativ-Prompt" };
    private readonly Picker _source = new() { ItemsSource = new[] { "Nur Prompt", "Posen-Vorlage aus Pose Studio", "Eigenes Bild" } };
    private readonly VerticalStackLayout _templateBox = new() { Spacing = 8 }, _imageBox = new() { Spacing = 8 }, _initBox = new() { Spacing = 8 }, _cnBox = new() { Spacing = 8 }, _aspectBox = new() { Spacing = 8 };
    private readonly Image _templateImg = new() { HeightRequest = 180, Aspect = Aspect.AspectFit, BackgroundColor = Ui.PanelLight };
    private readonly Label _templateName = new() { TextColor = Colors.White };
    private readonly Label _folderName = new() { TextColor = Ui.Muted, FontSize = 12 };
    private readonly Label _resultFolderName = new() { TextColor = Ui.Muted, FontSize = 12 };
    private readonly VerticalStackLayout _backupBox = new() { Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly Picker _look = new() { ItemsSource = TabletTemplate.LookNames };
    private readonly Image _ownImg = new() { HeightRequest = 180, Aspect = Aspect.AspectFit, BackgroundColor = Ui.PanelLight };
    private readonly Switch _useInit = new();
    private readonly Slider _creativity = new() { Minimum = 0, Maximum = 1 };
    private readonly Label _creativityText = new() { TextColor = Colors.White, WidthRequest = 44 };
    // Rauschen im Init Image (nur Posen-Vorlagen: braucht maske.png und vorlage.json aus Pose Studio ab 0.22.36)
    private readonly Slider _noiseBg = new() { Minimum = 0, Maximum = 1 }, _noiseBgGrain = new() { Minimum = 1, Maximum = 64 },
        _noiseFloor = new() { Minimum = 0, Maximum = 1 }, _noiseFloorGrain = new() { Minimum = 1, Maximum = 64 };
    private readonly Switch _noiseMono = new() { HorizontalOptions = LayoutOptions.Start };
    private readonly Label _noiseHint = new() { TextColor = Ui.Muted, FontSize = 12 };
    private readonly Slider _fileNoiseSl = new() { Minimum = 0, Maximum = 1 }, _fileNoiseGrainSl = new() { Minimum = 1, Maximum = 64 };
    private VerticalStackLayout? _sceneNoise, _fileNoise;
    private readonly Switch _useCn = new();
    private readonly Switch _refTiling = new() { HorizontalOptions = LayoutOptions.Start }, _refTurbo = new() { HorizontalOptions = LayoutOptions.Start };
    private readonly Picker _cnKind = new() { ItemsSource = new[] { "3D-Pose (anima_3dpose)", "Regionen (anima_regional)" } };
    private readonly Picker _cnModel = new() { Title = "ControlNet-Modell" };
    private readonly Label _cnHint = new() { TextColor = Ui.Muted, FontSize = 12, Text = "SwarmUI macht aus dem Bild (bei der Vorlage: aus der gewählten Darstellung) zuerst ein Steuerbild (Linien, Skizze, Tiefenkarte oder Skelett) und hält sich beim Generieren an dessen Aufbau – Farben und Stil kommen aus dem Prompt. Für Posen ist eine Pose-Studio-Vorlage (3D-Pose) deutlich genauer." };
    private readonly Picker _cnLook = new() { ItemsSource = TabletTemplate.LookNames };
    private Grid? _cnLookRow;
    private int _cnShownFor = -1;
    private List<SwarmModel> _cns = new();
    /// <summary>ControlNets, die zur Familie des gewählten Modells passen (Familie unbekannt: alle).</summary>
    private List<string> _cnIds => (FindModel(S.Model)?.Family ?? "") is var f && f != "" ? _cns.Where(c => c.Family == f).Select(c => c.Id).ToList() : _cns.Select(c => c.Id).ToList();
    private readonly Entry _cnStrength = Num(), _cnStart = Num(), _cnEnd = Num();
    private readonly Picker _format = new() { ItemsSource = TabletSettings.Formats.Select(a => a.Name).ToList() };
    private readonly Picker _orient = new() { ItemsSource = new[] { "Hochformat", "Querformat" } };
    private readonly Picker _side = new() { ItemsSource = new[] { "1024", "1152", "1280", "1408", "1536" } };
    private readonly Label _sizeText = new() { TextColor = Ui.Muted, FontSize = 12, VerticalOptions = LayoutOptions.Center };
    private readonly Stepper _count = new() { Minimum = 1, Maximum = 16, Increment = 1 };
    private readonly Label _countText = new() { TextColor = Colors.White, VerticalOptions = LayoutOptions.Center, WidthRequest = 30 };
    private readonly Entry _seed = Num(), _steps = Num(), _cfg = Num();
    private readonly Picker _sampler = new(), _scheduler = new(), _vae = new();
    /// <summary>Hinweis bei Anima-Modellen mit 40/52 Blöcken (beim Server ausgelesen).</summary>
    private readonly Label _blocksInfo = new() { FontSize = 12, TextColor = Colors.Gray, IsVisible = false };
    private readonly Entry _refControl = Num(), _refUpscale = Num(), _refSteps = Num(), _refCfg = Num();
    private readonly Picker _refUpMethod = new(), _refMethod = new(), _refModel = new();
    private readonly Label _baseText = new() { TextColor = Ui.Muted, FontSize = 12 };
    private readonly Button _generate = new() { Text = "Generieren", FontSize = 18, FontAttributes = FontAttributes.Bold, BackgroundColor = Ui.Accent, TextColor = Colors.White, HeightRequest = 56 };
    private readonly Button _cancel = new() { Text = "Abbrechen", IsEnabled = false, BackgroundColor = Ui.PanelLight, TextColor = Colors.White, HeightRequest = 56 };
    private readonly Button _clearQueue = new() { IsVisible = false, BackgroundColor = Ui.PanelLight, TextColor = Colors.White, HeightRequest = 56, FontSize = 13 };
    private readonly ProgressBar _progress = new() { ProgressColor = Ui.Accent };
    private readonly Label _status = new() { TextColor = Ui.Muted, FontSize = 13, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 2 };
    private readonly CollectionView _resultList = new() { SelectionMode = SelectionMode.None };
    private readonly Grid _root = new();
    private readonly RefreshView _settingsView;
    private readonly Grid _resultsView;

    /// <summary>Zahlenfeld: beim Antippen ist der ganze Wert markiert, sodass Tippen ihn ersetzt (erneutes Tippen setzt den Cursor).</summary>
    private static Entry Num()
    {
        var e = new Entry { Keyboard = Keyboard.Numeric, HorizontalTextAlignment = TextAlignment.End };
        e.HandlerChanged += (_, _) => (e.Handler?.PlatformView as Android.Widget.EditText)?.SetSelectAllOnFocus(true);
        // Rückfallebene, falls das Antippen die Markierung gleich wieder aufhebt
        e.Focused += (_, _) => e.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(60), () =>
        {
            if (e.IsFocused && e.SelectionLength == 0) { e.CursorPosition = 0; e.SelectionLength = e.Text?.Length ?? 0; }
        });
        return e;
    }

    public MainPage()
    {
        s_report = m => _status.Text = m;
        _t = TabletSettings.Load();
        S.TakeSegmentsFromPrompt();   // alte Prompts mit <segment:…> in Refiner-Zeilen umwandeln
        BackgroundColor = Ui.Page;
        NavigationPage.SetHasNavigationBar(this, false);
        // Ganz oben nach unten ziehen: SwarmUI liest die Modell-Ordner neu ein, danach Modelle, LoRAs usw. neu laden.
        _settingsView = new RefreshView { RefreshColor = Ui.Accent, Content = new ScrollView { Content = BuildSettings(), Padding = new Thickness(16, 4, 14, 16) } };
        _settingsView.Refreshing += async (_, _) => { try { await RefreshServerAsync(); } finally { _settingsView.IsRefreshing = false; } };
        _resultsView = BuildResults();
        _bar = BuildBar();
        _panel = BuildPanel();
        _mainArea = new Grid { BackgroundColor = Ui.Page };
        _mainArea.Add(_resultsView); _mainArea.Add(_handle);
        ShowTab(_tab);
        SetServerState(0);
        // Tag-Vorschläge ganz unten; bei offener Tastatur schiebt sich die Zeile selbst darüber (TagSuggestBar.Reposition)
        _suggest.Attach(_prompt).Attach(_negative);
        var page = new Grid { RowDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        page.Add(_root, 0, 0); page.Add(_suggest, 0, 1);
        Content = page;
        ShowSettings();
        _promptUndo.Reset();
        RefreshProfiles();
        LoadResults();
        ShowResultFolder();
        Loaded += async (_, _) => { await ShowLastCrashAsync(); CleanupOldUpdates(); await ConnectAsync(); await RestoreQueueAsync(); await LoadTemplatesAsync(false); await SyncResultsAsync(merge: true, report: false); await CheckUpdatesAsync(false); };
    }

    // ------------------------------------------------------------------ Aufbau

    private static View Header(string text) => new Label { Text = text, FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Colors.White, Margin = new Thickness(0, 0, 0, 2) };

    private static Grid Row(string label, View view, View? extra = null)
    {
        var g = new Grid { ColumnDefinitions = { new(new GridLength(150)), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        g.Add(new Label { Text = label, TextColor = Ui.Muted, VerticalOptions = LayoutOptions.Center }, 0);
        g.Add(view, 1);
        if (extra != null) g.Add(extra, 2);
        return g;
    }

    private static Grid Cols(params View[] views)
    {
        var g = new Grid { ColumnSpacing = 8 };
        for (int i = 0; i < views.Length; i++) { g.ColumnDefinitions.Add(new(GridLength.Star)); g.Add(views[i], i); }
        return g;
    }

    private static Button Btn(string text, Func<Task> act, bool accent = false)
    {
        var b = new Button { Text = text, BackgroundColor = accent ? Ui.Accent : Ui.PanelLight, TextColor = Colors.White };
        b.Clicked += async (_, _) => { try { await act(); } catch (Exception ex) { Debug.WriteLine(ex); s_report?.Invoke($"{text}: {ex.Message}"); } };
        return b;
    }

    /// <summary>Fehler aus Knopf-Aktionen in die Statuszeile (statt sie still zu verschlucken).</summary>
    private static Action<string>? s_report;

    private UndoBar _promptUndo = null!;   // Zurück/Vor am Prompt

    private Grid PromptHead()
    {
        _promptUndo = new UndoBar(_prompt);
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        g.Add(new Label { Text = "Prompt", TextColor = Ui.Muted, FontSize = 13, VerticalOptions = LayoutOptions.End }, 0);
        g.Add(_promptUndo, 1);
        return g;
    }

    private View BuildSettings()
    {
        var connect = Btn("Verbinden", ConnectAsync);
        var saveProfile = Btn("Speichern", SaveProfileAsync);
        var delProfile = Btn("Löschen", DeleteProfileAsync);
        _profile.SelectedIndexChanged += (_, _) => ProfileChanged();

        var modelTile = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 10 };
        modelTile.Add(_modelImg, 0); modelTile.Add(_modelName, 1);
        var modelTap = new TapGestureRecognizer(); modelTap.Tapped += async (_, _) => await PickModelAsync();
        modelTile.GestureRecognizers.Add(modelTap);

        _creativity.ValueChanged += (_, e) => _creativityText.Text = Ui.F(Math.Round(e.NewValue, 2));
        _count.ValueChanged += (_, e) => _countText.Text = ((int)e.NewValue).ToString();
        _source.SelectedIndexChanged += (_, _) => { if (!_suppress) { StoreCn(); _t.Source = _source.SelectedIndex; UpdateSourceUi(); } };
        _cnKind.SelectedIndexChanged += (_, _) =>
        {
            if (_suppress) return;
            int k = Math.Max(0, _cnKind.SelectedIndex);
            // Bild-Arten: Index in ImageControlKinds (bei der Vorlage nach 3D-Pose und Regionen)
            int img = _cnShownFor == 2 ? k : k - 2;
            string? m = img >= 0 ? SwarmSettings.SuggestImageControlModel(img, _cnIds)
                : k == 0 ? _cnIds.FirstOrDefault(c => c.Contains("3dpose", StringComparison.OrdinalIgnoreCase)) : null;
            if (m != null) { _suppress = true; SetItems(_cnModel, _cnIds, m, "(keins)"); _suppress = false; }
            UpdateCnExtras();
        };
        _format.SelectedIndexChanged += (_, _) => { if (!_suppress) { _t.Format = Math.Max(0, _format.SelectedIndex); _orient.IsEnabled = _t.Format != 0; UpdateSizeText(); } };
        _orient.SelectedIndexChanged += (_, _) => { if (!_suppress) { _t.Portrait = _orient.SelectedIndex != 1; UpdateSizeText(); } };
        _side.SelectedIndexChanged += (_, _) => { if (!_suppress) UpdateSizeText(); };
        _look.SelectedIndexChanged += (_, _) => { if (!_suppress) { S.Look = _look.SelectedIndex; ShowTemplate(); } };
        _useInit.Toggled += (_, _) => _creativity.IsEnabled = _useInit.IsToggled;

        var dice = Btn("🎲", () => { _seed.Text = "-1"; return Task.CompletedTask; });
        var templateButtons = Cols(Btn("Vorlage wählen …", PickTemplateAsync, true), Btn("Ordner …", PickFolderAsync), Btn("Neu laden", () => LoadTemplatesAsync(true)));
        _templateBox.Children.Add(_templateImg); _templateBox.Children.Add(_templateName); _templateBox.Children.Add(templateButtons); _templateBox.Children.Add(_folderName);
        _templateBox.Children.Add(Row("Darstellung", _look));
        _imageBox.Children.Add(_ownImg); _imageBox.Children.Add(Btn("Bild wählen …", PickImageAsync, true));
        _initBox.Children.Add(Row("Als Init Image", _useInit));
        var crea = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } }; crea.Add(_creativity, 0); crea.Add(_creativityText, 1);
        // Einstellungen erst zeigen, wenn Init Image bzw. ControlNet eingeschaltet ist
        View Valued(Slider sl, Func<double, string> fmt)
        {
            var lbl = new Label { TextColor = Colors.White, WidthRequest = 54, VerticalOptions = LayoutOptions.Center };
            sl.ValueChanged += (_, e) => { lbl.Text = fmt(e.NewValue); if (!_suppress) { StoreNoise(); SaveSoon(); } };
            lbl.Text = fmt(sl.Value);
            var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } }; g.Add(sl, 0); g.Add(lbl, 1);
            return g;
        }
        string Op(double v) => Ui.F(Math.Round(v * 20) / 20);
        string Px(double v) => $"{Math.Round(v)} px";
        _noiseMono.Toggled += (_, _) => { if (!_suppress) { StoreNoise(); SaveSoon(); } };
        // Szene/Vorlage: Rauschen getrennt nach Hintergrund und Boden; eigenes Init-Bild: ein Regler fürs ganze Bild
        _sceneNoise = new VerticalStackLayout { Spacing = 8, Children = {
            Row("Rauschen Hintergrund", Valued(_noiseBg, Op)), Row("Körnung Hintergrund", Valued(_noiseBgGrain, Px)),
            Row("Rauschen Boden", Valued(_noiseFloor, Op)), Row("Körnung Boden", Valued(_noiseFloorGrain, Px)) } };
        _fileNoise = new VerticalStackLayout { Spacing = 8, IsVisible = false, Children = {
            Row("Rauschen", Valued(_fileNoiseSl, Op)), Row("Körnung", Valued(_fileNoiseGrainSl, Px)) } };
        var initDetails = new VerticalStackLayout { Spacing = 8, Children = {
            InitSourceView(),
            Row("Creativity", crea),
            _sceneNoise, _fileNoise,
            Row("Schwarz-Weiß", _noiseMono), _noiseHint } };
        _initBox.Children.Add(initDetails);
        _cnBox.Children.Add(Row("ControlNet", _useCn));
        _cnLookRow = Row("Steuerbild aus", _cnLook);
        var cnDetails = new VerticalStackLayout { Spacing = 8, Children = { _cnHint, Row("Art", _cnKind), Row("Modell", _cnModel), _cnLookRow, Row("Stärke / Start / Ende", Cols(_cnStrength, _cnStart, _cnEnd)) } };
        _cnBox.Children.Add(cnDetails);
        initDetails.IsVisible = _useInit.IsToggled; cnDetails.IsVisible = _useCn.IsToggled;
        _useInit.Toggled += (_, e) => initDetails.IsVisible = e.Value;
        _useCn.Toggled += (_, e) => cnDetails.IsVisible = e.Value;
        _aspectBox.Children.Add(Row("Format", _format));
        _aspectBox.Children.Add(Row("Ausrichtung", _orient));

        var countRow = new HorizontalStackLayout { Spacing = 8, Children = { _countText, _count } };

        void Put(int tab, params View[] views) { foreach (var v in views) _tabPages[tab].Add(v); }
        Put(0, Section("Prompt",
                    Row("Charakter", _character, Cols(Btn("Suchen …", () => AnimaDexPage.ShowAsync(Navigation, S, ApplyAnimaDex, false)), Btn("✕", () => { S.Character = ""; S.CharacterTrigger = ""; S.CharacterTags = new(); _character.Text = ""; ShowCharacterChips(); return Task.CompletedTask; }))),
                    _charChips,
                    Row("Stil / Künstler", _style, Cols(Btn("Suchen …", () => AnimaDexPage.ShowAsync(Navigation, S, ApplyAnimaDex, true)), Btn("✕", () => { _style.Text = ""; return Task.CompletedTask; }))),
                    PromptHead(), _prompt, _figuresBox, _negative, Cols(Btn("✨ Verbessern …", () => AssistAsync()), Btn("Bild → Prompt …", ImageToPromptAsync)), Cols(Btn("⤢ Groß bearbeiten", EditPromptLargeAsync)), TagSuggestRow()), BuildSegmentSection());
        Put(1, Plain("Modell", modelTile, Btn("Modell wählen …", PickModelAsync), _blocksInfo), Plain("LoRAs", _loraRows, Btn("LoRA hinzufügen …", PickLorasAsync)));
        Put(2, new VerticalStackLayout { Spacing = 10, Padding = new Thickness(0, 10, 0, 10), Children = { Row("Quelle", _source), _templateBox, _imageBox, _initBox, _cnBox, _aspectBox } });
        Put(3, Section("Generierung",
                    Row("Seitenlänge", _side, _sizeText), Row("Anzahl", countRow), Row("Seed (-1 = zufällig)", _seed, dice),
                    Row("Steps / CFG (0 = Standard)", Cols(_steps, _cfg)), Row("Sampler", _sampler), Row("Scheduler", _scheduler), Row("VAE", _vae)), Section("Nachbessern (Refiner)",
                    Row("Refiner-Anteil / Faktor", Cols(_refControl, _refUpscale)), Row("Hochskalieren mit", _refUpMethod), Row("Methode", _refMethod), Row("Modell", _refModel),
                    Row("Steps / CFG (0 = wie oben)", Cols(_refSteps, _refCfg)),
                    SwitchRow("In Kacheln nachbessern", "Gegen Raster im Bild, meist schneller", _refTiling),
                    SwitchRow("Turbo-Modelle mit wenigen Schritten", "Bei Steps/CFG 0: 8 Steps, CFG höchstens 3", _refTurbo)));
        Put(4, new Label { Text = "Einstellungen", FontSize = 20, FontAttributes = FontAttributes.Bold, TextColor = Ui.Text, Margin = new Thickness(0, 4, 0, 0) },
            Section("Server und Profil",
                    Row("SwarmUI", _url, connect), _server,
                    Row("Profil", _profile), Cols(saveProfile, delProfile, Btn("Aus Historie …", PickHistoryAsync)), _baseText), Section("Ablage und Sicherung", _resultFolderName, Btn("Ergebnis-Ordner …", PickResultFolderAsync), BuildBackupBox()), Section("Anzeige", BuildScaleRow()), Section("Update", new Label { Text = $"Installiert: Version {AppInfo.VersionString}. Die App gleicht beim Start mit dem neuesten Release auf GitHub ab.", TextColor = Ui.Muted, FontSize = 12 },
                    Btn("Nach Updates suchen", () => CheckUpdatesAsync(true))));
        var all = new Grid();
        foreach (var pg in _tabPages) all.Add(pg);
        return all;
    }

    private Grid BuildResults()
    {
        _generate.Clicked += async (_, _) => { if (_paused && _queue.Count > 0 && _running == null) StartPump(); else await GenerateAsync(); };
        // Abbrechen: nur den laufenden Auftrag; die Warteschlange läuft danach weiter
        _cancel.Clicked += async (_, _) => { if (_running == null) return; _cts?.Cancel(); if (_client != null) try { await _client.InterruptAsync(); } catch { } };
        _clearQueue.Clicked += (_, _) => ClearQueue();
        _cancel.BackgroundColor = Ui.PanelLight; _clearQueue.BackgroundColor = Ui.PanelLight;
        _generate.BackgroundColor = Ui.Accent;
        _resultList.ItemsSource = _results;
        _resultList.ItemTemplate = new DataTemplate(() =>
        {
            var img = new Image { Aspect = Aspect.AspectFit, HeightRequest = 300, BackgroundColor = Ui.Viewport };
            img.SetBinding(Image.SourceProperty, nameof(ResultItem.Image));
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (s, _) => { if (((BindableObject)s!).BindingContext is ResultItem r && r.Done) await OpenResultAsync(r); };
            img.GestureRecognizers.Add(tap);
            var play = new Label { Text = "▶", FontSize = 34, TextColor = Colors.White, BackgroundColor = Color.FromRgba(0, 0, 0, 0.5), WidthRequest = 64, HeightRequest = 64,
                HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, InputTransparent = true };
            play.SetBinding(IsVisibleProperty, nameof(ResultItem.IsVideo));
            var imgBox = new Grid { Children = { img, play } };
            var cap = new Label { FontSize = 12, TextColor = Ui.Muted, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 2 };
            cap.SetBinding(Label.TextProperty, nameof(ResultItem.Caption));
            var refine = new Button { Text = "Nachbessern", BackgroundColor = Ui.Accent, TextColor = Colors.White, FontSize = 14, Padding = new Thickness(8, 4), CornerRadius = 10, HeightRequest = 44 };
            refine.SetBinding(IsEnabledProperty, nameof(ResultItem.CanImage));
            refine.Clicked += async (s, _) => { if (((BindableObject)s!).BindingContext is ResultItem r) await RefineAsync(r); };
            var seed = new Button { Text = "Seed", BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, FontSize = 14, Padding = new Thickness(12, 4), CornerRadius = 10, HeightRequest = 44 };
            seed.SetBinding(IsEnabledProperty, nameof(ResultItem.CanImage));
            seed.Clicked += (s, _) => { if (((BindableObject)s!).BindingContext is ResultItem r) { _seed.Text = r.Seed.ToString(); _status.Text = $"Seed {r.Seed} übernommen."; } };
            var star = new Button { BackgroundColor = Ui.PanelLight, TextColor = Color.FromArgb("#FFD24A"), FontSize = 18, Padding = new Thickness(10, 0), MinimumWidthRequest = 44, CornerRadius = 10, HeightRequest = 44 };
            star.SetBinding(Button.TextProperty, nameof(ResultItem.StarText));
            star.SetBinding(IsEnabledProperty, nameof(ResultItem.CanStar));
            star.Clicked += async (s, _) => { if (((BindableObject)s!).BindingContext is ResultItem r) await ToggleStarAsync(r); };
            var edit = new Button { Text = "✎", BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, FontSize = 18, Padding = new Thickness(10, 0), MinimumWidthRequest = 44, CornerRadius = 10, HeightRequest = 44 };
            edit.SetBinding(IsEnabledProperty, nameof(ResultItem.CanImage));
            edit.Clicked += async (s, _) => { if (((BindableObject)s!).BindingContext is ResultItem r) await InpaintAsync(r); };
            var info = new Button { Text = "ⓘ", BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, FontSize = 18, Padding = new Thickness(10, 0), MinimumWidthRequest = 44, CornerRadius = 10, HeightRequest = 44 };
            info.SetBinding(IsEnabledProperty, nameof(ResultItem.Done));
            info.Clicked += async (s, _) => { if (((BindableObject)s!).BindingContext is ResultItem r) await DetailsPage.ShowAsync(Navigation, r); };
            var video = new Button { Text = "▶", BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, FontSize = 18, Padding = new Thickness(10, 0), MinimumWidthRequest = 44, CornerRadius = 10, HeightRequest = 44 };
            video.SetBinding(IsEnabledProperty, nameof(ResultItem.CanImage));
            video.Clicked += async (s, _) => { if (((BindableObject)s!).BindingContext is ResultItem r) await VideoAsync(r); };
            var buttons = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 6 };
            buttons.Add(refine, 0); buttons.Add(edit, 1); buttons.Add(video, 2); buttons.Add(info, 3); buttons.Add(seed, 4); buttons.Add(star, 5);
            var g = new VerticalStackLayout { Spacing = 8, Children = { new Border { Content = imgBox, StrokeThickness = 0, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 } }, cap, buttons } };
            return new Border { Content = g, BackgroundColor = Ui.Panel, Stroke = Ui.Line, StrokeThickness = 1, Padding = 10, Margin = 6,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 } };
        });

        var clear = Btn("Liste leeren", ClearResultsAsync);
        clear.HeightRequest = 36; clear.MinimumHeightRequest = 36; clear.Padding = new Thickness(12, 0); clear.FontSize = 13;
        var editOwn = Btn("✎ Bild bearbeiten …", EditForeignImageAsync);
        editOwn.HeightRequest = 36; editOwn.MinimumHeightRequest = 36; editOwn.Padding = new Thickness(12, 0); editOwn.FontSize = 13;
        var head = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 12, Padding = new Thickness(6, 0, 0, 0) };
        head.Add(new Label { Text = "Ergebnisse", FontSize = 17, FontAttributes = FontAttributes.Bold, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center }, 0);
        head.Add(new Label { Text = "Antippen: groß anzeigen, teilen, in die Galerie", TextColor = Ui.Muted, FontSize = 12, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation }, 1);
        head.Add(editOwn, 2);
        head.Add(clear, 3);

        var g = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, RowSpacing = 6, Padding = new Thickness(14, 8, 34, 10) };
        g.Add(head, 0, 0); g.Add(_resultList, 0, 1);
        return g;
    }

    private bool? _landscape;

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width <= 0 || height <= 0) return;
        bool landscape = width > height;
        double side = landscape ? (_collapsed ? 84 : 440) : 0;
        int span = Math.Max(1, (int)((width - side - 48) / 330));
        if (_resultList.ItemsLayout is not GridItemsLayout gl || gl.Span != span)
            _resultList.ItemsLayout = new GridItemsLayout(span, ItemsLayoutOrientation.Vertical);
        if (_landscape == landscape) return;
        _landscape = landscape;
        _root.Children.Clear(); _root.RowDefinitions.Clear(); _root.ColumnDefinitions.Clear();
        foreach (var v in new View[] { _bar, _mainArea, _panel, _rail }) { Grid.SetRow(v, 0); Grid.SetColumn(v, 0); Grid.SetColumnSpan(v, 1); }
        _root.RowDefinitions.Add(new(GridLength.Auto));
        _profileChip.IsVisible = true;
        _generate.WidthRequest = landscape ? 170 : 140;
        SetServerState(_serverState);
        _handle.IsVisible = landscape;
        _handleArrow.Text = _collapsed ? "‹" : "›";
        _resultsView.Padding = new Thickness(14, 8, landscape ? 34 : 14, 10);
        if (landscape)
        {
            _root.RowDefinitions.Add(new(GridLength.Star));
            _root.ColumnDefinitions.Add(new(GridLength.Star));
            _root.ColumnDefinitions.Add(new(new GridLength(side)));
            _root.Add(_bar, 0, 0); Grid.SetColumnSpan(_bar, 2);
            _root.Add(_mainArea, 0, 1);
            var right = _collapsed ? (View)_rail : _panel;
            _rail.IsVisible = _collapsed; _panel.IsVisible = !_collapsed;
            _root.Add(right, 1, 1);
        }
        else
        {
            _root.RowDefinitions.Add(new(new GridLength(0.5, GridUnitType.Star)));
            _root.RowDefinitions.Add(new(new GridLength(0.5, GridUnitType.Star)));
            _rail.IsVisible = false; _panel.IsVisible = true;
            _root.Add(_bar, 0, 0); _root.Add(_mainArea, 0, 1); _root.Add(_panel, 0, 2);
        }
    }

    // ------------------------------------------------------------------ Einstellungen ↔ Oberfläche

    private static void SetItems(Picker p, IEnumerable<string>? items, string current, string empty = "(Standard)")
    {
        var list = new List<string> { empty };
        if (items != null) list.AddRange(items.Where(x => x != ""));
        if (current != "" && !list.Contains(current)) list.Add(current);
        p.ItemsSource = list;
        p.SelectedIndex = current == "" ? 0 : list.IndexOf(current);
    }

    private static string GetItem(Picker p) => p.SelectedIndex > 0 && p.SelectedItem is string s ? s : "";

    private void ShowSettings()
    {
        _suppress = true;
        S.MigrateTriggers();   // alter gemeinsamer Trigger-Schalter → je LoRA
        _url.Text = S.Url;
        _prompt.Text = S.Prompt;
        _character.Text = S.Character;
        ShowCharacterChips();
        _style.Text = S.Style;
        _negative.Text = S.Negative;
        ShowSegments();
        _source.SelectedIndex = Math.Clamp(_t.Source, 0, 2);
        _look.SelectedIndex = Math.Clamp(S.Look < 0 ? 1 : S.Look, 0, TabletTemplate.LookNames.Length - 1);
        _useInit.IsToggled = S.UseInitImage;
        ShowInitFile();
        _creativity.Value = S.Creativity; _creativityText.Text = Ui.F(Math.Round(S.Creativity, 2));
        _noiseBg.Value = S.InitNoise; _noiseBgGrain.Value = Math.Clamp(S.InitNoiseGrain, 1, 64);
        _noiseFloor.Value = S.FloorNoise; _noiseFloorGrain.Value = Math.Clamp(S.InitNoiseFloorGrain, 1, 64);
        _fileNoiseSl.Value = S.InitFileNoise; _fileNoiseGrainSl.Value = Math.Clamp(S.InitFileNoiseGrain, 1, 64);
        _noiseMono.IsToggled = S.InitNoiseMono;
        _cnShownFor = -1;   // ControlNet-Felder füllt UpdateSourceUi je nach Quelle
        _cnStrength.Text = Ui.F(S.ControlStrength); _cnStart.Text = Ui.F(S.ControlStart); _cnEnd.Text = Ui.F(S.ControlEnd);
        _format.SelectedIndex = Math.Clamp(_t.Format, 0, TabletSettings.Formats.Length - 1);
        _orient.SelectedIndex = _t.Portrait ? 0 : 1;
        _orient.IsEnabled = _format.SelectedIndex != 0;
        var sides = _side.ItemsSource.Cast<string>().ToList();
        string side = S.SideLength.ToString();
        if (!sides.Contains(side)) { sides.Add(side); _side.ItemsSource = sides; }
        _side.SelectedIndex = sides.IndexOf(side);
        _count.Value = Math.Clamp(S.Count, 1, 16); _countText.Text = ((int)_count.Value).ToString();
        _seed.Text = S.Seed.ToString(); _steps.Text = S.Steps.ToString(); _cfg.Text = Ui.F(S.Cfg);
        SetItems(_sampler, _sampler.ItemsSource?.Cast<string>().Skip(1), S.Sampler);
        SetItems(_scheduler, _scheduler.ItemsSource?.Cast<string>().Skip(1), S.Scheduler);
        SetItems(_vae, _vae.ItemsSource?.Cast<string>().Skip(1), S.Vae);
        _refControl.Text = Ui.F(S.RefinerControl); _refUpscale.Text = Ui.F(S.RefinerUpscale);
        SetItems(_refUpMethod, _refUpMethod.ItemsSource?.Cast<string>().Skip(1), S.RefinerUpscaleMethod);
        SetItems(_refMethod, _refMethod.ItemsSource?.Cast<string>().Skip(1), S.RefinerMethod);
        SetItems(_refModel, _refModel.ItemsSource?.Cast<string>().Skip(1), S.RefinerModel, "(wie das Bild)");
        _refSteps.Text = S.RefinerSteps.ToString(); _refCfg.Text = Ui.F(S.RefinerCfg); _refTiling.IsToggled = S.RefinerTiling; _refTurbo.IsToggled = S.RefineTurboAuto;
        _baseText.Text = S.Base is { Count: > 0 } b ? $"Weitere übernommene Einstellungen: {b.Count} ({string.Join(", ", b.Select(x => x.Key).Take(6))}{(b.Count > 6 ? " …" : "")})" : "";
        _suppress = false;
        ShowLoras();
        ShowModel();
        UpdateSourceUi();
    }

    private void ReadUi()
    {
        S.Url = _url.Text?.Trim() ?? S.Url;
        S.Prompt = _prompt.Text ?? "";
        S.Character = _character.Text ?? "";
        S.Style = _style.Text ?? "";
        S.CharacterEdited();   // von Hand ein anderer Charakter?
        if (S.TakeSegmentsFromPrompt(true)) { _prompt.Text = S.Prompt; ShowSegments(); }   // eingefügte <segment:…> werden zu Refinern
        S.Negative = _negative.Text ?? "";
        _t.Source = Math.Max(0, _source.SelectedIndex);
        S.Look = Math.Max(0, _look.SelectedIndex);
        S.UseInitImage = _useInit.IsToggled;
        S.Creativity = Math.Round(_creativity.Value, 2);
        StoreNoise();
        StoreCn();
        S.ControlStrength = Ui.PD(_cnStrength.Text, 1); S.ControlStart = Ui.PD(_cnStart.Text, 0); S.ControlEnd = Ui.PD(_cnEnd.Text, 1);
        _t.Format = Math.Max(0, _format.SelectedIndex);
        _t.Portrait = _orient.SelectedIndex != 1;
        S.SideLength = Math.Clamp((int)Ui.PD(_side.SelectedItem as string, S.SideLength), 256, 4096);
        S.Count = (int)_count.Value;
        S.Seed = long.TryParse(_seed.Text?.Trim(), out var seed) ? seed : -1;
        S.Steps = Math.Max(0, (int)Ui.PD(_steps.Text, 0)); S.Cfg = Math.Max(0, Ui.PD(_cfg.Text, 0));
        S.Sampler = GetItem(_sampler); S.Scheduler = GetItem(_scheduler); S.Vae = GetItem(_vae);
        S.RefinerControl = Ui.PD(_refControl.Text, 0.1); S.RefinerUpscale = Ui.PD(_refUpscale.Text, 2);
        S.RefinerUpscaleMethod = GetItem(_refUpMethod); S.RefinerMethod = GetItem(_refMethod); S.RefinerModel = GetItem(_refModel);
        S.RefinerSteps = Math.Max(0, (int)Ui.PD(_refSteps.Text, 0)); S.RefinerCfg = Math.Max(0, Ui.PD(_refCfg.Text, 0)); S.RefinerTiling = _refTiling.IsToggled; S.RefineTurboAuto = _refTurbo.IsToggled;
    }

    public void SaveState()
    {
        ReadUi();
        _t.Save();
    }

    protected override void OnDisappearing() { base.OnDisappearing(); SaveState(); }

    /// <summary>ControlNet-Felder für die Quelle füllen: Vorlage = 3D-Pose/Regionen (Renderbilder), eigenes Bild = Arten mit Preprocessor.</summary>
    private void ShowCn(int src)
    {
        if (src == _cnShownFor) return;
        _cnShownFor = src;
        if (src != 1 && src != 2) return;
        bool old = _suppress; _suppress = true;
        if (src == 1)
        {
            _cnKind.ItemsSource = new[] { "3D-Pose (anima_3dpose)", "Regionen (anima_regional)" }.Concat(SwarmSettings.ImageControlKinds.Select(k => k.Name)).ToList();
            _cnKind.SelectedIndex = S.ControlFromImage ? 2 + Math.Clamp(S.TemplateControlKind, 0, SwarmSettings.ImageControlKinds.Length - 1) : S.ControlRegions ? 1 : 0;
            _cnLook.SelectedIndex = Math.Clamp(S.ControlLook, 0, TabletTemplate.LookNames.Length - 1);
            _useCn.IsToggled = S.UseControlNet;
            SetItems(_cnModel, _cnIds, S.ControlModel, "(keins)");
        }
        else
        {
            _cnKind.ItemsSource = SwarmSettings.ImageControlKinds.Select(k => k.Name).ToList();
            _cnKind.SelectedIndex = Math.Clamp(S.ImageControlKind, 0, SwarmSettings.ImageControlKinds.Length - 1);
            _useCn.IsToggled = S.ImageUseControlNet;
            if (S.ImageControlModel == "" && SwarmSettings.SuggestImageControlModel(S.ImageControlKind, _cnIds) is { } m) S.ImageControlModel = m;
            SetItems(_cnModel, _cnIds, S.ImageControlModel, "(keins)");
        }
        _suppress = old;
        UpdateCnExtras();
    }

    /// <summary>Hinweis und Darstellungs-Auswahl nur bei Bild-Arten (eigenes Bild bzw. Vorlage mit Linien/Skizze/Tiefe/Pose).</summary>
    private void UpdateCnExtras()
    {
        bool tplImage = _cnShownFor == 1 && _cnKind.SelectedIndex >= 2;
        _cnHint.IsVisible = _cnShownFor == 2 || tplImage;
        if (_cnLookRow != null) _cnLookRow.IsVisible = tplImage;
    }

    /// <summary>ControlNet-Felder in die Einstellungen der gerade angezeigten Quelle zurückschreiben.</summary>
    private void StoreCn()
    {
        if (_cnShownFor == 1)
        {
            int k = Math.Max(0, _cnKind.SelectedIndex);
            S.UseControlNet = _useCn.IsToggled; S.ControlRegions = k == 1; S.ControlFromImage = k >= 2; S.ControlModel = GetItem(_cnModel);
            if (k >= 2) S.TemplateControlKind = k - 2;
            S.ControlLook = Math.Max(0, _cnLook.SelectedIndex);
        }
        else if (_cnShownFor == 2)
        {
            S.ImageUseControlNet = _useCn.IsToggled; S.ImageControlKind = Math.Max(0, _cnKind.SelectedIndex); S.ImageControlModel = GetItem(_cnModel);
        }
    }

    private void UpdateSourceUi()
    {
        int src = Math.Max(0, _source.SelectedIndex);
        _templateBox.IsVisible = src == 1;
        UpdateNoiseHint();
        _imageBox.IsVisible = src == 2;
        _initBox.IsVisible = src != 0;
        _cnBox.IsVisible = src == 1 || src == 2;
        ShowCn(src);
        _aspectBox.IsVisible = src == 0;
        if (src == 1) ShowTemplate(); else _ = LoadRegionsAsync();
        if (src == 2) _ownImg.Source = Preview(_t.ImagePath);
        UpdateSizeText();
    }

    /// <summary>Seitenverhältnis: aus der Vorlage bzw. dem eigenen Bild, sonst aus der Auswahl.</summary>
    private double CurrentAspect()
    {
        try
        {
            int src = Math.Max(0, _source.SelectedIndex);
            byte[]? data = src == 1 && CurrentTemplate() is { } t && (InitUri(t) ?? t.Files.GetValueOrDefault(TabletTemplate.PoseFile)) is { } u ? AndroidStore.Read(u)
                : src == 2 && _t.ImagePath != null && File.Exists(_t.ImagePath) ? File.ReadAllBytes(_t.ImagePath) : null;
            if (data != null && AndroidStore.ImageSize(data) is var (w, h) && w > 0 && h > 0) return (double)w / h;
        }
        catch { }
        return _t.AspectValue();
    }

    private void UpdateSizeText()
    {
        var probe = new SwarmSettings { SideLength = Math.Clamp((int)Ui.PD(_side.SelectedItem as string, S.SideLength), 256, 4096) };
        var (w, h) = probe.SizeFor(CurrentAspect());
        _sizeText.Text = $"→ {w} × {h}";
    }

    private void ShowModel()
    {
        var m = FindModel(S.Model);
        _modelName.Text = string.IsNullOrWhiteSpace(S.Model) ? "(Standardmodell von SwarmUI)" : m != null ? Path.GetFileNameWithoutExtension(m.Name) : S.Model;
        _modelImg.Source = Ui.Web(m?.PreviewUrl);
        ShowBlocks(m);
        BuildFiguresBox();
    }

    private void ShowBlocks(SwarmModel? m)
    {
        _blocksInfo.IsVisible = false;
        if (m == null || !AnimaBlocks.IsAnima(m)) return;
        var client = _client;
        int b = AnimaBlocks.Of(m, S.ModelBlocks, client == null ? null : client.Detected);
        _blocksInfo.Text = AnimaBlocks.Info(b, client?.Detected(m) != null || S.ModelBlocks.ContainsKey(m.Id));
        _blocksInfo.IsVisible = _blocksInfo.Text != "";
        // noch nicht beim Server abgefragt: im Hintergrund auslesen, dann Anzeige erneuern
        if (client != null && !client.BlocksQueried(m))
            _ = client.DetectBlocksAsync(m.Name).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() => { if (FindModel(S.Model) == m) ShowBlocks(m); }));
    }

    private SwarmModel? FindModel(string id) => _models.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || x.Name.Equals(id, StringComparison.OrdinalIgnoreCase)
                                                                             || Path.GetFileNameWithoutExtension(x.Name).Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Schalter „Trigger“ je LoRA: gewählte Trigger-Wörter anhängen (aus = nichts, die Auswahl bleibt).</summary>
    private View TriggerToggle(SwarmLora l, Action refresh)
    {
        var sw = new Switch { IsToggled = l.Trigger ?? true, VerticalOptions = LayoutOptions.Center };
        sw.Toggled += (_, e) => { l.Trigger = e.Value; SaveSoon(); refresh(); };
        return new VerticalStackLayout
        {
            VerticalOptions = LayoutOptions.Center, Spacing = 0,
            Children = { new Label { Text = "Trigger", FontSize = 10, TextColor = Ui.Muted, HorizontalOptions = LayoutOptions.Center }, sw }
        };
    }

    /// <summary>Kurzanzeige der gewählten Trigger-Wörter; antippen öffnet die Auswahl.</summary>
    private View TagSummary(SwarmLora l, Action refresh)
    {
        var info = _loras.FirstOrDefault(x => x.Id.Equals(l.Name, StringComparison.OrdinalIgnoreCase));
        var all = S.TagChoice(l.Name)?.All() ?? new();
        string text = l.Trigger == false ? "Trigger aus"
                    : all.Count > 0 ? "+ " + string.Join(", ", all)
                    : info != null && string.IsNullOrWhiteSpace(info.Trigger) ? "keine Trigger-Wörter in den Metadaten – eigene eintragen"
                    : "keine Tags gewählt – antippen zum Auswählen";
        var lbl = new Label { Text = text + "  ✎", FontSize = 12, TextColor = l.Trigger != false && all.Count > 0 ? Ui.Accent : Ui.Muted, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 2 };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => { await LoraTagsPage.ShowAsync(Navigation, S, l.Name, info); SaveSoon(); refresh(); };
        lbl.GestureRecognizers.Add(tap);
        return lbl;
    }

    private void ShowLoras()
    {
        _loraRows.Children.Clear();
        if (S.Loras.Count == 0) _loraRows.Children.Add(new Label { Text = "Keine LoRAs.", TextColor = Ui.Muted });
        foreach (var l in S.Loras.ToList())
        {
            var info = _loras.FirstOrDefault(x => x.Id.Equals(l.Name, StringComparison.OrdinalIgnoreCase));
            var img = new Image { WidthRequest = 44, HeightRequest = 44, Aspect = Aspect.AspectFill, Source = Ui.Web(info?.PreviewUrl), BackgroundColor = Ui.PanelLight };
            var name = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Spacing = 1, Children = {
                new Label { Text = info?.Short ?? l.Name, TextColor = Colors.White, FontSize = 13, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 },
                TagSummary(l, ShowLoras) } };
            var val = new Label { Text = Ui.F(l.Weight), TextColor = Colors.White, WidthRequest = 40, VerticalOptions = LayoutOptions.Center };
            var slider = new Slider { Minimum = -1, Maximum = 2, Value = l.Weight, WidthRequest = 150, VerticalOptions = LayoutOptions.Center };
            slider.ValueChanged += (_, e) => { l.Weight = Math.Round(e.NewValue * 20) / 20; val.Text = Ui.F(l.Weight); };
            var del = new Button { Text = "✕", BackgroundColor = Ui.PanelLight, TextColor = Colors.White, WidthRequest = 44, Padding = 0 };
            del.Clicked += (_, _) => { S.Loras.Remove(l); ShowLoras(); };
            var g = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 6 };
            g.Add(img, 0); g.Add(name, 1); g.Add(slider, 2); g.Add(val, 3); g.Add(TriggerToggle(l, ShowLoras), 4); g.Add(del, 5);
            _loraRows.Children.Add(g);
        }
    }

    // ------------------------------------------------------------------ Verbindung, Auswahl

    private async Task EditPromptLargeAsync()
    {
        if (await PromptEditorPage.ShowAsync(Navigation, _prompt.Text ?? "", _negative.Text ?? "", () => S.TagSuggest, _promptUndo.History.Clone()) is { } r)
        {
            _prompt.Text = r.Prompt; _negative.Text = r.Negative;
            ReadUi(); _t.Save();
        }
    }

    /// <summary>Bild wählen und vom Sprachmodell als Prompt beschreiben lassen.</summary>
    private async Task ImageToPromptAsync()
    {
        if (await PickImageFileAsync("Bild für den Prompt wählen") is not { } file) return;
        var data = await ReadAllAsync(file);
        await AssistAsync(await Task.Run(() => ForeignImage.ToJpeg(data)));
    }

    /// <summary>Prompt mit einem Sprachmodell überarbeiten; mit Bild: aus dem Bild schreiben lassen.</summary>
    private async Task AssistAsync(byte[]? jpeg = null)
    {
        ReadUi();
        bool pose = _t.Source != 0 && (S.UseInitImage || S.UseControlNet);
        var r = new AssistRequest(jpeg == null ? AssistMode.Improve : AssistMode.Image, S.Prompt, "", _client?.FamilyOf(S.Model) ?? "", S.Character, S.Style, pose, S.MainTriggerTags(), jpeg);
        if (await PromptAssistPage.ShowAsync(Navigation, S.Llm, r, async () => await PickImageFileAsync("Bild wählen") is { } f ? await ReadAllAsync(f) : null) is { } text) { _prompt.Text = text; ReadUi(); }
        _t.Save();
    }

    private async Task RefreshServerAsync()
    {
        if (_client != null)
        {
            _server.Text = "SwarmUI liest Modelle neu ein …";
            try { await _client.TriggerRefreshAsync(); } catch (Exception ex) { _status.Text = "Neu einlesen fehlgeschlagen: " + ex.Message; }
        }
        await ConnectAsync();
        _status.Text = _server.Text;
    }

    private async Task ConnectAsync()
    {
        ReadUi();
        if (_running == null) _client?.Dispose();   // laufender Auftrag behält seine Verbindung
        _client = new SwarmClient(S.Url) { ModelBlocks = S.ModelBlocks };
        _server.Text = "Verbinde …";
        SetServerState(1);
        try
        {
            string ver = await _client.ConnectAsync();
            var all = await _client.ListModelsAsync("Stable-Diffusion");
            _videoModels = VideoModels.VideoModelsOf(all);
            _models = all.Where(m => VideoModels.FamilyOf(m) == null).ToList();   // Videomodelle nur im Videofenster
            _loras = await _client.ListModelsAsync("LoRA");
            var vaes = await _client.ListModelsAsync("VAE");
            var cns = await _client.ListModelsAsync("ControlNet");
            var values = await _client.ListParamValuesAsync(new[] { "sampler", "scheduler", "refinerupscalemethod", "refinermethod", "vae", "yolomodelinternal" });
            _yolos = values.GetValueOrDefault("yolomodelinternal") ?? new();
            SwarmSettings.PersonYolo = SwarmSettings.FindPersonYolo(_yolos);
            ShowSegments();
            _server.Text = $"Verbunden mit SwarmUI {ver}: {_models.Count} Modelle, {_loras.Count} LoRAs.";
            SetServerState(2);
            ReadUi();
            SetItems(_sampler, values.GetValueOrDefault("sampler"), S.Sampler);
            SetItems(_scheduler, values.GetValueOrDefault("scheduler"), S.Scheduler);
            SetItems(_refUpMethod, values.GetValueOrDefault("refinerupscalemethod"), S.RefinerUpscaleMethod);
            SetItems(_refMethod, values.GetValueOrDefault("refinermethod"), S.RefinerMethod);
            SetItems(_refModel, _models.Select(m => m.Id).OrderBy(x => x, StringComparer.OrdinalIgnoreCase), S.RefinerModel, "(wie das Bild)");
            SetItems(_vae, SwarmClient.VaeChoices(values.GetValueOrDefault("vae"), vaes), S.Vae);
            _cns = cns;
            if (S.ControlModel == "" && _cnIds.FirstOrDefault(c => c.Contains("3dpose", StringComparison.OrdinalIgnoreCase)) is { } pose) S.ControlModel = pose;
            _cnShownFor = -1;
            ShowCn(Math.Max(0, _source.SelectedIndex));
            ShowModel();
            ShowLoras();
            _ = SyncStarsAsync();
        }
        catch (Exception ex)
        {
            _server.Text = "Keine Verbindung: " + ex.Message;
            SetServerState(0);
        }
    }

    private async Task PickModelAsync()
    {
        if (_models.Count == 0) { await DisplayAlertAsync("Modell", "Noch keine Verbindung zu SwarmUI.", "OK"); return; }
        var tiles = _models.Select(m => new Tile { Label = Path.GetFileNameWithoutExtension(m.Name), Sub = m.Title, Image = Ui.Web(m.PreviewUrl), Tag = m }).ToList();
        var pick = await TilePickerPage.ShowAsync(Navigation, new TilePickerPage("Modell", tiles, t => ((SwarmModel)t.Tag).Folder, tileWidth: 190, imageHeight: 240));
        if (pick?.Tag is SwarmModel m)
        {
            ReadUi();
            string oldFamily = FindModel(S.Model)?.Family ?? "";
            S.Model = m.Id;
            if (S.SwitchFamily(oldFamily, m.Family))
            {
                // andere Modellfamilie (z. B. Anima → Illustrious): VAE und ControlNet der neuen Familie, neu = VAE None
                _suppress = true; SetItems(_vae, _vae.ItemsSource?.Cast<string>().Skip(1), S.Vae); _suppress = false;
                var fit = _cnIds;
                // Vorlage ohne anima_3dpose (z. B. Illustrious): Tiefe aus dem Renderbild per Preprocessor, passendes Modell wählen
                if (S.ControlModel == "" && fit.Count > 0 && !fit.Any(c => c.Contains("3dpose", StringComparison.OrdinalIgnoreCase)))
                {
                    S.ControlFromImage = true; S.ControlRegions = false; S.TemplateControlKind = 2; S.ControlLook = 0;
                    S.ControlModel = SwarmSettings.SuggestImageControlModel(2, fit) ?? fit[0];
                }
                _status.Text = $"Modellfamilie {SwarmModel.FamilyLabel(m.Family)}: VAE „{(S.Vae == "" ? "(Standard)" : S.Vae)}“, ControlNet „{(S.ControlModel == "" ? "(keins)" : S.ControlModel)}“"
                             + (fit.Count == 0 ? " – kein passendes ControlNet installiert." : ".");
            }
            _cnShownFor = -1;
            ShowCn(Math.Max(0, _source.SelectedIndex));
            ShowModel();
        }
    }

    private async Task PickLorasAsync()
    {
        if (_loras.Count == 0) { await DisplayAlertAsync("LoRA", "Noch keine Verbindung zu SwarmUI.", "OK"); return; }
        var tiles = _loras.Select(l => new Tile
        {
            Label = l.Short, Sub = string.IsNullOrWhiteSpace(l.Trigger) ? l.Folder : "Trigger: " + l.Trigger, Image = Ui.Web(l.PreviewUrl), Tag = l,
            Marked = S.Loras.Any(x => x.Name.Equals(l.Id, StringComparison.OrdinalIgnoreCase))
        }).ToList();
        await TilePickerPage.ShowAsync(Navigation, new TilePickerPage("LoRAs", tiles, t => ((SwarmModel)t.Tag).Folder, multi: true, onPick: t =>
        {
            var l = (SwarmModel)t.Tag;
            if (!S.Loras.Any(x => x.Name.Equals(l.Id, StringComparison.OrdinalIgnoreCase))) S.Loras.Add(new SwarmLora { Name = l.Id, Weight = 0.8, Trigger = true });
        }));
        ShowLoras();
    }

    private async Task PickHistoryAsync()
    {
        if (_client == null) return;
        try
        {
            _status.Text = "Lade Historie …";
            var list = await _client.ListHistoryAsync(300);
            _status.Text = "";
            var tiles = list.Where(h => h.Params != null).Select(h => new Tile
            {
                Label = h.Params?["model"]?.ToString() ?? "", Sub = h.OriginalPrompt ?? h.Params?["prompt"]?.ToString(), Image = Ui.Web(h.PreviewUrl), Tag = h
            }).ToList();
            var page = new TilePickerPage("Einstellungen aus der SwarmUI-Historie übernehmen", tiles, tileWidth: 200, imageHeight: 260,
                option: "Nur Prompts übernehmen", optionValue: _t.HistoryPromptsOnly);
            var pick = await TilePickerPage.ShowAsync(Navigation, page);
            _t.HistoryPromptsOnly = page.OptionChecked;
            if (pick?.Tag is not SwarmHistoryImage hi || hi.Params == null) return;
            ReadUi();
            if (page.OptionChecked) S.ImportPromptsFrom(hi.Params, hi.OriginalPrompt);
            else S.ImportFrom(hi.Params, hi.OriginalPrompt);
            ShowSettings();
            _status.Text = (page.OptionChecked ? "Prompts übernommen aus " : "Einstellungen übernommen aus ") + Path.GetFileName(hi.Src);
        }
        catch (Exception ex) { _status.Text = "Historie nicht lesbar: " + ex.Message; }
    }

    // ------------------------------------------------------------------ Vorlagen, eigenes Bild

    private TemplateInfo? CurrentTemplate() => _templates.FirstOrDefault(t => t.Name == _t.TemplateName) ?? _templates.FirstOrDefault();

    private string? InitUri(TemplateInfo t)
    {
        int look = Math.Clamp(_look.SelectedIndex < 0 ? 1 : _look.SelectedIndex, 0, TabletTemplate.InitFiles.Length - 1);
        return t.Files.GetValueOrDefault(TabletTemplate.InitFiles[look]) ?? TabletTemplate.InitFiles.Select(t.Files.GetValueOrDefault).FirstOrDefault(x => x != null);
    }

    private void ShowTemplate()
    {
        _folderName.Text = _t.TemplateFolder == null ? "Noch kein Ordner gewählt: „Ordner …“ – den synchronisierten Export-Ordner (oder seinen Unterordner „Tablet“) wählen."
            : $"Ordner: {AndroidStore.FolderLabel(_t.TemplateFolder)} · {_templates.Count} Vorlage(n)";
        var t = CurrentTemplate();
        _templateName.Text = t?.Display ?? "Keine Vorlage – in Pose Studio „Tablet“ klicken.";
        string? uri = t != null ? InitUri(t) ?? t.Preview : null;
        _templateImg.Source = uri != null ? ImageSource.FromStream(() => AndroidStore.Open(uri)) : null;
        UpdateSizeText();
        UpdateNoiseHint();
        _ = LoadRegionsAsync();
    }

    private void StoreNoise()
    {
        S.InitNoise = Math.Round(_noiseBg.Value * 20) / 20; S.InitNoiseGrain = (int)Math.Round(_noiseBgGrain.Value);
        S.InitNoiseFloor = Math.Round(_noiseFloor.Value * 20) / 20; S.InitNoiseFloorGrain = (int)Math.Round(_noiseFloorGrain.Value);
        S.InitNoiseMono = _noiseMono.IsToggled;
        S.InitFileNoise = Math.Round(_fileNoiseSl.Value * 20) / 20; S.InitFileNoiseGrain = (int)Math.Round(_fileNoiseGrainSl.Value);
    }

    private void UpdateNoiseHint()
    {
        var t = CurrentTemplate();
        int src = Math.Max(0, _source.SelectedIndex);
        bool photo = src == 2 || src == 1 && S.InitFromFile;   // Init Image ist ein fremdes Bild (keine Szene/Vorlage)
        if (_initSrcView != null) _initSrcView.IsVisible = src == 1;   // zweite Bildwahl nur bei Posen-Vorlagen
        if (_sceneNoise != null) _sceneNoise.IsVisible = !photo;
        if (_fileNoise != null) _fileNoise.IsVisible = photo;
        _noiseHint.Text = photo ? "Rauschen liegt gleichmäßig über dem ganzen eigenen Bild, auch über dem Motiv. Oft wirkt eine höhere Creativity gezielter."
            : _source.SelectedIndex != 1 ? "Rauschen gibt es nur bei Posen-Vorlagen (dort bleibt die Figur frei)."
            : t != null && !t.Files.ContainsKey(TabletTemplate.MaskFile) ? "Diese Vorlage ist älter und hat keine Figurmaske – für Rauschen in Pose Studio neu mit „Tablet“ exportieren."
            : "Grobe Körnung (16–32 px) mit etwa 0.3 bringt mehr Hintergrund; feines Rauschen wird gern zum Muster.";
    }

    private async Task PickFolderAsync()
    {
        var tree = await AndroidStore.PickFolderAsync();
        if (tree == null) return;
        _t.TemplateFolder = tree;
        _t.Save();
        await LoadTemplatesAsync(true);
    }

    private async Task LoadTemplatesAsync(bool report)
    {
        if (_t.TemplateFolder == null) { if (_source.SelectedIndex == 1) ShowTemplate(); return; }
        try
        {
            string tree = _t.TemplateFolder;
            _templates = await Task.Run(() => AndroidStore.ListTemplates(tree));
            if (report) _status.Text = $"{_templates.Count} Vorlage(n) gefunden.";
        }
        catch (Exception ex) { _templates = new(); _status.Text = "Vorlagen-Ordner nicht lesbar: " + ex.Message; }
        if (_source.SelectedIndex == 1) ShowTemplate();
    }

    private async Task PickTemplateAsync()
    {
        await LoadTemplatesAsync(false);
        if (_templates.Count == 0) { await DisplayAlertAsync("Vorlagen", _t.TemplateFolder == null ? "Bitte zuerst den Ordner wählen." : "Im Ordner liegen keine Vorlagen. In Pose Studio auf „Tablet“ klicken und die Synchronisation abwarten.", "OK"); return; }
        var tiles = _templates.Select(t => new Tile
        {
            Label = t.Display, Image = t.Preview is { } p ? ImageSource.FromStream(() => AndroidStore.Open(p)) : null, Tag = t, Marked = t.Name == _t.TemplateName
        }).ToList();
        var pick = await TilePickerPage.ShowAsync(Navigation, new TilePickerPage("Posen-Vorlage", tiles, tileWidth: 220, imageHeight: 260));
        if (pick?.Tag is TemplateInfo ti) { _t.TemplateName = ti.Name; ShowTemplate(); }
    }

    private async Task PickImageAsync()
    {
        if (await PickImageFileAsync("Bild wählen") is not { } file) return;
        await UseImageAsync(await ReadAllAsync(file), file.FileName);
    }

    private const string PickGallery = "Galerie", PickFiles = "Dateien (auch Netzlaufwerk/SMB)";

    /// <summary>Bild wählen: aus der Galerie oder über die Android-Dateiauswahl. Die zeigt auch Netzlaufwerke, wenn eine App sie
    /// einhängt (z. B. „CIFS Documents Provider“ für SMB-Freigaben).</summary>
    private async Task<FileResult?> PickImageFileAsync(string title)
    {
        string? how = await DisplayActionSheetAsync(title, "Abbrechen", null, PickGallery, PickFiles);
        try
        {
            if (how == PickGallery)
                return (await MediaPicker.Default.PickPhotosAsync(new MediaPickerOptions { Title = title, SelectionLimit = 1 }))?.FirstOrDefault();
            if (how == PickFiles)
                return await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = title, FileTypes = FilePickerFileType.Images });
        }
        catch (Exception ex) { _status.Text = "Bild konnte nicht gewählt werden: " + ex.Message; }
        return null;
    }

    private static async Task<byte[]> ReadAllAsync(FileResult f)
    {
        await using var s = await f.OpenReadAsync();
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms);
        return ms.ToArray();
    }

    /// <summary>Gewähltes Bild in den App-Speicher kopieren – jedes Mal unter neuem Namen (sonst zeigt die Bildanzeige aus dem
    /// Zwischenspeicher noch das alte Bild). Nicht lesbare Bilder (z. B. abgebrochene Übertragung vom Netzlaufwerk) melden.</summary>
    private async Task<string?> StoreImageAsync(string prefix, byte[] data, string? name)
    {
        var (w, h) = data.Length > 0 ? AndroidStore.ImageSize(data) : (0, 0);
        if (w <= 0 || h <= 0)
        {
            await DisplayAlertAsync("Bild nicht lesbar", $"„{name ?? "Bild"}“ ({data.Length:N0} Bytes) lässt sich nicht als Bild öffnen. Bei einem Netzlaufwerk: Verbindung prüfen und erneut wählen.", "OK");
            return null;
        }
        foreach (var old in Directory.GetFiles(FileSystem.AppDataDirectory, prefix + ".*").Concat(Directory.GetFiles(FileSystem.AppDataDirectory, prefix + "_*")))
            try { File.Delete(old); } catch { }
        string ext = data.Length > 2 && data[0] == 0xFF ? ".jpg" : data.Length > 11 && data[8] == 'W' && data[9] == 'E' ? ".webp" : ".png";
        string path = Path.Combine(FileSystem.AppDataDirectory, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss_fff}{ext}");
        await File.WriteAllBytesAsync(path, data);
        _status.Text = $"Bild übernommen: {name ?? Path.GetFileName(path)} ({w}×{h})";
        return path;
    }

    /// <summary>Vorschau eines gewählten Bildes. Über die Datei laden: die Bildanzeige verkleinert dann auf Vorschaugröße.
    /// (Aus den Bytes geladen würde ein großes Foto in voller Auflösung dekodiert – das sprengte schon beim Start den Speicher.)
    /// Ein neues Bild hat immer einen neuen Dateinamen, also zeigt die Anzeige kein altes aus dem Zwischenspeicher.</summary>
    private static ImageSource? Preview(string? path) => path != null && File.Exists(path) ? ImageSource.FromFile(path) : null;

    private async Task UseImageAsync(byte[] data, string? name = null)
    {
        if (await StoreImageAsync("eigenes_bild", data, name) is not { } path) return;
        _t.ImagePath = path;
        _suppress = true; _source.SelectedIndex = 2; _suppress = false;
        _t.Source = 2;
        _ownImg.Source = null;
        UpdateSourceUi();
    }

    // ------------------------------------------------------------------ Profile

    private void RefreshProfiles(string? select = null)
    {
        _suppress = true;
        var names = new[] { "–" }.Concat(S.Profiles.Keys.OrderBy(k => k)).ToList();
        _profile.ItemsSource = names;
        _profile.SelectedIndex = select != null ? Math.Max(0, names.IndexOf(select)) : 0;
        _suppress = false;
    }

    private void ProfileChanged()
    {
        if (_suppress || _profile.SelectedIndex <= 0 || _profile.SelectedItem is not string name || !S.Profiles.TryGetValue(name, out var p)) return;
        S.ApplyProfile(p);
        ShowSettings();
        _status.Text = $"Profil „{name}“ geladen.";
    }

    private async Task SaveProfileAsync()
    {
        ReadUi();
        string current = _profile.SelectedIndex > 0 ? _profile.SelectedItem as string ?? "" : "";
        var name = await DisplayPromptAsync("Profil speichern", "Name des Profils:", "Speichern", "Abbrechen", initialValue: current == "" ? "Mein Profil" : current);
        if (string.IsNullOrWhiteSpace(name)) return;
        S.Profiles[name.Trim()] = S.CloneProfile();
        RefreshProfiles(name.Trim());
        _t.Save();
        _status.Text = $"Profil „{name.Trim()}“ gespeichert.";
    }

    private async Task DeleteProfileAsync()
    {
        if (_profile.SelectedIndex <= 0 || _profile.SelectedItem is not string name) return;
        if (!await DisplayAlertAsync("Profil", $"Profil „{name}“ löschen?", "Löschen", "Abbrechen")) return;
        S.Profiles.Remove(name);
        RefreshProfiles();
        _t.Save();
    }

    // ------------------------------------------------------------------ Generieren

    private async Task<bool> EnsureClientAsync()
    {
        if (_client == null || !_client.BaseUrl.Equals(new SwarmClient(S.Url).BaseUrl, StringComparison.OrdinalIgnoreCase) || _models.Count == 0) await ConnectAsync();
        return _client != null;
    }

    private async Task GenerateAsync()
    {
        ReadUi();
        _t.Save();
        if (!await EnsureClientAsync()) return;
        int src = _t.Source;
        var s = S.CloneProfile();
        s.LoraTagChoices = S.LoraTagChoices;   // gehört nicht zum Profil, wird aber für die Trigger-Wörter gebraucht
        string init = "", what;
        string? cn = null;
        try
        {
            double aspect = CurrentAspect();
            var (w, h) = s.SizeFor(aspect);
            if (src == 1)
            {
                var t = CurrentTemplate() ?? throw new InvalidOperationException("Keine Posen-Vorlage gewählt.");
                if (await OwnInitAsync(s, w, h) is { } ownInit) init = Ui.DataUrl(ownInit);
                else if (s.UseInitImage)
                {
                    byte[] img = AndroidStore.Read(InitUri(t) ?? throw new InvalidOperationException("Die Vorlage enthält kein Init Image."));
                    var ns = s.InitNoiseSettings();
                    if (ns.Active && t.Files.GetValueOrDefault(TabletTemplate.MaskFile) is { } maskUri)
                    {
                        double hz = 0.5;
                        try { if (t.Files.GetValueOrDefault(TabletTemplate.InfoFile) is { } iu) hz = System.Text.Json.JsonSerializer.Deserialize<TabletTemplate.Info>(AndroidStore.Read(iu))?.Horizon ?? 0.5; } catch { }
                        byte[] mask = AndroidStore.Read(maskUri);
                        img = await Task.Run(() => AndroidStore.AddNoise(img, mask, hz, ns));
                    }
                    init = Ui.DataUrl(img);
                }
                if (s.UseControlNet && s.ControlFromImage)
                {
                    // Bild-Art: gewählte Darstellung der Vorlage (z. B. Strichzeichnung) als Steuerbild, SwarmUI-Preprocessor macht daraus Linien/Tiefe …
                    string file = TabletTemplate.InitFiles[Math.Clamp(s.ControlLook, 0, TabletTemplate.InitFiles.Length - 1)];
                    string uri = t.Files.GetValueOrDefault(file) ?? InitUri(t) ?? throw new InvalidOperationException("Die Vorlage enthält kein Bild für das Steuerbild.");
                    cn = Ui.DataUrl(AndroidStore.Read(uri));
                    s.ControlPreprocessor = SwarmSettings.ImageControlKinds[Math.Clamp(s.TemplateControlKind, 0, SwarmSettings.ImageControlKinds.Length - 1)].Preprocessor;
                }
                else if (s.UseControlNet)
                {
                    string file = s.ControlRegions ? TabletTemplate.RegionsFile : TabletTemplate.PoseFile;
                    cn = Ui.DataUrl(AndroidStore.Read(t.Files.GetValueOrDefault(file) ?? throw new InvalidOperationException($"Die Vorlage enthält kein {file}.")));
                }
                if (!s.UseInitImage && !s.UseControlNet) _status.Text = "Hinweis: weder Init Image noch ControlNet – die Pose wird nicht verwendet.";
                what = $"{t.Display}, {w}×{h}";
            }
            else if (src == 2)
            {
                if (_t.ImagePath == null || !File.Exists(_t.ImagePath)) throw new InvalidOperationException("Kein eigenes Bild gewählt.");
                byte[] own = await File.ReadAllBytesAsync(_t.ImagePath);
                // Das eigene Bild ist hier selbst das Init Image (eine zweite Init-Bild-Auswahl gibt es nur bei Posen-Vorlagen);
                // das Rauschen fürs eigene Bild gilt auch hier – gleichmäßig übers ganze Bild
                if (s.UseInitImage)
                {
                    var ns = s.InitFileNoiseSettings();
                    init = Ui.DataUrl(ns.Active ? await Task.Run(() => AndroidStore.AddNoise(own, null, SwarmSettings.NoHorizon, ns)) : own);
                }
                s.UseControlNet = s.ImageUseControlNet && s.ImageControlModel != "";
                if (s.UseControlNet)
                {
                    var kind = SwarmSettings.ImageControlKinds[Math.Clamp(s.ImageControlKind, 0, SwarmSettings.ImageControlKinds.Length - 1)];
                    cn = Ui.DataUrl(own);
                    s.ControlModel = s.ImageControlModel;
                    s.ControlPreprocessor = kind.Preprocessor;
                }
                else if (s.ImageUseControlNet) _status.Text = "Hinweis: kein ControlNet-Modell gewählt – ControlNet bleibt aus.";
                what = $"eigenes Bild, {w}×{h}";
            }
            else
            {
                s.UseInitImage = false; s.UseControlNet = false;
                what = $"{w}×{h}";
            }
            if (s.UseInitImage && s.InitFromFile && src == 1) what += ", eigenes Init-Bild";
            if (s.UseInitImage && (src == 2 || s.InitFromFile && src == 1) && s.InitFileNoise > 0) what += $", Rauschen {Ui.F(s.InitFileNoise)}";
            if (s.UseInitImage) what += $", Creativity {Ui.F(s.Creativity)}";
            if (s.UseInitImage && !s.InitFromFile && src == 1 && s.InitNoiseSettings().Active && CurrentTemplate()?.Files.ContainsKey(TabletTemplate.MaskFile) == true)
                what += $", Rauschen {Ui.F(s.InitNoise)}/{Ui.F(s.FloorNoise)}";
            if (s.UseControlNet) what += s.ControlPreprocessor != null
                ? $", {SwarmSettings.ImageControlKinds[Math.Clamp(src == 1 ? s.TemplateControlKind : s.ImageControlKind, 0, SwarmSettings.ImageControlKinds.Length - 1)].Name.Split(' ')[0]} {Ui.F(s.ControlStrength)}"
                : $", ControlNet {Ui.F(s.ControlStrength)}";
            var regions = src == 1 ? TemplateRegions : null;
            if (s.UsesRegional(regions)) what += s.SameCharacter ? $", Character Sheet ({regions!.Count})" : $", Prompt je Figur ({regions!.Count})";
            var p = s.BuildParams(init, w, h, cn, regions, CurrentFamily, src == 1 ? _templateViews : null);
            await RunAsync(p, s.Count, what);
        }
        catch (Exception ex) { _status.Text = "Fehler: " + ex.Message; }
    }

    private async Task RefineAsync(ResultItem item)
    {
        var sentNow = item.Sent;
        if (sentNow == null) { _status.Text = "Für dieses Bild sind keine Einstellungen gespeichert."; return; }
        ReadUi();
        if (!await EnsureClientAsync()) return;
        string? Fam(string id) => _models.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || m.Name.Equals(id, StringComparison.OrdinalIgnoreCase))?.Family;
        var turbo = TurboModels.Lookup(_models);
        // bearbeitete Bilder: das fertige Bild nachbessern, nicht nur den Maskenausschnitt
        string? img = Inpaint.IsInpaint(sentNow) && item.LocalPath is { } lp && File.Exists(lp) ? Ui.DataUrl(await File.ReadAllBytesAsync(lp)) : null;
        var p = S.BuildRefine(sentNow, item.Seed, Fam, turbo, img);
        await RunAsync(p, 1, $"Nachgebessert (Seed {item.Seed}, ×{Ui.F(S.RefinerUpscale)}, Refiner {Ui.F(S.RefinerControl * 100)} %"
                             + (S.RefinerModel != "" ? $", Modell {Path.GetFileName(S.RefinerModel)}" : "")
                             + (S.RefineTurbo(sentNow, turbo) ? S.RefineTurboNote(p) : "") + ")");
    }

    /// <summary>Inpaint-Seite für ein Ergebnis öffnen; Grundlage sind die Parameter, mit denen es entstand (sonst die aktuellen Einstellungen).</summary>
    private async Task InpaintAsync(ResultItem item)
    {
        if (item.LocalPath == null || !File.Exists(item.LocalPath)) { _status.Text = "Die Bilddatei fehlt."; return; }
        ReadUi();
        JsonObject baseParams;
        if (item.Sent is { } sent) baseParams = sent;
        else
        {
            var s = S.CloneProfile();
            s.LoraTagChoices = S.LoraTagChoices;   // gehört nicht zum Profil, wird aber für die Trigger-Wörter gebraucht
            s.UseInitImage = false; s.UseControlNet = false;
            baseParams = s.BuildParams("", 1024, 1024, null);
        }
        await OpenInpaintAsync(item.LocalPath, baseParams, null);
    }

    /// <summary>Fremdes Bild (Galerie, Dateien, SMB) im Bearbeiter öffnen. Prompt, Modell und LoRAs kommen aus den Metadaten des
    /// Bildes, wenn es welche hat (SwarmUI, A1111), sonst aus den aktuellen Einstellungen – ohne deren Prompt.</summary>
    private async Task EditForeignImageAsync()
    {
        if (await PickImageFileAsync("Bild bearbeiten") is not { } file) return;
        try
        {
            _status.Text = "Bild wird vorbereitet …";
            var data = await ReadAllAsync(file);
            var meta = ImageMeta.Read(data);
            var (path, note) = await Task.Run(() => ForeignImage.Prepare(data, file.FileName));
            ReadUi();
            var s = S.CloneProfile();
            s.LoraTagChoices = S.LoraTagChoices;   // gehört nicht zum Profil, wird aber für die Trigger-Wörter gebraucht
            s.UseInitImage = false; s.UseControlNet = false;
            var baseParams = Inpaint.ForeignBase(s.BuildParams("", 1024, 1024, null), meta);
            string info = string.Join(" · ", new[] { note, ImageMeta.Describe(meta) }.Where(x => x != ""));
            if (meta == null) info = string.Join(" · ", new[] { note, "Keine Bilddaten gefunden: Modell aus den aktuellen Einstellungen, Prompt leer." }.Where(x => x != ""));
            _status.Text = "";
            await OpenInpaintAsync(path, baseParams, info);
        }
        catch (Exception ex) { _status.Text = "Bild bearbeiten: " + ex.Message; }
    }

    private async Task OpenInpaintAsync(string path, JsonObject baseParams, string? note)
    {
        try
        {
            await InpaintPage.ShowAsync(Navigation, path, baseParams,
                async (p, count, what, done) => { if (await EnsureClientAsync()) await RunAsync(p, count, what, done); else throw new InvalidOperationException("Keine Verbindung zu SwarmUI."); },
                () => (_progress.Progress, _status.Text ?? ""), PickInpaintModelAsync, note,
                async () => await PickImageFileAsync("Bild einfügen") is { } f ? (await ReadAllAsync(f), f.FileName) : null);
        }
        catch (Exception ex) { _status.Text = "Fehler: " + ex.Message; }
    }

    /// <summary>Modell für den Bearbeiter wählen. Andere Familie als das Bild: deren zuletzt genutzte VAE (sonst die im Modell enthaltene).</summary>
    private async Task<InpaintPage.ModelPick?> PickInpaintModelAsync(string imageModel)
    {
        if (_models.Count == 0) await ConnectAsync();
        if (_models.Count == 0) { await DisplayAlertAsync("Modell", "Noch keine Verbindung zu SwarmUI.", "OK"); return null; }
        var tiles = new List<Tile> { new() { Label = "Wie das Bild", Sub = imageModel == "" ? "Standardmodell" : Path.GetFileName(imageModel), Tag = "" } };
        tiles.AddRange(_models.Select(m => new Tile { Label = Path.GetFileNameWithoutExtension(m.Name), Sub = m.Title, Image = Ui.Web(m.PreviewUrl), Tag = m }));
        var pick = await TilePickerPage.ShowAsync(Navigation, new TilePickerPage("Modell für die Bearbeitung", tiles, t => t.Tag is SwarmModel sm ? sm.Folder : "", tileWidth: 190, imageHeight: 240));
        if (pick == null) return null;
        if (pick.Tag is not SwarmModel m) return new InpaintPage.ModelPick("", "", null);
        string oldFam = FindModel(imageModel)?.Family ?? "", newFam = m.Family;
        string? vae = null;
        if (newFam != "" && oldFam != newFam)
            vae = S.VaeByFamily.GetValueOrDefault(newFam) ?? (FindModel(S.Model)?.Family == newFam ? S.Vae : SwarmSettings.AutoVae);
        return new InpaintPage.ModelPick(m.Id, Path.GetFileNameWithoutExtension(m.Name), vae);
    }

    // ------------------------------------------------------------------ Warteschlange

    /// <summary>Ein Auftrag: Parameter (Seed schon gewürfelt), Platzhalter-Kacheln in der Ergebnisliste.</summary>
    private sealed record Job(JsonObject P, int Count, string What, long BaseSeed, List<ResultItem> Pending, Action<IReadOnlyList<ResultItem>>? Done = null);
    /// <summary>Auftrag, dessen Verbindung abriss, nachdem er schon bei SwarmUI war. SwarmUI arbeitet ihn trotzdem zu Ende (getestet) –
    /// die Bilder werden aus der Historie nachgeholt (erkannt an Seed und Prompt). Erst wenn die Sitzung <see cref="Session"/> nichts
    /// mehr rechnet und trotzdem Bilder fehlen, wird der Rest neu eingereiht.</summary>
    private sealed record LostJob(JsonObject P, int Count, string What, long BaseSeed, DateTime Since, List<ResultItem> Pending, HashSet<long> Found, bool Requeue, string? Session);
    private readonly List<Job> _queue = new();
    private readonly List<LostJob> _lost = new();
    private Job? _running;
    private bool _paused, _recovering, _askedNotify, _restored;
    private static string QueueFile => Path.Combine(FileSystem.AppDataDirectory, "queue.json");

    /// <summary>Auftrag einreihen – „Generieren“ bleibt bedienbar, die Aufträge laufen nacheinander.</summary>
    private Task RunAsync(JsonObject p, int count, string what, Action<IReadOnlyList<ResultItem>>? done = null)
    {
        // Zufallsseed selbst würfeln: so ist der Seed jedes Bildes bekannt (Nachbessern und Nachholen brauchen ihn)
        if ((p["seed"]?.GetValue<long>() ?? -1) < 0) p["seed"] = (long)Random.Shared.Next(1, int.MaxValue);
        _queue.Add(new Job(p, count, what, p["seed"]!.GetValue<long>(), AddPlaceholders(count, "In der Warteschlange: " + what), done));
        _resultList.ScrollTo(0, position: ScrollToPosition.Start, animate: false);
        if (_running != null) _status.Text = $"Eingereiht: {what}";
        _ = AskNotificationsAsync();
        StartPump();
        return Task.CompletedTask;
    }

    private List<ResultItem> AddPlaceholders(int count, string caption, int at = 0)
    {
        var list = new List<ResultItem>();
        for (int i = 0; i < count; i++) { var it = new ResultItem { Caption = caption }; list.Add(it); _results.Insert(Math.Min(at + i, _results.Count), it); }
        return list;
    }

    /// <summary>Warteschlange (wieder) anlaufen lassen – auch nach einer Pause wegen fehlender Verbindung.</summary>
    private void StartPump()
    {
        _paused = false;
        SaveQueue();
        if (_running == null && _queue.Count > 0) _ = PumpAsync();
        UpdateQueueUi();
    }

    private async Task PumpAsync()
    {
        while (!_paused && _queue.Count > 0)
        {
            var job = _queue[0];
            _queue.RemoveAt(0);
            _running = job;
            SaveQueue();
            UpdateQueueUi();
            try { await ExecuteAsync(job); }
            finally { _running = null; SaveQueue(); }
        }
        UpdateQueueUi();
    }

    private void UpdateQueueUi()
    {
        int waiting = _queue.Count;
        _cancel.IsEnabled = _running != null;
        _clearQueue.IsVisible = waiting > 0;
        _clearQueue.Text = $"{waiting} wartend  ✕";
        _generate.Text = _running == null ? (_paused && waiting > 0 ? $"Fortsetzen ({waiting})" : "Generieren") : waiting > 0 ? $"Einreihen ({waiting} warten)" : "Einreihen";
        UpdateKeepAlive();
    }

    /// <summary>Solange etwas läuft, wartet oder nachgeholt wird: Vordergrund-Dienst, damit Android die App im Hintergrund nicht einfriert.</summary>
    private void UpdateKeepAlive()
    {
        int lost = _lost.Sum(l => l.Pending.Count(x => !x.Done));
        if (_running != null) GenerationService.Show($"Generiere: {_running.What}" + (_queue.Count > 0 ? $" · {_queue.Count} warten" : ""));
        else if (_queue.Count > 0 && !_paused) GenerationService.Show($"{_queue.Count} Auftrag/Aufträge in der Warteschlange");
        else if (lost > 0) GenerationService.Show($"Hole {lost} Bild(er) vom Server nach");
        else GenerationService.Stop();
    }

    /// <summary>Android 13+: einmal um Erlaubnis für die Fortschritts-Benachrichtigung bitten (ohne läuft der Dienst trotzdem).</summary>
    private async Task AskNotificationsAsync()
    {
        if (_askedNotify || !OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        _askedNotify = true;
        try
        {
            if (await Permissions.CheckStatusAsync<Permissions.PostNotifications>() != PermissionStatus.Granted)
                await Permissions.RequestAsync<Permissions.PostNotifications>();
        }
        catch { }
    }

    private void ClearQueue()
    {
        foreach (var job in _queue) foreach (var it in job.Pending) _results.Remove(it);
        _queue.Clear();
        _paused = false;
        SaveQueue();
        _status.Text = "Warteschlange geleert." + (_running != null ? " Der laufende Auftrag läuft weiter." : "");
        UpdateQueueUi();
    }

    /// <summary>App kommt zurück in den Vordergrund: angehaltene Warteschlange fortsetzen, verlorene Bilder nachholen.</summary>
    public void OnAppResumed()
    {
        if (_paused && _queue.Count > 0 && _running == null) StartPump();
        _ = RecoverLostAsync();
    }

    private async Task ExecuteAsync(Job job)
    {
        var (p, _, what, baseSeed, pending, _) = job;
        var client = _client;
        if (client == null) { RequeueAndPause(job, "Keine Verbindung zu SwarmUI"); return; }
        var cts = _cts = new CancellationTokenSource();
        foreach (var it in pending) it.Caption = "Warte auf SwarmUI …";
        _progress.Progress = 0;
        string Queued() => _queue.Count > 0 ? $" · {_queue.Count} in der Warteschlange" : "";
        // Anima 2.9B/3.8B: LoRAs/ControlNets durch die umgebauten Kopien ersetzen; fehlende Kopien melden
        await client.DetectBlocksAsync(p["model"]?.ToString());
        var blockNotes = client.AdaptBlocks(p);
        string blockNote = blockNotes.Count > 0 ? "  ⚠ " + string.Join(" ", blockNotes) : "";
        _status.Text = "Generiere: " + what + blockNote + Queued();
        var sw = Stopwatch.StartNew();
        var progress = new Progress<SwarmProgress>(pr =>
        {
            _progress.Progress = pr.Overall;
            if (pr.Status != null) _status.Text = pr.Status + Queued();
            if (pr.PreviewDataUrl != null && pending.FirstOrDefault(x => !x.Done) is { } first)
            {
                try { first.Image = Ui.Web(pr.PreviewDataUrl); first.Caption = $"läuft … {pr.Overall:P0}"; } catch { }
            }
        });
        try
        {
            var res = await client.GenerateAsync(p, progress, cts.Token);
            for (int i = 0; i < res.Count; i++)
            {
                ResultItem item;
                if (i < pending.Count) item = pending[i];
                else
                {
                    item = new ResultItem();
                    int at = pending.Count > 0 && _results.IndexOf(pending[^1]) is >= 0 and var last ? last + 1 : 0;
                    _results.Insert(Math.Min(at, _results.Count), item);
                    pending.Add(item);
                }
                var bytes = await client.DownloadAsync(res[i].Path);
                long? known = ResultStore.SeedFrom(res[i].Metadata);
                if (known is null or < 0) known = await client.LookupSeedAsync(res[i].Path);
                long seed = known is >= 0 ? known.Value : baseSeed + i;
                await FillResultAsync(item, bytes, res[i].Path, seed, p, what.Contains("Seed") ? what : $"{what} · Seed {seed}", i);
            }
            foreach (var left in pending.Where(x => !x.Done)) _results.Remove(left);
            SaveIndex();
            try { job.Done?.Invoke(pending.Where(x => x.Done).ToList()); } catch { }
            _status.Text = $"Fertig: {res.Count} Bild(er) in {sw.Elapsed.TotalSeconds:F0} s – auch in der SwarmUI-Historie." + blockNote + Queued();
        }
        catch (Exception) when (cts.IsCancellationRequested)
        {
            foreach (var left in pending.Where(x => !x.Done)) _results.Remove(left);
            _status.Text = "Abgebrochen." + Queued();
        }
        catch (SwarmConnectionException ex) when (!ex.Started)
        {
            // Auftrag kam nie bei SwarmUI an: zurück an den Anfang der Warteschlange, anhalten bis die Verbindung wieder da ist
            RequeueAndPause(job, ex.Message);
        }
        catch (Exception ex) when (ex is SwarmConnectionException or HttpRequestException or IOException or System.Net.WebSockets.WebSocketException or OperationCanceledException)
        {
            // Verbindung weg, während SwarmUI schon arbeitete (z. B. App im Hintergrund eingefroren): Bilder später aus der Historie holen
            var left = pending.Where(x => !x.Done).ToList();
            if (left.Count > 0)
            {
                foreach (var it in left) { it.Caption = "Verbindung unterbrochen – hole Bild vom Server …"; it.Image = null; }
                _lost.Add(new LostJob(p, job.Count, what, baseSeed, DateTime.UtcNow, left, pending.Where(x => x.Done).Select(x => x.Seed).ToHashSet(), true, client.SessionId));
            }
            if (pending.Any(x => x.Done)) SaveIndex();
            _status.Text = "Verbindung unterbrochen – SwarmUI rechnet weiter, die Bilder werden aus der Historie geholt." + Queued();
            SaveQueue();
            _ = RecoverLostAsync();
        }
        catch (Exception ex)
        {
            foreach (var left in pending.Where(x => !x.Done)) _results.Remove(left);
            _status.Text = "Fehler: " + ex.Message + Queued();
        }
        finally
        {
            _progress.Progress = 0;
        }
    }

    private void RequeueAndPause(Job job, string why)
    {
        foreach (var it in job.Pending) { it.Caption = "Angehalten: " + job.What; it.Image = null; }
        _queue.Insert(0, job);
        _paused = true;
        SaveQueue();
        _status.Text = $"{why} – Warteschlange angehalten. „Fortsetzen“ tippen, sobald SwarmUI erreichbar ist.";
    }

    /// <summary>Fertiges Bild in eine Platzhalter-Kachel übernehmen und lokal (samt Seed/Parametern) speichern.</summary>
    private async Task FillResultAsync(ResultItem item, byte[] bytes, string serverPath, long seed, JsonObject sent, string caption, int index)
    {
        item.LocalPath = Path.Combine(AndroidStore.ResultsFolder, $"swarm_{DateTime.Now:yyyyMMdd_HHmmss}_{index}{ResultStore.ExtensionOf(serverPath)}");
        await File.WriteAllBytesAsync(item.LocalPath, bytes);
        if (ResultStore.IsVideo(item.LocalPath) && PosterFrom(sent) is { } poster)
            await File.WriteAllBytesAsync(ResultStore.PosterOf(item.LocalPath), poster);   // Standbild für die Kachel = Startbild des Videos
        item.Image = ResultItem.TileImageOf(item.LocalPath);
        item.Seed = seed;
        item.Sent = sent;
        item.Caption = caption;
        item.ServerPath = serverPath;
        item.Done = true;
        ResultStore.Save(item.LocalPath, item.Caption, item.Seed, item.Sent, item.ServerPath);
    }

    // ------------------------------------------------------------------ Nachholen

    /// <summary>Verlorene Aufträge in der SwarmUI-Historie suchen (alle 10 s). Was noch fehlt, wenn SwarmUI für die Sitzung
    /// nichts mehr rechnet, wird neu eingereiht – solange der Server nicht antwortet, wird nur gewartet.</summary>
    private async Task RecoverLostAsync()
    {
        if (_recovering || _lost.Count == 0) return;
        _recovering = true;
        try
        {
            while (_lost.Count > 0)
            {
                if (_client == null) try { await ConnectAsync(); } catch { }
                if (_client is { } client)
                {
                    List<SwarmHistoryImage>? hist = null;
                    try { hist = await client.ListHistoryAsync(150); } catch { }
                    if (hist != null)
                        foreach (var lj in _lost.ToList())
                            try { await TryRecoverAsync(client, lj, hist); } catch { }
                }
                bool requeued = false;
                var finished = new List<LostJob>();
                foreach (var lj in _lost.Where(l => DateTime.UtcNow - l.Since > TimeSpan.FromSeconds(20)).ToList())
                {
                    // SwarmUI noch beschäftigt (oder nicht erreichbar)? Dann weiter warten.
                    if (_client is not { } c) continue;
                    try { if (lj.Session != null && await c.SessionBusyAsync(lj.Session) > 0) continue; }
                    catch { continue; }
                    finished.Add(lj);
                }
                // Letzter Blick in die Historie, nachdem SwarmUI fertig ist
                if (finished.Count > 0 && _client is { } c2)
                    try { var h = await c2.ListHistoryAsync(150); foreach (var lj in finished) await TryRecoverAsync(c2, lj, h); } catch { finished.Clear(); }
                foreach (var lj in finished.Where(_lost.Contains))
                {
                    var open = lj.Pending.Where(x => !x.Done).ToList();
                    _lost.Remove(lj);
                    var missing = Enumerable.Range(0, lj.Count).Select(i => lj.BaseSeed + i).Where(sd => !lj.Found.Contains(sd)).ToList();
                    if (lj.Requeue && open.Count > 0 && missing.Count > 0)
                    {
                        // Platzhalter behalten und als neuen Auftrag (nur die fehlenden Bilder, gleiche Seeds) vorne einreihen
                        var p = lj.P.DeepClone().AsObject();
                        int n = Math.Min(open.Count, missing.Count);
                        p["images"] = n; p["seed"] = missing[0];
                        foreach (var it in open.Skip(n)) _results.Remove(it);
                        foreach (var it in open.Take(n)) it.Caption = "In der Warteschlange (neu): " + lj.What;
                        _queue.Insert(0, new Job(p, n, lj.What, missing[0], open.Take(n).ToList()));
                        requeued = true;
                        _status.Text = $"{n} Bild(er) von „{lj.What}“ gingen beim Verbindungsabbruch verloren – neu eingereiht.";
                    }
                    else
                    {
                        foreach (var it in open) _results.Remove(it);
                        if (open.Count > 0) _status.Text = $"{open.Count} Bild(er) von „{lj.What}“ gingen beim Verbindungsabbruch verloren.";
                    }
                }
                if (requeued) StartPump();
                SaveQueue();
                UpdateQueueUi();
                if (_lost.Count == 0) break;
                await Task.Delay(TimeSpan.FromSeconds(10));
            }
        }
        finally { _recovering = false; }
    }

    private async Task TryRecoverAsync(SwarmClient client, LostJob lj, List<SwarmHistoryImage> hist)
    {
        string want = Norm(lj.P["prompt"]?.ToString());
        var have = _results.Where(r => r.ServerPath != null).Select(r => client.RelativePath(r.ServerPath!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int found = 0;
        foreach (var h in hist)
        {
            if (lj.Pending.All(x => x.Done)) break;
            if (h.Params is not { } prm || !long.TryParse(prm["seed"]?.ToString(), out long seed)) continue;
            if (seed < lj.BaseSeed || seed >= lj.BaseSeed + lj.Count) continue;
            if (Norm(prm["prompt"]?.ToString()) != want && Norm(h.OriginalPrompt) != want) continue;
            if (!SameValue(lj.P, prm, "width") || !SameValue(lj.P, prm, "height")) continue;
            if (lj.P.ContainsKey("refinercontrolpercentage") != prm.ContainsKey("refinercontrolpercentage")) continue;
            if (!have.Add(client.RelativePath(h.Src))) continue;
            var item = lj.Pending.First(x => !x.Done);
            lj.Found.Add(seed);
            var bytes = await client.DownloadAsync(h.Src);
            await FillResultAsync(item, bytes, h.Src, seed, lj.P, lj.What.Contains("Seed") ? lj.What : $"{lj.What} · Seed {seed}", (int)(seed - lj.BaseSeed));
            found++;
        }
        if (found > 0)
        {
            SaveIndex();
            _status.Text = $"{found} Bild(er) von „{lj.What}“ aus der SwarmUI-Historie nachgeholt.";
        }
        if (lj.Pending.All(x => x.Done)) _lost.Remove(lj);

        static string Norm(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        static bool SameValue(JsonObject a, JsonObject b, string key) =>
            a[key] is not JsonNode x || b[key] is not JsonNode y || x.ToString() == y.ToString();
    }

    // ------------------------------------------------------------------ Warteschlange speichern

    /// <summary>Warteschlange und verlorene Aufträge sichern – falls Android die App im Hintergrund beendet.
    /// Der laufende Auftrag wird als „verloren“ vermerkt (beim nächsten Start aus der Historie nachholen).</summary>
    private void SaveQueue()
    {
        try
        {
            static JsonObject J(JsonObject p, int count, string what, long seed) =>
                new() { ["p"] = p.DeepClone(), ["count"] = count, ["what"] = what, ["seed"] = seed };
            var lost = new JsonArray();
            foreach (var l in _lost) { var o = J(l.P, l.Count, l.What, l.BaseSeed); o["open"] = l.Pending.Count(x => !x.Done); o["since"] = l.Since; o["session"] = l.Session; lost.Add(o); }
            if (_running is { } r) { var o = J(r.P, r.Count, r.What, r.BaseSeed); o["open"] = r.Pending.Count(x => !x.Done); o["since"] = DateTime.UtcNow; o["session"] = _client?.SessionId; lost.Add(o); }
            var waiting = new JsonArray();
            foreach (var j in _queue) waiting.Add(J(j.P, j.Count, j.What, j.BaseSeed));
            if (lost.Count == 0 && waiting.Count == 0) { if (File.Exists(QueueFile)) File.Delete(QueueFile); return; }
            File.WriteAllText(QueueFile, new JsonObject { ["waiting"] = waiting, ["lost"] = lost }.ToJsonString());
        }
        catch { }
    }

    /// <summary>Beim Start: Aufträge wiederherstellen, die beim letzten Mal noch liefen oder warteten.</summary>
    private async Task RestoreQueueAsync()
    {
        if (_restored) return;
        _restored = true;
        JsonObject? o = null;
        try { if (File.Exists(QueueFile)) o = JsonNode.Parse(File.ReadAllText(QueueFile)) as JsonObject; } catch { }
        if (o == null) return;
        foreach (var l in o["lost"] as JsonArray ?? new JsonArray())
        {
            if (l?["p"] is not JsonObject p) continue;
            int open = l["open"]?.GetValue<int>() ?? 0;
            if (open <= 0) continue;
            string what = l["what"]?.ToString() ?? "";
            int count = l["count"]?.GetValue<int>() ?? open; long seed = l["seed"]?.GetValue<long>() ?? 0;
            _lost.Add(new LostJob(p.DeepClone().AsObject(), count, what, seed, l["since"]?.GetValue<DateTime>() ?? DateTime.UtcNow,
                AddPlaceholders(open, "Unterbrochen – hole Bild vom Server …"), Enumerable.Range(0, Math.Max(0, count - open)).Select(i => seed + i).ToHashSet(), false, l["session"]?.ToString()));
        }
        var waiting = (o["waiting"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(w => w["p"] is JsonObject).ToList();
        bool resume = (waiting.Count > 0 || _lost.Count > 0) && await DisplayAlertAsync("Warteschlange",
            $"Beim letzten Mal waren noch {waiting.Count + _lost.Count} Auftrag/Aufträge offen – Android hat die App vermutlich im Hintergrund beendet. "
            + "Fertige Bilder holt die App aus der SwarmUI-Historie. Den Rest erneut generieren?", "Fortsetzen", "Verwerfen");
        for (int i = 0; i < _lost.Count; i++) _lost[i] = _lost[i] with { Requeue = resume };
        if (resume)
        {
            foreach (var w in waiting)
            {
                int count = w["count"]?.GetValue<int>() ?? 1;
                string what = w["what"]?.ToString() ?? "";
                _queue.Add(new Job(w["p"]!.DeepClone().AsObject(), count, what, w["seed"]?.GetValue<long>() ?? 0,
                    AddPlaceholders(count, "In der Warteschlange: " + what, _results.Count(r => !r.Done))));
            }
        }
        StartPump();
        _ = RecoverLostAsync();
    }

    // ------------------------------------------------------------------ Ergebnisse

    private List<string> ListedPaths() => _results.Where(r => r.Done && r.LocalPath != null).Select(r => r.LocalPath!).ToList();

    private void SaveIndex()
    {
        ResultStore.SaveIndex(AndroidStore.ResultsFolder, ListedPaths());
        _ = SyncResultsAsync(merge: false, report: false);
    }

    private void LoadResults()
    {
        _results.Clear();
        foreach (var r in ResultStore.LoadLight(AndroidStore.ResultsFolder))   // ohne „sent“ – das kommt bei Bedarf aus der Begleitdatei
            _results.Add(new ResultItem { LocalPath = r.Path, Caption = r.Caption, Seed = r.Seed, SentInFile = true, ServerPath = r.ServerPath, Starred = r.Starred, Done = true, Image = ResultItem.TileImageOf(r.Path) });
    }

    private View BuildBackupBox()
    {
        _backupBox.Children.Add(new Label
        {
            TextColor = Ui.Muted, FontSize = 12,
            Text = "Einstellungen sichern: Server, Profile, Prompts, LoRAs und Generierungswerte als Datei „einstellungen.json“ im Ergebnis-Ordner ablegen. "
                 + "Sicherung laden: diese Werte zurückholen – z. B. nach einer Neuinstallation oder auf dem zweiten Tablet (dort denselben synchronisierten Ordner wählen). "
                 + "Die App speichert ihre Einstellungen ohnehin automatisch; das hier ist nur die Kopie zum Mitnehmen."
        });
        _backupBox.Children.Add(Cols(Btn("Einstellungen sichern", ExportSettingsAsync), Btn("Sicherung laden", ImportSettingsAsync)));
        return _backupBox;
    }

    /// <summary>AnimaDex-Auswahl übernehmen: Charakter bzw. Stil wird ersetzt.</summary>
    private void ApplyAnimaDex(AnimaDexEntry entry, string text)
    {
        if (entry.IsArtist) { _style.Text = text; S.Style = text; }
        else { S.CharacterTags = entry.Tags.Select(AnimaDexClient.EscapeParens).ToList(); S.CharacterTrigger = entry.PromptText(false); S.Character = text; _character.Text = text; ShowCharacterChips(); }
        _t.Save();
    }

    /// <summary>AnimaDex-Eintrag an der Cursorstelle des Prompts einfügen (Cursor am Ende/im Refine-Teil: am Anfang), mit Kommas abgetrennt.</summary>
    private void InsertIntoPrompt(string text)
    {
        string cur = _prompt.Text ?? "";
        int pos = AnimaDexClient.SmartInsertPos(cur, _prompt.CursorPosition);
        var (t, caret) = AnimaDexClient.InsertIntoPrompt(cur, pos, text);
        _prompt.Text = t;
        _prompt.CursorPosition = caret;
        S.Prompt = t;
    }

    // ------------------------------------------------------------------ Update

    private bool _updating;

    /// <summary>Mit dem neuesten GitHub-Release abgleichen; nach Rückfrage APK laden und den Android-Installer öffnen.
    /// manual = über den Knopf (meldet auch „aktuell“ und Fehler, ignoriert „überspringen“).</summary>
    /// <summary>APKs der früheren eingebauten Update-Funktion aus dem Cache löschen.</summary>
    private static void CleanupOldUpdates()
    {
        try { string dir = Path.Combine(FileSystem.CacheDirectory, "update"); if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (_updating) return;
        _updating = true;
        try
        {
            Update.UpdateInfo info;
            try { info = await Update.UpdateChecker.GetLatestAsync(); }
            catch (Exception ex) { if (manual) await DisplayAlertAsync("Update", "Update-Prüfung fehlgeschlagen: " + ex.Message, "OK"); return; }
            var current = Update.UpdateChecker.ParseVersion(AppInfo.VersionString) ?? new Version(0, 0, 0);
            if (!Update.UpdateChecker.IsNewer(info, current))
            {
                if (manual) await DisplayAlertAsync("Update", $"Die App ist aktuell (Version {current.ToString(3)}).", "OK");
                return;
            }
            if (!manual && _t.SkipUpdateVersion == info.Tag) return;
            bool busy = _running != null || _queue.Count > 0 || _lost.Count > 0;
            if (busy && !manual) return;   // beim nächsten Start bzw. über den Knopf

            // Nur Hinweis, kein eigener Download/Installer: eine App, die selbst APKs lädt und installieren darf, stuft Google Play Protect
            // als verdächtig ein. Installiert wird über Obtainium oder den Browser (Release-Seite).
            const string open = "Release-Seite öffnen", skip = "Diese Version überspringen";
            string notes = Update.UpdateChecker.ShortNotes(info.Notes, 500);
            string? pick = await DisplayActionSheetAsync($"Version {info.VersionText} ist verfügbar (installiert {current.ToString(3)}). Aktualisieren über Obtainium oder die APK von der Release-Seite.\n\n{notes}", "Später", null, open, skip);
            if (pick == skip) { _t.SkipUpdateVersion = info.Tag; SaveState(); return; }
            if (pick != open) return;
            await Launcher.Default.OpenAsync(new Uri(info.PageUrl));
        }
        catch (Exception ex) { _status.Text = "Update fehlgeschlagen: " + ex.Message; }
        finally { _updating = false; }
    }

    private void ShowResultFolder()
    {
        _resultFolderName.Text = _t.ResultFolder == null
            ? "Ergebnisse liegen nur in der App. Mit „Ergebnis-Ordner …“ einen synchronisierten Ordner wählen – die Bilder landen dann in dessen Unterordner „SwarmUI-Tablet“ und überstehen auch eine Neuinstallation."
            : !ResultMirror.HasAccess(_t.ResultFolder)
                ? $"Kein Zugriff mehr auf {AndroidStore.FolderLabel(_t.ResultFolder)} (z. B. nach Neuinstallation) – bitte „Ergebnis-Ordner …“ neu wählen."
                : $"Ergebnisse: {AndroidStore.FolderLabel(_t.ResultFolder)}/{ResultMirror.SubFolder}";
        _backupBox.IsVisible = _t.ResultFolder != null && ResultMirror.HasAccess(_t.ResultFolder);
    }

    /// <summary>Liste mit dem Ergebnis-Ordner abgleichen (siehe ResultMirror.Sync). Läuft im Hintergrund, nie parallel.</summary>
    private async Task SyncResultsAsync(bool merge, bool report)
    {
        string? tree = _t.ResultFolder;
        if (tree == null || !ResultMirror.HasAccess(tree)) { ShowResultFolder(); return; }
        await _syncLock.WaitAsync();
        try
        {
            string local = AndroidStore.ResultsFolder;
            var names = ListedPaths().Select(Path.GetFileName).ToList();
            bool busy = _results.Any(r => !r.Done);
            var final = await Task.Run(() => ResultMirror.Sync(tree, local, names!, merge));
            if (merge && !busy && !final.SequenceEqual(names))
            {
                ResultStore.SaveIndex(local, final.Select(n => Path.Combine(local, n)));
                LoadResults();
            }
            if (report) _status.Text = $"Ergebnis-Ordner abgeglichen: {final.Count} Bild(er).";
        }
        catch (Exception ex) { _status.Text = "Ergebnis-Ordner: " + ex.Message; }
        finally { _syncLock.Release(); ShowResultFolder(); }
    }

    private async Task PickResultFolderAsync()
    {
        var tree = await AndroidStore.PickFolderAsync();
        if (tree == null) return;
        _t.ResultFolder = tree;
        _t.Save();
        ShowResultFolder();
        _status.Text = "Gleiche Ergebnisse mit dem Ordner ab …";
        await SyncResultsAsync(merge: true, report: true);
    }

    private async Task ExportSettingsAsync()
    {
        if (_t.ResultFolder == null || !ResultMirror.HasAccess(_t.ResultFolder)) { await DisplayAlertAsync("Einstellungen", "Bitte zuerst den Ergebnis-Ordner wählen – die Datei wird dort abgelegt.", "OK"); return; }
        ReadUi();
        string tree = _t.ResultFolder, json = _t.ToJson();
        try
        {
            await Task.Run(() => ResultMirror.WriteSettings(tree, json));
            _status.Text = $"Einstellungen gesichert: {AndroidStore.FolderLabel(tree)}/{ResultMirror.SubFolder}/{ResultMirror.SettingsFile}";
        }
        catch (Exception ex) { await DisplayAlertAsync("Einstellungen", "Export fehlgeschlagen: " + ex.Message, "OK"); }
    }

    private async Task ImportSettingsAsync()
    {
        if (_t.ResultFolder == null || !ResultMirror.HasAccess(_t.ResultFolder)) { await DisplayAlertAsync("Einstellungen", "Bitte zuerst den Ergebnis-Ordner wählen, in dem die exportierte Datei liegt.", "OK"); return; }
        string tree = _t.ResultFolder;
        TabletSettings? imp;
        try
        {
            var json = await Task.Run(() => ResultMirror.ReadSettings(tree));
            if (json == null) { await DisplayAlertAsync("Einstellungen", $"Noch keine Sicherung vorhanden ({ResultMirror.SettingsFile} im Ordner {ResultMirror.SubFolder}). Erst auf einem Tablet „Einstellungen sichern“ tippen.", "OK"); return; }
            imp = TabletSettings.FromJson(json);
        }
        catch (Exception ex) { await DisplayAlertAsync("Einstellungen", "Datei nicht lesbar: " + ex.Message, "OK"); return; }
        if (imp == null) return;
        if (!await DisplayAlertAsync("Einstellungen", "Die aktuellen Einstellungen (Server, Profile, Prompt, Generierung) durch die Sicherung ersetzen? Die gewählten Ordner bleiben.", "Laden", "Abbrechen")) return;
        // Ordner-Freigaben gelten nur für diese Installation – die aktuellen behalten.
        _t.Swarm = imp.Swarm; _t.Source = imp.Source; _t.Format = imp.Format; _t.Portrait = imp.Portrait; _t.TemplateName = imp.TemplateName; _t.HistoryPromptsOnly = imp.HistoryPromptsOnly;
        _t.Save();
        ShowSettings();
        RefreshProfiles();
        await ConnectAsync();
        _status.Text = "Sicherung geladen.";
    }

    private async Task OpenResultAsync(ResultItem clicked)
    {
        if (clicked.IsVideo) { await OpenVideoAsync(clicked); return; }
        // alle fertigen Bilder in Listenreihenfolge, damit man im Viewer weiterblättern kann
        var items = _results.Where(x => x.Done && !x.IsVideo && x.LocalPath != null && File.Exists(x.LocalPath)).ToList();
        int index = items.IndexOf(clicked);
        if (index < 0) { items = new List<ResultItem> { clicked }; index = 0; }
        var (action, r) = await ViewerPage.ShowAsync(Navigation, items, index);
        switch (action)
        {
            case ViewerAction.Refine: await RefineAsync(r); break;
            case ViewerAction.Inpaint: await InpaintAsync(r); break;
            case ViewerAction.UseSeed: _seed.Text = r.Seed.ToString(); _status.Text = $"Seed {r.Seed} übernommen."; break;
            case ViewerAction.UseAsImage: await UseImageAsync(await File.ReadAllBytesAsync(r.LocalPath!)); _status.Text = "Ergebnis als eigenes Bild gesetzt."; break;
            case ViewerAction.ToPrompt: { var data = await File.ReadAllBytesAsync(r.LocalPath!); await AssistAsync(await Task.Run(() => ForeignImage.ToJpeg(data))); break; }
            case ViewerAction.ToggleStar: await ToggleStarAsync(r); break;
            case ViewerAction.Remove:
                _results.Remove(r);
                if (_t.ResultFolder != null && ResultMirror.HasAccess(_t.ResultFolder)) DeleteLocal(r);   // liegt im Ergebnis-Ordner, die lokale Kopie ist nur Zwischenspeicher
                SaveIndex();
                break;
        }
    }

    /// <summary>Stern in SwarmUI umschalten (Bild landet dort zusätzlich im Ordner „Starred“).</summary>
    private async Task ToggleStarAsync(ResultItem r)
    {
        if (r.ServerPath == null) { _status.Text = "Für dieses Bild ist der Pfad in SwarmUI unbekannt (vor 0.22.10 erzeugt)."; return; }
        if (!await EnsureClientAsync()) return;
        try
        {
            r.Starred = await _client!.ToggleStarAsync(r.ServerPath);
            if (r.LocalPath != null) ResultStore.Save(r.LocalPath, r.Caption, r.Seed, r.Sent, r.ServerPath, r.Starred);
            _status.Text = r.Starred ? "Stern gesetzt – in SwarmUI unter „Starred“." : "Stern entfernt.";
        }
        catch (Exception ex) { _status.Text = "Stern nicht gesetzt: " + ex.Message; }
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
                if (r.LocalPath != null) ResultStore.Save(r.LocalPath, r.Caption, r.Seed, r.Sent, r.ServerPath, s);
            }
        }
        catch { /* Sterne sind nur Zusatz */ }
    }

    private static void DeleteLocal(ResultItem r)
    {
        try { File.Delete(r.LocalPath!); File.Delete(r.LocalPath + ".json"); File.Delete(r.LocalPath + ".poster"); } catch { }
    }

    /// <summary>Liste leeren mit Auswahl, was bleibt. Aufgeräumt werden Liste, lokale Kopien auf dem Tablet und der Unterordner
    /// im Ergebnis-Ordner – auch ältere Dateien, die nicht mehr in der Liste stehen. Die Bilder auf dem SwarmUI-Server bleiben.</summary>
    private async Task ClearResultsAsync()
    {
        bool mirrored = _t.ResultFolder != null && ResultMirror.HasAccess(_t.ResultFolder);
        string local = AndroidStore.ResultsFolder;
        // Ordner im Hintergrund lesen (über SMB kann das dauern) – der Dialog geht sofort auf und zeigt den Fortschritt
        var filesTask = Task.Run(() =>
        {
            var all = new Dictionary<string, (DateTime, bool)>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(local))
                foreach (var f in Directory.EnumerateFiles(local).Where(f => ResultPrune.IsResultImage(Path.GetFileName(f))))
                {
                    string? side = null; try { if (File.Exists(f + ".json")) side = File.ReadAllText(f + ".json"); } catch { }
                    all[Path.GetFileName(f)] = ResultPrune.InfoOf(side, File.GetLastWriteTime(f));
                }
            if (mirrored)
                foreach (var (n, d, st) in ResultMirror.Infos(_t.ResultFolder!))
                    all.TryAdd(n, (d, st));
            return all.Select(kv => (Name: kv.Key, Date: kv.Value.Item1, Starred: kv.Value.Item2)).ToList();
        });
        var entries = _results.Where(r => r.Done).Select(r => (Name: Path.GetFileName(r.LocalPath ?? ""), Date: ResultPrune.DateOf(r.LocalPath, r.ServerPath), r.Starred)).ToList();
        string where = mirrored ? $"auf dem Tablet und im Ergebnis-Ordner ({AndroidStore.FolderLabel(_t.ResultFolder!)}/{ResultMirror.SubFolder})" : "auf dem Tablet";
        var forPage = filesTask.ContinueWith(t => (IReadOnlyList<(DateTime Date, bool Starred, bool Listed)>)t.Result
            .Select(f => (f.Date, f.Starred, entries.Any(e => e.Name == f.Name))).ToList(), TaskScheduler.Default);
        if (await ClearResultsPage.ShowAsync(Navigation, S, entries.Select(e => (e.Date, e.Starred)).ToList(), forPage, where)
            is not var (days, starred)) return;
        List<(string Name, DateTime Date, bool Starred)> files;
        try { files = await filesTask; }
        catch (Exception ex) { _status.Text = "Ergebnisordner nicht lesbar: " + ex.Message; return; }
        S.ClearKeepDays = days; S.ClearKeepStarred = starred; SaveSoon();
        if (mirrored)
        {
            // laufenden Abgleich abwarten, bevor Dateien verschwinden – aber nicht endlos (SMB kann hängen)
            _status.Text = "Warte auf den Abgleich mit dem Ergebnis-Ordner …";
            if (!await _syncLock.WaitAsync(TimeSpan.FromSeconds(30)))
            {
                _status.Text = "Der Abgleich mit dem Ergebnis-Ordner antwortet nicht – Aufräumen abgebrochen. Bitte gleich noch einmal versuchen.";
                return;
            }
            _status.Text = "Räume auf …";
        }
        else _status.Text = "Räume auf …";
        int removed = 0, deleted = 0;
        try
        {
            var now = DateTime.Now;
            foreach (var r in _results.Where(r => r.Done && !ResultPrune.Keep(ResultPrune.DateOf(r.LocalPath, r.ServerPath), r.Starred, days, starred, now)).ToList())
            { if (r.LocalPath != null) DeleteLocal(r); _results.Remove(r); removed++; }
            SaveIndex();
            var keepNames = new HashSet<string>(_results.Where(r => r.LocalPath != null).Select(r => Path.GetFileName(r.LocalPath!)), StringComparer.OrdinalIgnoreCase);
            var victims = files.Where(f => !keepNames.Contains(f.Name) && !ResultPrune.Keep(f.Date, f.Starred, days, starred, now)).Select(f => f.Name).ToList();
            deleted = await Task.Run(() =>
            {
                int n = 0;
                foreach (var v in victims)
                {
                    string lp = Path.Combine(local, v);
                    if (File.Exists(lp)) { try { File.Delete(lp); File.Delete(lp + ".json"); File.Delete(lp + ".poster"); n++; } catch { } }
                }
                if (mirrored) n = Math.Max(n, ResultMirror.Delete(_t.ResultFolder!, victims));
                return n;
            });
        }
        catch (Exception ex) { _status.Text = "Aufräumen nicht vollständig: " + ex.Message; }
        finally { if (mirrored) _syncLock.Release(); }
        _status.Text = $"{removed} Bild(er) aus der Liste entfernt, {deleted} Datei(en) gelöscht, {_results.Count(r => r.Done)} bleiben. Die Bilder auf dem SwarmUI-Server sind unverändert.";
        _ = SyncResultsAsync(merge: false, report: false);
    }
}
