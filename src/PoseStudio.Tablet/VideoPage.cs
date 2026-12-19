using System.Text.Json.Nodes;
using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>Video aus einem Ergebnis erzeugen (wie das Videofenster am PC): Startbild, optionales Endbild, Bewegungs-Prompt mit
/// Bausteinen, Ton (MiniMax H3), Modell, Beschleunigungs-LoRA, Größe und Länge (Schieber und Zahlenfeld).
/// „Video erzeugen“ reiht den Auftrag in die normale Warteschlange ein.</summary>
public sealed class VideoPage : ContentPage
{
    /// <summary>Auftrag einreihen: Parameter, Beschriftung, ob eine LoRA dabei ist (dann liest SwarmUI die LoRAs einmal neu ein).</summary>
    public delegate Task Submit(JsonObject p, string what, bool usesLora);

    private readonly ResultItem _start;
    private readonly List<ResultItem> _endCandidates;
    private readonly List<SwarmModel> _models, _loras;
    private readonly VideoSettings _vs;
    private readonly string _imageModel;
    private readonly Submit _submit;
    private readonly Func<Task<(byte[] Data, string Name)?>> _pickFile;
    private readonly int _imgW, _imgH;

    private readonly Editor _prompt = new() { HeightRequest = 120, TextColor = Ui.Text, PlaceholderColor = Ui.Muted, Placeholder = "Was sich bewegt, z. B. She smiles and waves at the camera." };
    private readonly Switch _withSound = new() { OnColor = Ui.Accent, VerticalOptions = LayoutOptions.Center };
    private readonly Entry _sound = new() { TextColor = Ui.Text, PlaceholderColor = Ui.Muted, Placeholder = "Geräusche, Musik, Sprache (Englisch), leer = das Modell entscheidet" };
    private readonly Picker _model = new() { TextColor = Ui.Text, Title = "Modell" }, _lora = new() { TextColor = Ui.Text, Title = "Beschleunigung" }, _size = new() { TextColor = Ui.Text, Title = "Größe" };
    private readonly Slider _seconds = new() { Minimum = 1, Maximum = 15, MinimumTrackColor = Ui.Accent, MaximumTrackColor = Ui.Stroke, ThumbColor = Ui.AccentText, VerticalOptions = LayoutOptions.Center };
    private readonly Entry _secondsBox = new() { Keyboard = Keyboard.Numeric, HorizontalTextAlignment = TextAlignment.End, WidthRequest = 70, TextColor = Ui.Text };
    private readonly Label _secondsText = new() { TextColor = Ui.Muted, FontSize = 13, VerticalOptions = LayoutOptions.Center };
    private readonly Label _info = new() { TextColor = Ui.TextSoft, FontSize = 13 };
    private readonly Label _endHint = new() { TextColor = Ui.Muted, FontSize = 12, Text = VideoModels.EndImageHint, IsVisible = false };
    private readonly Image _endImage = new() { Aspect = Aspect.AspectFit, HeightRequest = 220 };
    private readonly Label _endLabel = new() { Text = "Kein Endbild\n(antippen zum Wählen)", TextColor = Ui.Muted, FontSize = 13, HorizontalTextAlignment = TextAlignment.Center, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
    private readonly VerticalStackLayout _soundRow = new() { Spacing = 6 };
    private readonly Button _go;
    private byte[]? _endData;
    private double _secs = 3;
    private bool _ready, _syncSecs, _busy;
    private static readonly int[] Sizes = { 480, 544, 720 };

    private VideoPage(ResultItem start, List<ResultItem> endCandidates, List<SwarmModel> videoModels, List<SwarmModel> loras,
                      VideoSettings vs, string imageModel, Submit submit, Func<Task<(byte[] Data, string Name)?>> pickFile)
    {
        _start = start; _endCandidates = endCandidates; _models = videoModels; _loras = loras; _vs = vs; _imageModel = imageModel; _submit = submit; _pickFile = pickFile;
        (_imgW, _imgH) = AndroidStore.ImageSize(File.ReadAllBytes(start.LocalPath!));
        BackgroundColor = Ui.Page;

        // Start- und Endbild nebeneinander
        var startTile = Frame(new Image { Source = start.Image, Aspect = Aspect.AspectFit, HeightRequest = 220 });
        var endGrid = new Grid { HeightRequest = 220 };
        endGrid.Add(_endLabel); endGrid.Add(_endImage);
        var endTile = Frame(endGrid);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await PickEndAsync();
        endTile.GestureRecognizers.Add(tap);
        var pics = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 12 };
        pics.Add(new VerticalStackLayout { Spacing = 4, Children = { Caption("Startbild"), startTile } }, 0);
        pics.Add(new VerticalStackLayout { Spacing = 4, Children = { Caption("Endbild (optional)"), endTile } }, 1);

        // Bewegung
        _prompt.Text = vs.LastPrompt;
        var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var (label, text) in VideoModels.Moves)
        {
            var b = new Button { Text = "+ " + label, BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, FontSize = 13, Padding = new Thickness(10, 2), Margin = new Thickness(0, 0, 6, 6), CornerRadius = 10, HeightRequest = 38 };
            b.Clicked += (_, _) => _prompt.Text = ((_prompt.Text ?? "").TrimEnd() + " " + text).Trim();
            chips.Children.Add(b);
        }

        // Ton (nur MiniMax H3)
        _withSound.IsToggled = vs.WithSound;
        _withSound.Toggled += (_, _) => UpdateInfo();
        _sound.Text = vs.Sound;
        var soundHead = new HorizontalStackLayout { Spacing = 8, Children = { _withSound, new Label { Text = "Ton erzeugen", TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center } } };
        _soundRow.Children.Add(soundHead); _soundRow.Children.Add(_sound);

        // Modell, LoRA, Größe
        foreach (var m in _models) _model.Items.Add($"{Path.GetFileNameWithoutExtension(m.Name)}  ({(VideoModels.FamilyOf(m) ?? VideoModels.Other).Label})");
        int sel = Math.Max(0, _models.FindIndex(m => m.Id == vs.Model || m.Name == vs.Model));
        if (vs.Model == "" && _models.FindIndex(m => VideoModels.FamilyOf(m) == VideoModels.MiniMaxH3) is int h3 and >= 0) sel = h3;
        _model.SelectedIndexChanged += (_, _) => ModelChanged();
        _lora.SelectedIndexChanged += (_, _) => UpdateInfo();
        _size.SelectedIndexChanged += (_, _) => UpdateInfo();

        // Länge: Schieber + Zahlenfeld
        _seconds.ValueChanged += (_, e) => { if (!_syncSecs) SetSeconds(Math.Round(e.NewValue * 2) / 2, true); };   // Schieber in halben Sekunden
        _secondsBox.TextChanged += (_, e) => { if (!_syncSecs && ParseSeconds(e.NewTextValue) is double v) SetSeconds(v, false); };
        _secondsBox.Unfocused += (_, _) => SetSeconds(_secs, true);
        _secondsBox.Completed += (_, _) => SetSeconds(_secs, true);
        var lenRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 8 };
        lenRow.Add(_seconds, 0); lenRow.Add(_secondsBox, 1); lenRow.Add(new Label { Text = "s", TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center }, 2);

        var form = new VerticalStackLayout
        {
            Spacing = 10, Padding = new Thickness(16, 12),
            Children =
            {
                new Label { Text = "▶ Video aus dem Ergebnis", TextColor = Ui.Text, FontSize = 19, FontAttributes = FontAttributes.Bold },
                pics, _endHint,
                Caption("Bewegung (Prompt, am besten Englisch)"), _prompt, chips,
                _soundRow,
                Row("Modell", _model), Row("Beschleunigung", _lora), Row("Größe", _size),
                Row("Länge", lenRow), _secondsText,
                new Label { Text = VideoModels.LengthTip, TextColor = Ui.Muted, FontSize = 12 },
            }
        };

        _go = new Button { Text = "▶ Video erzeugen", BackgroundColor = Ui.Accent, TextColor = Colors.White, FontAttributes = FontAttributes.Bold, CornerRadius = 10, HeightRequest = 48, Padding = new Thickness(18, 0) };
        _go.Clicked += async (_, _) => await GoAsync();
        var close = new Button { Text = "Abbrechen", BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, CornerRadius = 10, HeightRequest = 48, Padding = new Thickness(18, 0) };
        close.Clicked += async (_, _) => await Navigation.PopModalAsync();
        var foot = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 10, Padding = new Thickness(16, 8, 16, 14), BackgroundColor = Ui.Bar };
        foot.Add(_info, 0); foot.Add(close, 1); foot.Add(_go, 2);
        _info.VerticalOptions = LayoutOptions.Center;

        var root = new Grid { RowDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        root.Add(new ScrollView { Content = form }, 0, 0);
        root.Add(foot, 0, 1);
        Content = root;

        _ready = true;
        _model.SelectedIndex = sel;
        if (_model.SelectedIndex == sel) ModelChanged();
        SetSeconds(vs.Seconds, true);
    }

    public static Task ShowAsync(INavigation nav, ResultItem start, List<ResultItem> endCandidates, List<SwarmModel> videoModels, List<SwarmModel> loras,
                                 VideoSettings vs, string imageModel, Submit submit, Func<Task<(byte[] Data, string Name)?>> pickFile) =>
        nav.PushModalAsync(new VideoPage(start, endCandidates, videoModels, loras, vs, imageModel, submit, pickFile));

    private SwarmModel? SelectedModel => _model.SelectedIndex >= 0 && _model.SelectedIndex < _models.Count ? _models[_model.SelectedIndex] : null;
    private List<SwarmModel?> _loraChoices = new();
    private SwarmModel? SelectedLora => _lora.SelectedIndex >= 0 && _lora.SelectedIndex < _loraChoices.Count ? _loraChoices[_lora.SelectedIndex] : null;
    private int ShortSide => _size.SelectedIndex >= 0 ? Sizes[_size.SelectedIndex] : 544;

    private void ModelChanged()
    {
        if (!_ready || SelectedModel is not { } m) return;
        var fam = VideoModels.FamilyOf(m) ?? VideoModels.Other;
        _loraChoices = new List<SwarmModel?> { null };
        var items = new List<string> { $"ohne ({fam.Steps} Schritte)" };
        var auto = VideoModels.DefaultTurbo(m, _loras);
        int pick = 0;
        foreach (var l in VideoModels.LorasFor(m, _loras))
        {
            int? steps = VideoModels.TurboSteps(l.Name);
            _loraChoices.Add(l);
            items.Add(Path.GetFileNameWithoutExtension(l.Name) + (steps != null ? $"  ({steps} Schritte)" : ""));
            if (_vs.Lora == l.Name || (_vs.Lora == "" && l == auto)) pick = items.Count - 1;
        }
        if (_vs.Lora == "-") pick = 0;
        _lora.ItemsSource = items;
        _lora.SelectedIndex = pick;
        _seconds.Maximum = fam.MaxSeconds;
        _soundRow.IsVisible = fam.Audio;
        FillSizes(fam);
        SetSeconds(_secs, true);
    }

    private void FillSizes(VideoFamily fam)
    {
        int keep = _size.SelectedIndex >= 0 ? _size.SelectedIndex : Math.Max(0, Array.IndexOf(Sizes, _vs.ShortSide));
        _size.ItemsSource = Sizes.Select(s => { var (w, h) = VideoRequest.SizeFor(_imgW, _imgH, s, fam.Align); return $"{s}p  ({w}×{h})"; }).ToList();
        _size.SelectedIndex = keep < 0 ? 1 : keep;
    }

    private static double? ParseSeconds(string? s) =>
        double.TryParse((s ?? "").Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;

    /// <summary>Länge setzen (begrenzt auf das Modell), Schieber und Zahlenfeld abgleichen.</summary>
    private void SetSeconds(double v, bool updateBox)
    {
        _secs = Math.Round(Math.Clamp(v, _seconds.Minimum, _seconds.Maximum), 2);
        _syncSecs = true;
        try
        {
            _seconds.Value = _secs;
            if (updateBox) _secondsBox.Text = _secs.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("de-DE"));
        }
        finally { _syncSecs = false; }
        UpdateInfo();
    }

    private VideoRequest? Request() => SelectedModel is { } m ? new VideoRequest
    {
        Prompt = _prompt.Text ?? "", Model = m, Lora = SelectedLora, Seconds = _secs, ShortSide = ShortSide,
        WithSound = _withSound.IsToggled, Sound = _sound.Text ?? "", ImageModel = _imageModel,
    } : null;

    private void UpdateInfo()
    {
        if (!_ready || Request() is not { } r) return;
        var (vw, vh) = VideoRequest.SizeFor(_imgW, _imgH, ShortSide, r.Family.Align);
        _secondsText.Text = $"→ {r.Frames} Bilder bei {r.Family.Fps} fps = {r.Family.SecondsOf(r.Frames):0.00} s";
        double est = VideoRequest.EstimateSeconds(r.Family, vw, vh, r.Frames, r.Steps);
        _info.Text = $"{vw}×{vh}, {r.Steps} Schritte · geschätzt ≈ {Math.Ceiling(est / 60):0} min (beim ersten Lauf eines Modells länger)";
    }

    private async Task PickEndAsync()
    {
        const string none = "Kein Endbild", fromList = "Aus den Ergebnissen", fromFile = "Bild wählen …";
        var opts = _endCandidates.Count > 0 ? new[] { none, fromList, fromFile } : new[] { none, fromFile };
        string? how = await DisplayActionSheetAsync("Endbild", "Abbrechen", null, opts);
        if (how == none) SetEnd(null);
        else if (how == fromList)
        {
            var tiles = _endCandidates.Select(c => new Tile { Label = c.Caption, Image = c.Image, Tag = c }).ToList();
            var pick = await TilePickerPage.ShowAsync(Navigation, new TilePickerPage("Endbild wählen", tiles, tileWidth: 190, imageHeight: 240));
            if (pick?.Tag is ResultItem r && r.LocalPath is { } lp && File.Exists(lp)) SetEnd(await File.ReadAllBytesAsync(lp));
        }
        else if (how == fromFile && await _pickFile() is { } f) SetEnd(f.Data);
    }

    private void SetEnd(byte[]? data)
    {
        _endData = data;
        _endImage.Source = data != null ? Ui.Bytes(data) : null;
        _endLabel.IsVisible = data == null;
        _endHint.IsVisible = data != null;
    }

    private async Task GoAsync()
    {
        if (_busy || Request() is not { } r) return;
        if (r.Prompt.Trim() == "") { _info.Text = "Bitte beschreiben, was sich bewegen soll."; _prompt.Focus(); return; }
        _busy = true; _go.IsEnabled = false;
        try
        {
            var (w, h) = VideoRequest.SizeFor(_imgW, _imgH, r.ShortSide, r.Family.Align);
            var startBytes = await File.ReadAllBytesAsync(_start.LocalPath!);
            var endBytes = _endData;
            var (start, end) = await Task.Run(() => (AndroidStore.FitTo(startBytes, w, h), endBytes != null ? AndroidStore.FitTo(endBytes, w, h) : null));
            var p = r.Build(Ui.DataUrl(start), w, h, end != null ? Ui.DataUrl(end) : null);
            _vs.Model = r.Model.Id; _vs.Lora = r.Lora?.Name ?? "-"; _vs.Seconds = _secs; _vs.ShortSide = r.ShortSide;
            _vs.Sound = _sound.Text ?? ""; _vs.WithSound = r.WithSound; _vs.LastPrompt = _prompt.Text ?? "";
            await _submit(p, r.Describe(w, h, end != null), r.Lora != null);
            await Navigation.PopModalAsync();
        }
        catch (Exception ex) { _info.Text = "Video nicht gestartet: " + ex.Message; }
        finally { _busy = false; _go.IsEnabled = true; }
    }

    // ------------------------------------------------------------------ Hilfen

    private static Label Caption(string text) => new() { Text = text, TextColor = Ui.Muted, FontSize = 13 };

    private static Border Frame(View content) => new()
    {
        Content = content, BackgroundColor = Ui.Viewport, Stroke = Ui.Line, StrokeThickness = 1, Padding = 4,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
    };

    private static View Row(string label, View ctl)
    {
        var g = new Grid { ColumnDefinitions = { new(new GridLength(140)), new(GridLength.Star) }, ColumnSpacing = 10 };
        g.Add(new Label { Text = label, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center }, 0);
        g.Add(ctl, 1);
        return g;
    }
}
