using System.Text.Json.Nodes;
using Microsoft.Maui.Controls.Shapes;
using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>Inpaint auf dem Tablet: Bereich übermalen (Maske), optional mit Farbe skizzieren, SwarmUI zeichnet ihn neu.
/// Quer: Bild links, rechts Werkzeuge + Einstellungen + Ergebnisse. Hoch: Bild oben, Werkzeugzeile, darunter das Bedienfeld.
/// Aufträge laufen über die normale Warteschlange; die Ergebnisse landen in der Liste und zusätzlich unten auf dieser Seite.</summary>
public sealed class InpaintPage : ContentPage
{
    /// <summary>Auftrag einreihen; <c>done</c> bekommt die fertigen Ergebnisse.</summary>
    public delegate Task EnqueueJob(JsonObject p, int count, string what, Action<IReadOnlyList<ResultItem>> done);
    /// <summary>Gewähltes Modell: Id ("" = wie das Bild), Anzeigename, VAE der neuen Familie (null = gleiche Familie).</summary>
    public sealed record ModelPick(string Id, string Label, string? FamilyVae);
    /// <summary>Modell wählen lassen; bekommt das Modell des Bildes, null = abgebrochen.</summary>
    public delegate Task<ModelPick?> PickModel(string imageModel);

    private readonly JsonObject _baseParams;
    private readonly EnqueueJob _enqueue;
    private readonly Func<(double Progress, string Status)> _state;
    private readonly InpaintCanvas _canvas = new();
    private readonly Button _undo, _redo, _go, _toolMask, _toolColor, _toolErase, _toolPan, _modelButton;
    private readonly PickModel? _pickModel;
    private ModelPick _model = new("", "", null);
    private readonly Label _modelNote = new() { TextColor = Ui.Muted, FontSize = 12, IsVisible = false, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _hint = new() { TextColor = Colors.White, FontSize = 12, BackgroundColor = Color.FromRgba(0, 0, 0, 0.45), Padding = new Thickness(10, 4),
        HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.End, Margin = 8, InputTransparent = true };
    private readonly List<Button> _variantButtons = new();
    private int _variants = 1;
    private View _variantRow = null!, _modelRow = null!;
    private readonly Slider _size = new() { Minimum = 8, Maximum = 400 }, _strength = new() { Minimum = 0.1, Maximum = 1 }, _context = new() { Minimum = 1.2, Maximum = 4 };
    private readonly Label _sizeText = Value(), _strengthText = Value(), _contextText = Value();
    private readonly Editor _prompt = new() { Placeholder = "z. B. hand holding a red apple, detailed fingers", AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 70, FontSize = 15, TextColor = Ui.Text, PlaceholderColor = Ui.Muted, BackgroundColor = Ui.PanelLight };
    private readonly CheckBox _prepend = new() { Color = Ui.Accent };
    private readonly Entry _seed = Field("-1 = zufällig"), _steps = Field("0 = wie Bild"), _cfg = Field("0 = wie Bild");
    private readonly HorizontalStackLayout _swatches = new() { Spacing = 8 };
    private readonly Label _status = new() { TextColor = Ui.Muted, FontSize = 13, LineBreakMode = LineBreakMode.WordWrap };
    private readonly ProgressBar _progress = new() { ProgressColor = Ui.Accent, HeightRequest = 4, IsVisible = false };
    private readonly HorizontalStackLayout _results = new() { Spacing = 8 };
    private readonly Label _resultsHead = new() { Text = "Ergebnisse · antippen = darauf weiterarbeiten", TextColor = Ui.Muted, FontSize = 13, IsVisible = false };
    private readonly VerticalStackLayout _more = new() { Spacing = 10, IsVisible = false };
    private readonly Button _moreToggle;
    private readonly View _prependRow, _contextRow, _strengthRow, _sizeRow, _toolRow, _clear;
    private readonly Grid _root = new();
    // Erweitern (Outpaint)
    private readonly Button _extendToggle, _extendGo;
    private readonly VerticalStackLayout _extendBox = new() { Spacing = 8, IsVisible = false };
    // Bild einfügen
    /// <summary>Bilddatei wählen und lesen (Daten, Name); null = abgebrochen.</summary>
    public delegate Task<(byte[] Data, string Name)?> PickFile();
    private readonly PickFile? _pickFile;
    private readonly Button _pasteToggle, _pasteApply;
    private readonly VerticalStackLayout _pasteBox = new() { Spacing = 8, IsVisible = false }, _pasteDetails = new() { Spacing = 8, IsVisible = false };
    private readonly Label _pasteInfo = new() { FontSize = 12, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Slider _pasteSize = new() { Minimum = 0.1, Maximum = 3, Value = 1 };
    private readonly Label _pasteSizeText = Value();
    private readonly List<Button> _pasteModeButtons = new();
    private int _pasteMode;
    private (int[] Px, int W, int H, PasteImage.Info Info)? _paste;
    private double _pasteFit = 1;
    private string _pasteName = "", _pasteLabel = "";
    private readonly Label _extendInfo = new() { TextColor = Ui.Muted, FontSize = 12, LineBreakMode = LineBreakMode.WordWrap };
    private readonly List<Button> _formatButtons = new(), _anchorButtons = new(), _extraButtons = new();
    private int _format = -1, _anchor = 1, _extra;
    /// <summary>Freie Lage beim Erweitern: Anteil des freien Platzes links/oben (per Ziehen oder über die Knöpfe).</summary>
    private double _extFx = 0.5, _extFy = 0.5;
    private readonly CheckBox _noPeople = new() { Color = Ui.Accent, IsChecked = Preferences.Get("ip_keine_personen", true) };
    private string? _extendLabel;
    private bool? _landscape;
    private int _pending;
    private IDispatcherTimer? _timer;
    private bool _closing;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static readonly string[] SwatchColors = { "#E53935", "#FB8C00", "#FDD835", "#43A047", "#1E88E5", "#8E24AA", "#F48FB1", "#8D6E63", "#FFFFFF", "#212121" };

    private InpaintPage(string imagePath, JsonObject baseParams, EnqueueJob enqueue, Func<(double, string)> state, PickModel? pickModel, string? note, PickFile? pickFile)
    {
        _pickFile = pickFile;
        _baseParams = baseParams;
        _pickModel = pickModel;
        _enqueue = enqueue;
        _state = state;
        BackgroundColor = Ui.Page;
        Title = "Bearbeiten";

        _undo = IconButton("↶", () => _canvas.Undo());
        _redo = IconButton("↷", () => _canvas.Redo());
        _go = new Button { Text = "Neu zeichnen", BackgroundColor = Ui.Accent, TextColor = Colors.White, FontAttributes = FontAttributes.Bold, CornerRadius = 10, HeightRequest = 44, Padding = new Thickness(18, 0) };
        _go.Clicked += async (_, _) => await GoAsync();
        var back = new Button { Text = "‹ Zurück", BackgroundColor = Colors.Transparent, TextColor = Ui.Text, FontSize = 15, HeightRequest = 44, Padding = new Thickness(6, 0) };
        back.Clicked += async (_, _) => await CloseAsync();
        var bar = new Grid
        {
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) },
            ColumnSpacing = 8, Padding = new Thickness(8, 6), BackgroundColor = Ui.Bar,
        };
        bar.Add(back, 0);
        bar.Add(new Label { Text = "Bearbeiten", TextColor = Ui.Text, FontSize = 17, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }, 1);
        bar.Add(_undo, 2); bar.Add(_redo, 3); bar.Add(_go, 4);

        // Werkzeuge
        _toolMask = Segment("● Maske", InpaintCanvas.Tool.Mask);
        _toolColor = Segment("◐ Farbe", InpaintCanvas.Tool.Color);
        _toolErase = Segment("⌫ Radierer", InpaintCanvas.Tool.Erase);
        _toolPan = Segment("✋ Hand", InpaintCanvas.Tool.Pan);
        _toolRow = new Border
        {
            BackgroundColor = Ui.PanelLight, StrokeThickness = 0, Padding = 3, StrokeShape = new RoundRectangle { CornerRadius = 12 },
            Content = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 3, Children = { _toolMask } },
        };
        var segGrid = (Grid)((Border)_toolRow).Content!;
        segGrid.Add(_toolColor, 1); segGrid.Add(_toolErase, 2); segGrid.Add(_toolPan, 3);
        foreach (var hex in SwatchColors)
        {
            var c = Color.FromArgb(hex);
            var sw = new Border { BackgroundColor = c, WidthRequest = 34, HeightRequest = 34, StrokeShape = new RoundRectangle { CornerRadius = 17 }, Stroke = Ui.Stroke, StrokeThickness = 2 };
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => { _canvas.PaintColor = c; ShowSwatches(); };
            sw.GestureRecognizers.Add(tap);
            _swatches.Add(sw);
        }
        _swatches.IsVisible = false;
        _size.Value = Preferences.Get("ip_groesse", 64.0);
        _size.ValueChanged += (_, _) => { _canvas.BrushSize = (float)_size.Value; _sizeText.Text = $"{_size.Value:0} px"; Preferences.Set("ip_groesse", _size.Value); };
        _sizeRow = SliderRow("Größe", _size, _sizeText);
        _clear = new Button { Text = "Leeren", BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, CornerRadius = 10, HeightRequest = 40, Padding = new Thickness(14, 0) };
        ((Button)_clear).Clicked += (_, _) => _canvas.ClearAll();

        // Einstellungen
        _prepend.IsChecked = Preferences.Get("ip_davor", true);
        _prependRow = new HorizontalStackLayout { Spacing = 4, Children = { _prepend, new Label { Text = "Prompt des Bildes davor setzen", TextColor = Ui.Text, FontSize = 14, VerticalOptions = LayoutOptions.Center } } };
        _strength.Value = Preferences.Get("ip_staerke", 0.75);
        _strength.ValueChanged += (_, _) => _strengthText.Text = De(_strength.Value, "0.00");
        _strengthRow = new VerticalStackLayout { Spacing = 0, Children = { SliderRow("Stärke", _strength, _strengthText),
            new Label { Text = "0,4–0,6 korrigiert · 0,8–1 zeichnet neu", TextColor = Ui.Muted, FontSize = 12 } } };
        _context.Value = Preferences.Get("ip_umgebung", 2.0);
        _context.ValueChanged += (_, _) => { _contextText.Text = De(_context.Value, "0.0") + "×"; _canvas.Context = _context.Value; _canvas.Invalidate(); };
        _contextRow = new VerticalStackLayout { Spacing = 0, Children = { SliderRow("Umgebung", _context, _contextText),
            new Label { Text = "So viel vom Bild drumherum sieht das Modell (gestrichelter Rahmen)", TextColor = Ui.Muted, FontSize = 12 } } };
        // Varianten: eigene Anzahl nur für den Bearbeiter (unabhängig von der normalen Generierung), Standard 1
        _variants = Math.Clamp(Preferences.Get("ip_varianten", 1), 1, 4);
        var varGrid = new Grid { ColumnSpacing = 3 };
        for (int i = 1; i <= 4; i++)
        {
            int n = i;
            varGrid.ColumnDefinitions.Add(new(GridLength.Star));
            var b = new Button { Text = n == 1 ? "1 Bild" : $"{n}", FontSize = 14, CornerRadius = 9, HeightRequest = 38, Padding = new Thickness(4, 0), BorderWidth = 0 };
            b.Clicked += (_, _) => { _variants = n; Preferences.Set("ip_varianten", n); ShowVariants(); };
            _variantButtons.Add(b);
            varGrid.Add(b, i - 1);
        }
        _variantRow = Labeled("Varianten (mehrere Versionen auf einmal)", new Border { BackgroundColor = Ui.PanelLight, StrokeThickness = 0, Padding = 3,
            StrokeShape = new RoundRectangle { CornerRadius = 12 }, Content = varGrid });
        ShowVariants();

        // Auflösung: gilt nur für diese Bearbeitung, wird nicht gemerkt
        var resGrid = new Grid { ColumnSpacing = 3 };
        for (int i = 0; i < Inpaint.Resolutions.Length; i++)
        {
            int n = i;
            resGrid.ColumnDefinitions.Add(new(GridLength.Star));
            var b = new Button { Text = Inpaint.Resolutions[n].Label, FontSize = 13, CornerRadius = 9, HeightRequest = 38, Padding = new Thickness(4, 0), BorderWidth = 0 };
            b.Clicked += (_, _) => { _resolution = n; ShowResolution(); };
            _resButtons.Add(b);
            resGrid.Add(b, i);
        }
        _resRow = Labeled("Auflösung", new VerticalStackLayout { Spacing = 4, Children = {
            new Border { BackgroundColor = Ui.PanelLight, StrokeThickness = 0, Padding = 3, StrokeShape = new RoundRectangle { CornerRadius = 12 }, Content = resGrid },
            new Label { Text = "Fein: große Stellen schärfer, dauert länger · 1,5×/2×: Bild wird vergrößert, neue Details nur in der Markierung", TextColor = Ui.Muted, FontSize = 12 } } });
        ShowResolution();

        // Modell: wie das Bild oder ein anderes (z. B. realistisch für Fotos)
        _modelButton = new Button { BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, CornerRadius = 10, HeightRequest = 42, FontSize = 14, Padding = new Thickness(12, 0),
            LineBreakMode = LineBreakMode.TailTruncation };
        _modelButton.Clicked += async (_, _) => await ChooseModelAsync();
        _modelRow = Labeled("Modell", new VerticalStackLayout { Spacing = 4, Children = { _modelButton, _modelNote } });
        _modelRow.IsVisible = pickModel != null;
        ShowModel();
        _moreToggle = new Button { BackgroundColor = Colors.Transparent, TextColor = Ui.Muted, FontSize = 14, HeightRequest = 40, Padding = new Thickness(0), HorizontalOptions = LayoutOptions.Start };
        _moreToggle.Clicked += (_, _) => { _more.IsVisible = !_more.IsVisible; ShowMoreText(); };
        _more.Add(Labeled("Seed", _seed));
        _more.Add(new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10, Children = { Labeled("Steps", _steps) } });
        var stepsGrid = (Grid)_more.Children[^1];
        stepsGrid.Add(Labeled("CFG", _cfg), 1);

        // Bild erweitern
        _extendToggle = new Button { BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, CornerRadius = 10, HeightRequest = 42, FontSize = 14, Padding = new Thickness(12, 0) };
        _extendToggle.Clicked += (_, _) => { _extendBox.IsVisible = !_extendBox.IsVisible; ShowExtend(); };
        var fmtGrid = new Grid { ColumnSpacing = 3, RowSpacing = 3, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) },
                                 RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto) } };
        for (int i = 0; i < Outpaint.Formats.Length; i++)
        {
            int n = i;
            var b = SegButton(Outpaint.Formats[i].Label, () => { _format = n; ShowExtend(); });
            _formatButtons.Add(b);
            fmtGrid.Add(b, i % 4, i / 4);
        }
        _extendBox.Add(Labeled("Format", SegFrame(fmtGrid)));
        _extendBox.Add(Labeled("Wo bleibt das Bild?", SegFrame(SegGrid(_anchorButtons, new[] { "Bild links", "Mitte", "Bild rechts" }, n => { SetAnchor(n); ShowExtend(); }))));
        _extendBox.Add(Labeled("Zusätzlich ringsum (weiter weg)", SegFrame(SegGrid(_extraButtons, Outpaint.Extras.Select(e => e.Label).ToArray(), n => { _extra = n; ShowExtend(); }))));
        _noPeople.CheckedChanged += (_, e) => Preferences.Set("ip_keine_personen", e.Value);
        _extendBox.Add(new HorizontalStackLayout { Spacing = 4, Children = { _noPeople, new Label { Text = "Keine weiteren Personen im neuen Rand", TextColor = Ui.Text, FontSize = 14, VerticalOptions = LayoutOptions.Center } } });
        _extendBox.Add(_extendInfo);
        _extendGo = new Button { Text = "Leinwand erweitern", BackgroundColor = Ui.AccentSoft, TextColor = Ui.AccentText, CornerRadius = 10, HeightRequest = 42, Padding = new Thickness(14, 0), HorizontalOptions = LayoutOptions.Start };
        _extendGo.Clicked += async (_, _) => await ExtendAsync();
        _extendBox.Add(_extendGo);

        // Bild einfügen (PNG, am besten freigestellt)
        _pasteToggle = new Button { BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, CornerRadius = 10, HeightRequest = 42, FontSize = 14, Padding = new Thickness(12, 0), IsVisible = pickFile != null };
        _pasteToggle.Clicked += (_, _) => { _pasteBox.IsVisible = !_pasteBox.IsVisible; ShowPaste(); };
        _pasteBox.Add(new Label { Text = "Ein Bild (z. B. Figur oder Gegenstand mit transparentem Hintergrund) aufs Bild setzen; das Modell passt es ein.", TextColor = Ui.Muted, FontSize = 12, LineBreakMode = LineBreakMode.WordWrap });
        var pastePick = new Button { Text = "Datei wählen …", BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, CornerRadius = 10, HeightRequest = 42, Padding = new Thickness(14, 0), HorizontalOptions = LayoutOptions.Start };
        pastePick.Clicked += async (_, _) => await PickPasteAsync();
        _pasteBox.Add(pastePick);
        _pasteSize.ValueChanged += (_, _) => ResizePaste();
        _pasteDetails.Add(_pasteInfo);
        _pasteDetails.Add(SliderRow("Größe", _pasteSize, _pasteSizeText));
        _pasteDetails.Add(Labeled("Einpassen", SegFrame(SegGrid(_pasteModeButtons, new[] { "Übergang", "Ganzes Objekt" }, n => { _pasteMode = n; ShowPaste(); }))));
        _pasteDetails.Add(new Label { Text = "Übergang: nur Rand und Licht neu, das Eingefügte bleibt. Ganzes Objekt: im Stil des Bildes nachzeichnen. Ein Finger verschiebt das Bild.", TextColor = Ui.Muted, FontSize = 12, LineBreakMode = LineBreakMode.WordWrap });
        _pasteApply = new Button { Text = "Einsetzen", BackgroundColor = Ui.AccentSoft, TextColor = Ui.AccentText, CornerRadius = 10, HeightRequest = 42, Padding = new Thickness(14, 0) };
        _pasteApply.Clicked += async (_, _) => await ApplyPasteAsync();
        var pasteCancel = new Button { Text = "Verwerfen", BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, CornerRadius = 10, HeightRequest = 42, Padding = new Thickness(14, 0) };
        pasteCancel.Clicked += (_, _) => EndPaste();
        _pasteDetails.Add(new HorizontalStackLayout { Spacing = 8, Children = { _pasteApply, pasteCancel } });
        _pasteBox.Add(_pasteDetails);
        ShowPaste();

        _canvas.PreviewDragged += (dx, dy) =>
        {
            if (CurrentPlan() is not { } p) return;
            double s = p.ImgW / (double)_canvas.ImageWidth;
            if (p.CanvasW > p.ImgW) _extFx = Math.Clamp(_extFx + dx * s / (p.CanvasW - p.ImgW), 0, 1);
            if (p.CanvasH > p.ImgH) _extFy = Math.Clamp(_extFy + dy * s / (p.CanvasH - p.ImgH), 0, 1);
            _anchor = -1;
            UpdatePreview();
        };
        _canvas.PreviewDragEnded += () =>
        {
            _extFx = Outpaint.Snap(_extFx); _extFy = Outpaint.Snap(_extFy);
            MatchAnchor();
            ShowExtend();
        };
        _canvas.Changed += UpdateButtons;
        _canvas.Load(imagePath);
        _canvas.BrushSize = (float)_size.Value;
        _canvas.Context = _context.Value;
        _sizeText.Text = $"{_size.Value:0} px";
        _strengthText.Text = De(_strength.Value, "0.00");
        _contextText.Text = De(_context.Value, "0.0") + "×";
        SetTool(InpaintCanvas.Tool.Mask);
        _format = _canvas.ImageWidth >= _canvas.ImageHeight ? 3 : 0;
        ShowExtend();
        UpdateButtons();
        _status.Text = "Bereich übermalen, der neu entstehen soll, dann „Neu zeichnen“." + (string.IsNullOrWhiteSpace(note) ? "" : "\n" + note);

        var page = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
        page.Add(bar, 0, 0);
        page.Add(_root, 0, 1);
        Content = page;
    }

    // ------------------------------------------------------------------ Aufbau

    private static Label Value() => new() { TextColor = Ui.Text, FontSize = 14, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.End, WidthRequest = 64 };
    private static Entry Field(string placeholder) => new() { Placeholder = placeholder, Keyboard = Keyboard.Numeric, TextColor = Ui.Text, PlaceholderColor = Ui.Muted, BackgroundColor = Ui.PanelLight };
    private static string De(double v, string fmt) => v.ToString(fmt, System.Globalization.CultureInfo.GetCultureInfo("de-DE"));

    private static Grid SliderRow(string title, Slider s, Label value)
    {
        s.MinimumTrackColor = Ui.Accent; s.MaximumTrackColor = Ui.Stroke; s.ThumbColor = Ui.AccentText;
        var g = new Grid { ColumnDefinitions = { new(new GridLength(84)), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 6 };
        g.Add(new Label { Text = title, TextColor = Ui.Text, FontSize = 14, VerticalOptions = LayoutOptions.Center }, 0);
        g.Add(s, 1); g.Add(value, 2);
        return g;
    }

    private static View Labeled(string title, View v) => new VerticalStackLayout { Spacing = 4, Children = { new Label { Text = title, TextColor = Ui.Muted, FontSize = 13 }, v } };

    private static Button IconButton(string text, Action act)
    {
        var b = new Button { Text = text, FontSize = 20, BackgroundColor = Ui.PanelLight, TextColor = Ui.Text, CornerRadius = 10, WidthRequest = 48, HeightRequest = 44, Padding = 0 };
        b.Clicked += (_, _) => act();
        return b;
    }

    private Button Segment(string text, InpaintCanvas.Tool tool)
    {
        var b = new Button { Text = text, FontSize = 14, CornerRadius = 9, HeightRequest = 40, Padding = new Thickness(4, 0), BorderWidth = 0 };
        b.Clicked += (_, _) => SetTool(tool);
        return b;
    }

    private void SetTool(InpaintCanvas.Tool t)
    {
        _canvas.Mode = t;
        foreach (var (b, tool) in new[] { (_toolMask, InpaintCanvas.Tool.Mask), (_toolColor, InpaintCanvas.Tool.Color), (_toolErase, InpaintCanvas.Tool.Erase), (_toolPan, InpaintCanvas.Tool.Pan) })
        {
            b.BackgroundColor = tool == t ? Ui.AccentSoft : Colors.Transparent;
            b.TextColor = tool == t ? Ui.AccentText : Ui.Muted;
        }
        _swatches.IsVisible = t == InpaintCanvas.Tool.Color;
        ShowSwatches();
        _hint.Text = t == InpaintCanvas.Tool.Pan ? "Ein Finger verschiebt · zwei Finger zoomen" : "Ein Finger malt · zwei Finger zoomen und verschieben";
    }

    private static Button SegButton(string text, Action act)
    {
        var b = new Button { Text = text, FontSize = 14, CornerRadius = 9, HeightRequest = 38, Padding = new Thickness(4, 0), BorderWidth = 0 };
        b.Clicked += (_, _) => act();
        return b;
    }

    private static Border SegFrame(View content) => new() { BackgroundColor = Ui.PanelLight, StrokeThickness = 0, Padding = 3, StrokeShape = new RoundRectangle { CornerRadius = 12 }, Content = content };

    private static Grid SegGrid(List<Button> into, string[] labels, Action<int> pick)
    {
        var g = new Grid { ColumnSpacing = 3 };
        for (int i = 0; i < labels.Length; i++)
        {
            int n = i;
            g.ColumnDefinitions.Add(new(GridLength.Star));
            var b = SegButton(labels[i], () => pick(n));
            into.Add(b);
            g.Add(b, i);
        }
        return g;
    }

    private static void Mark(List<Button> buttons, int sel)
    {
        for (int i = 0; i < buttons.Count; i++)
        {
            buttons[i].BackgroundColor = i == sel ? Ui.AccentSoft : Colors.Transparent;
            buttons[i].TextColor = i == sel ? Ui.AccentText : Ui.Muted;
        }
    }

    private void ShowExtend()
    {
        _extendToggle.Text = (_extendBox.IsVisible ? "▾ " : "▸ ") + "⤢ Bild erweitern (z. B. Hoch- zu Querformat)";
        Mark(_formatButtons, _format); Mark(_anchorButtons, _anchor); Mark(_extraButtons, _extra);
        int w = _canvas.ImageWidth, h = _canvas.ImageHeight;
        if (w <= 0 || _format < 0) return;
        var fmt = Outpaint.Formats[_format];
        var dir = Outpaint.Direction(w, h, fmt.Ratio);
        var labels = Outpaint.AnchorLabels(dir != false);
        _anchorButtons[0].Text = labels[0]; _anchorButtons[2].Text = labels[2];
        _anchorButtons[0].IsEnabled = _anchorButtons[2].IsEnabled = dir != null;
        var p = Outpaint.ComputeAt(w, h, fmt.Ratio, _extFx, _extFy, Outpaint.Extras[_extra].Value);
        _extendGo.IsEnabled = p.Changed;
        _extendGo.Opacity = p.Changed ? 1 : 0.5;
        _extendInfo.Text = !p.Changed ? "Das Bild hat schon dieses Format – „Zusätzlich ringsum“ wählen, um es zu vergrößern."
            : $"Neue Größe {p.CanvasW}×{p.CanvasH}" + (p.ImgW < w ? $" (Bild dafür auf {p.ImgW}×{p.ImgH} verkleinert)" : "")
              + ". Das Bild lässt sich in der Vorschau mit einem Finger frei ziehen. Der neue Rand wird als Maske markiert und mit Stärke 1 neu gezeichnet.";
        UpdatePreview();
    }

    private Outpaint.Plan? CurrentPlan()
    {
        int w = _canvas.ImageWidth, h = _canvas.ImageHeight;
        if (w <= 0 || _format < 0) return null;
        return Outpaint.ComputeAt(w, h, Outpaint.Formats[_format].Ratio, _extFx, _extFy, Outpaint.Extras[_extra].Value);
    }

    /// <summary>Knopf links/Mitte/rechts: Lage in Erweiterungsrichtung, die andere Richtung mittig.</summary>
    private void SetAnchor(int n)
    {
        _anchor = n;
        var dir = Outpaint.Direction(_canvas.ImageWidth, _canvas.ImageHeight, _format < 0 ? 0 : Outpaint.Formats[_format].Ratio);
        if (dir == false) { _extFy = n / 2.0; _extFx = 0.5; } else { _extFx = n / 2.0; _extFy = 0.5; }
    }

    /// <summary>Knopf passend zur Lage markieren (keiner, wenn frei gezogen).</summary>
    private void MatchAnchor()
    {
        var dir = Outpaint.Direction(_canvas.ImageWidth, _canvas.ImageHeight, _format < 0 ? 0 : Outpaint.Formats[_format].Ratio);
        double main = dir == false ? _extFy : _extFx, other = dir == false ? _extFx : _extFy;
        _anchor = other != 0.5 ? -1 : main == 0 ? 0 : main == 0.5 ? 1 : main == 1 ? 2 : -1;
    }

    /// <summary>Vorschau der erweiterten Leinwand, solange der Abschnitt offen ist (und kein Bild zum Einfügen lose aufliegt).</summary>
    private void UpdatePreview()
    {
        if (CurrentPlan() is { } p && p.Changed && _extendBox.IsVisible && !_canvas.PasteActive)
        {
            double s = p.ImgW / (double)_canvas.ImageWidth;
            _canvas.SetPreview((float)(p.CanvasW / s), (float)(p.CanvasH / s), (float)(p.X / s), (float)(p.Y / s));
        }
        else _canvas.ClearPreview();
    }

    private async Task ExtendAsync()
    {
        if (_canvas.ImagePath is not { } path || _format < 0) return;
        var fmt = Outpaint.Formats[_format];
        var plan = Outpaint.ComputeAt(_canvas.ImageWidth, _canvas.ImageHeight, fmt.Ratio, _extFx, _extFy, Outpaint.Extras[_extra].Value);
        if (!plan.Changed) return;
        _extendGo.IsEnabled = false;
        try
        {
            _status.Text = "Erweitere die Leinwand …";
            string file = await Task.Run(() => ForeignImage.Extend(path, plan));
            _extendBox.IsVisible = false;
            _canvas.ClearPreview();
            _extFx = _extFy = 0.5; _anchor = 1;
            _canvas.Load(file);
            _canvas.SetExtend(plan);
            _extendLabel = fmt.Ratio > 0 ? fmt.Label : "ringsum";
            _strength.Value = 1;
            _extendBox.IsVisible = false;
            _canvas.ResetView();
            _status.Text = $"Leinwand auf {plan.CanvasW}×{plan.CanvasH} erweitert. Rot = wird neu gezeichnet (mit dem Pinsel ergänzbar). Dann „Neu zeichnen“.";
        }
        catch (Exception ex) { _status.Text = "Erweitern: " + ex.Message; }
        finally { _extendGo.IsEnabled = true; ShowExtend(); }
    }

    private void ShowPaste()
    {
        _pasteToggle.Text = (_pasteBox.IsVisible ? "▾ " : "▸ ") + "🖼 Bild einfügen (PNG, am besten freigestellt)";
        Mark(_pasteModeButtons, _pasteMode);
        _pasteDetails.IsVisible = _paste != null;
        _pasteSizeText.Text = _canvas.PasteActive ? $"{_canvas.PasteW:0}×{_canvas.PasteH:0}" : "";
    }

    private async Task PickPasteAsync()
    {
        if (_pickFile == null) return;
        try
        {
            if (await _pickFile() is not { } f) return;
            _status.Text = "Bild wird gelesen …";
            var loaded = await Task.Run(() => ForeignImage.LoadPaste(f.Data));
            _paste = loaded;
            _pasteName = System.IO.Path.GetFileNameWithoutExtension(f.Name);
            _pasteFit = PasteImage.FitScale(_canvas.ImageWidth, _canvas.ImageHeight, loaded.W, loaded.H);
            _pasteInfo.Text = loaded.Info.Describe();
            _pasteInfo.TextColor = loaded.Info.Cutout ? Ui.Muted : Color.FromArgb("#E5A23A");
            if (!loaded.Info.Cutout) _pasteMode = 0;
            var bmp = Android.Graphics.Bitmap.CreateBitmap(loaded.Px, loaded.W, loaded.H, Android.Graphics.Bitmap.Config.Argb8888!)!;
            _pasteSize.Value = 1;
            float w = (float)(loaded.W * _pasteFit), h = (float)(loaded.H * _pasteFit);
            _canvas.SetPaste(bmp, w, h);
            UpdatePreview();
            _canvas.PasteX = (_canvas.ImageWidth - w) / 2; _canvas.PasteY = (_canvas.ImageHeight - h) / 2;
            _canvas.Invalidate();
            ShowPaste();
            _status.Text = $"„{f.Name}“ liegt auf dem Bild – mit einem Finger verschieben, Größe einstellen, dann „Einsetzen“.";
        }
        catch (Exception ex) { _status.Text = "Einfügen: " + ex.Message; }
    }

    private void ResizePaste()
    {
        if (_paste is not { } p || !_canvas.PasteActive) return;
        _canvas.ResizePaste((float)(p.W * _pasteFit * _pasteSize.Value), (float)(p.H * _pasteFit * _pasteSize.Value));
        ShowPaste();
    }

    private void EndPaste()
    {
        _paste = null;
        _canvas.SetPaste(null);
        UpdatePreview();
        ShowPaste();
    }

    private async Task ApplyPasteAsync()
    {
        if (_paste is not { } p || _canvas.ImagePath is not { } path) return;
        _pasteApply.IsEnabled = false;
        try
        {
            _status.Text = "Setze das Bild ein …";
            int ow = Math.Max(1, (int)Math.Round(_canvas.PasteW)), oh = Math.Max(1, (int)Math.Round(_canvas.PasteH));
            int x = (int)Math.Round(_canvas.PasteX), y = (int)Math.Round(_canvas.PasteY);
            var mode = _pasteMode == 1 ? PasteImage.Mode.Whole : PasteImage.Mode.Edge;
            var (file, mask) = await Task.Run(() => ForeignImage.Paste(path, p.Px, p.W, p.H, ow, oh, x, y, mode, p.Info.Cutout));
            _canvas.SetPaste(null);
            _canvas.Load(file);
            _canvas.ClearAll();
            _canvas.SetSoftMask(mask, true);
            _pasteLabel = (mode == PasteImage.Mode.Whole ? "ganzes Objekt" : "Übergang") + (_pasteName != "" ? $", {_pasteName}" : "");
            _strength.Value = mode == PasteImage.Mode.Whole ? 0.45 : 0.6;
            _paste = null;
            _pasteBox.IsVisible = false;
            ShowPaste();
            _status.Text = mode == PasteImage.Mode.Whole
                ? "Eingesetzt. Rot = wird im Stil des Bildes nachgezeichnet (Stärke 0,45). Im Prompt kurz beschreiben, was eingefügt wurde, dann „Neu zeichnen“."
                : "Eingesetzt. Rot = Übergang, der neu gezeichnet wird (Stärke 0,6). Mit dem Pinsel ergänzbar, z. B. für einen Schatten.";
        }
        catch (Exception ex) { _status.Text = "Einsetzen: " + ex.Message; }
        finally { _pasteApply.IsEnabled = true; }
    }

    private void ShowVariants()
    {
        for (int i = 0; i < _variantButtons.Count; i++)
        {
            bool sel = i + 1 == _variants;
            _variantButtons[i].BackgroundColor = sel ? Ui.AccentSoft : Colors.Transparent;
            _variantButtons[i].TextColor = sel ? Ui.AccentText : Ui.Muted;
        }
    }

    private string ImageModel => _baseParams["model"]?.ToString() ?? "";

    private void ShowModel()
    {
        string img = ImageModel == "" ? "Standardmodell" : System.IO.Path.GetFileName(ImageModel);
        _modelButton.Text = _model.Id == "" ? $"Wie das Bild · {img}  ▾" : $"{_model.Label}  ▾";
        _modelNote.Text = _model.FamilyVae != null ? "Andere Modellfamilie: LoRAs des Bildes fallen weg, passende VAE wird genommen." : "";
        _modelNote.IsVisible = _model.FamilyVae != null;
    }

    private async Task ChooseModelAsync()
    {
        if (_pickModel == null) return;
        try
        {
            if (await _pickModel(ImageModel) is { } m) { _model = m; ShowModel(); }
        }
        catch (Exception ex) { _status.Text = "Modellwahl: " + ex.Message; }
    }

    private void ShowSwatches()
    {
        foreach (var v in _swatches.Children.OfType<Border>())
        {
            bool sel = v.BackgroundColor.ToArgbHex() == _canvas.PaintColor.ToArgbHex();
            v.Stroke = sel ? Ui.AccentText : Ui.Stroke;
            v.StrokeThickness = sel ? 3 : 2;
        }
    }

    private void ShowMoreText() =>
        _moreToggle.Text = (_more.IsVisible ? "▾ " : "▸ ") + (_landscape == true ? "Mehr (Seed, Steps, CFG)" : "Mehr (Umgebung, Seed, Steps)");

    private void UpdateButtons()
    {
        _undo.IsEnabled = _canvas.CanUndo; _redo.IsEnabled = _canvas.CanRedo;
        _undo.Opacity = _canvas.CanUndo ? 1 : 0.4; _redo.Opacity = _canvas.CanRedo ? 1 : 0.4;
    }

    private static void Detach(View v) { if (v.Parent is Layout l) l.Remove(v); }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width <= 0 || height <= 0) return;
        bool land = width > height;
        if (_landscape == land) return;
        _landscape = land;
        ApplyLayout(land);
    }

    private int _resolution;
    private readonly List<Button> _resButtons = new();
    private readonly View _resRow;

    private void ShowResolution()
    {
        for (int i = 0; i < _resButtons.Count; i++)
        {
            _resButtons[i].BackgroundColor = i == _resolution ? Ui.AccentSoft : Colors.Transparent;
            _resButtons[i].TextColor = i == _resolution ? Ui.AccentText : Ui.Text;
        }
    }

    private void ApplyLayout(bool land)
    {
        foreach (var v in new View[] { _canvas, _hint, _toolRow, _swatches, _sizeRow, _clear, _prompt, _prependRow, _strengthRow, _contextRow, _resRow, _variantRow, _modelRow, _moreToggle, _more, _resultsHead, _status, _progress, _extendToggle, _extendBox, _pasteToggle, _pasteBox })
            Detach(v);
        Detach(_resultsScroll);
        foreach (var v in _more.Children.OfType<View>().Where(v => v == _prependRow || v == _contextRow).ToList()) _more.Remove(v);
        _root.Children.Clear();
        _root.RowDefinitions.Clear(); _root.ColumnDefinitions.Clear();

        var stage = new Grid { BackgroundColor = Ui.Viewport };
        stage.Add(_canvas);
        var fit = new Button { Text = "⤢ Einpassen", FontSize = 13, BackgroundColor = Color.FromRgba(0, 0, 0, 0.45), TextColor = Colors.White, CornerRadius = 10, HeightRequest = 36, Padding = new Thickness(10, 0),
            HorizontalOptions = LayoutOptions.End, VerticalOptions = LayoutOptions.Start, Margin = 8 };
        fit.Clicked += (_, _) => _canvas.ResetView();
        stage.Add(fit);
        stage.Add(_hint);

        var sizeAndClear = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        sizeAndClear.Add(_sizeRow, 0); sizeAndClear.Add(_clear, 1);

        if (land)
        {
            _root.ColumnDefinitions.Add(new(GridLength.Star));
            _root.ColumnDefinitions.Add(new(new GridLength(390)));
            _root.Add(stage, 0, 0);
            var panel = new VerticalStackLayout { Spacing = 12, Padding = new Thickness(14, 12) };
            panel.Add(_toolRow); panel.Add(_swatches); panel.Add(sizeAndClear);
            panel.Add(new BoxView { HeightRequest = 1, Color = Ui.Line });
            panel.Add(_extendToggle); panel.Add(_extendBox); panel.Add(_pasteToggle); panel.Add(_pasteBox);
            panel.Add(Labeled("Was soll hier entstehen?", _prompt));
            panel.Add(_prependRow); panel.Add(_strengthRow); panel.Add(_contextRow); panel.Add(_resRow); panel.Add(_variantRow); panel.Add(_modelRow);
            panel.Add(_moreToggle); panel.Add(_more);
            panel.Add(_progress); panel.Add(_status);
            panel.Add(_resultsHead); panel.Add(_resultsScroll);
            var side = new ScrollView { Content = panel, BackgroundColor = Ui.Panel };
            _root.Add(new Border { Content = side, StrokeThickness = 0, BackgroundColor = Ui.Panel }, 1, 0);
        }
        else
        {
            _root.RowDefinitions.Add(new(new GridLength(5, GridUnitType.Star)));
            _root.RowDefinitions.Add(new(GridLength.Auto));
            _root.RowDefinitions.Add(new(new GridLength(4, GridUnitType.Star)));
            _root.Add(stage, 0, 0);
            var tools = new VerticalStackLayout { Spacing = 8, Padding = new Thickness(12, 8), BackgroundColor = Ui.Bar };
            tools.Add(_toolRow); tools.Add(_swatches); tools.Add(sizeAndClear);
            _root.Add(tools, 0, 1);
            _more.Insert(0, _contextRow);
            _more.Insert(0, _prependRow);
            var panel = new VerticalStackLayout { Spacing = 12, Padding = new Thickness(14, 10) };
            panel.Add(_extendToggle); panel.Add(_extendBox); panel.Add(_pasteToggle); panel.Add(_pasteBox);
            panel.Add(Labeled("Was soll hier entstehen?", _prompt));
            panel.Add(_strengthRow); panel.Add(_resRow); panel.Add(_variantRow); panel.Add(_modelRow);
            panel.Add(_moreToggle); panel.Add(_more);
            panel.Add(_progress); panel.Add(_status);
            panel.Add(_resultsHead); panel.Add(_resultsScroll);
            _root.Add(new ScrollView { Content = panel, BackgroundColor = Ui.Panel }, 0, 2);
        }
        ShowMoreText();
    }

    private ScrollView? _resultsScrollField;
    private ScrollView _resultsScroll => _resultsScrollField ??= new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _results, IsVisible = false };

    // ------------------------------------------------------------------ Auftrag

    private async Task GoAsync()
    {
        if (_canvas.PasteActive) { _status.Text = "Das eingefügte Bild liegt noch lose auf – erst „Einsetzen“ (unter „Bild einfügen“) oder „Verwerfen“."; return; }
        if (_canvas.Box is not { } box) { _status.Text = "Erst einen Bereich übermalen (Maske oder Farbe) oder das Bild erweitern."; return; }
        var o = new Inpaint.Options
        {
            Prompt = _prompt.Text ?? "",
            PrependImagePrompt = _prepend.IsChecked,
            Strength = Math.Round(_strength.Value, 2),
            Context = Math.Round(_context.Value, 1),
            Blur = 8,
            Count = _variants,
            Seed = long.TryParse((_seed.Text ?? "").Trim(), out var sd) ? sd : -1,
            Steps = int.TryParse((_steps.Text ?? "").Trim(), out var st) ? st : 0,
            Cfg = Ui.PD(_cfg.Text, 0),
            Model = _model.Id,
            FamilyVae = _model.Id == "" ? null : _model.FamilyVae,
            Extend = _canvas.Extended ? _extendLabel ?? "Rand" : null,
            NoExtraPeople = _noPeople.IsChecked,
            Pasted = _canvas.PastedMask ? _pasteLabel : null,
            Fine = Inpaint.Resolutions[_resolution].Fine,
            Scale = Inpaint.Resolutions[_resolution].Scale,
        };
        if (Inpaint.ScaleProblem(_canvas.ImageWidth, _canvas.ImageHeight, o.Scale) is { } big) { _status.Text = big; return; }
        Preferences.Set("ip_davor", o.PrependImagePrompt);
        if (!_canvas.Extended && !_canvas.PastedMask) Preferences.Set("ip_staerke", _strength.Value);
        Preferences.Set("ip_umgebung", _context.Value);
        _go.IsEnabled = false;
        try
        {
            _status.Text = "Bereite Bild und Maske vor …";
            int w = _canvas.ImageWidth, h = _canvas.ImageHeight;
            var (img, mask) = await Task.Run(() => (_canvas.InitImage(), _canvas.MaskPng()));
            var p = Inpaint.Build(_baseParams, Ui.DataUrl(img), Ui.DataUrl(mask), w, h, box, o);
            _pending += o.Count;
            await _enqueue(p, o.Count, Inpaint.Caption(o) + (_model.Id != "" ? ", Modell " + _model.Label : ""), OnResults);
            _status.Text = $"Eingereiht ({o.Count} Bild{(o.Count > 1 ? "er" : "")}). Ergebnisse erscheinen hier und in der Liste." + Inpaint.FineNote(p, o);
            StartTimer();
        }
        catch (Exception ex) { _status.Text = "Fehler: " + ex.Message; }
        finally { _go.IsEnabled = true; }
    }

    private void OnResults(IReadOnlyList<ResultItem> items)
    {
        _pending = Math.Max(0, _pending - Math.Max(1, items.Count));
        if (_closed.Task.IsCompleted) return;
        foreach (var r in items.Where(r => r.LocalPath != null))
        {
            var img = new Image { Source = ImageSource.FromFile(r.LocalPath), HeightRequest = 96, WidthRequest = 140, Aspect = Aspect.AspectFill };
            var b = new Border { Content = img, StrokeThickness = 2, Stroke = Ui.Stroke, StrokeShape = new RoundRectangle { CornerRadius = 8 } };
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => UseResult(r, b);
            b.GestureRecognizers.Add(tap);
            _results.Insert(0, b);
        }
        _resultsHead.IsVisible = _resultsScroll.IsVisible = _results.Count > 0;
        _status.Text = items.Count > 0 ? $"{items.Count} Ergebnis(se) fertig – antippen, um darauf weiterzuarbeiten." : "Keine Bilder erhalten.";
    }

    private void UseResult(ResultItem r, Border tile)
    {
        try
        {
            int oldW = _canvas.ImageWidth;
            _canvas.Load(r.LocalPath!);
            if (_canvas.ImageWidth > oldW && _resolution > 1) { _resolution = 1; ShowResolution(); }   // sonst würde das nächste Mal noch einmal vergrößert
            ShowExtend();
            foreach (var b in _results.Children.OfType<Border>()) b.Stroke = b == tile ? Ui.Accent : Ui.Stroke;
            _status.Text = "Arbeite auf diesem Ergebnis weiter – die Maske bleibt stehen.";
        }
        catch (Exception ex) { _status.Text = "Fehler: " + ex.Message; }
    }

    private void StartTimer()
    {
        if (_timer != null) return;
        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(400);
        _timer.Tick += (_, _) =>
        {
            var (pr, st) = _state();
            bool busy = _pending > 0 && (st ?? "").StartsWith("Generiere");
            _progress.IsVisible = busy;
            if (!busy) return;
            _progress.Progress = pr;
            _status.Text = st;
        };
        _timer.Start();
    }

    // ------------------------------------------------------------------ Schließen

    private async Task CloseAsync()
    {
        if (_closing) return;
        if (_canvas.HasStrokes && _results.Count == 0 && _pending == 0
            && !await DisplayAlertAsync("Bearbeiten", "Die Maske geht verloren. Trotzdem schließen?", "Schließen", "Weiter malen")) return;
        if (_closing) return;
        _closing = true;
        _timer?.Stop();
        try { await Navigation.PopModalAsync(); }
        finally { _closed.TrySetResult(); _canvas.Release(); }
    }

    protected override bool OnBackButtonPressed() { _ = CloseAsync(); return true; }

    /// <summary>Seite für ein Bild öffnen. <paramref name="baseParams"/>: Parameter, mit denen das Bild entstand (fremde Bilder:
    /// aktuelle Einstellungen plus Metadaten des Bildes). <paramref name="note"/>: Zusatzhinweis im Status.</summary>
    public static async Task ShowAsync(INavigation nav, string imagePath, JsonObject baseParams, EnqueueJob enqueue, Func<(double, string)> state,
                                       PickModel? pickModel = null, string? note = null, PickFile? pickFile = null)
    {
        var p = new InpaintPage(imagePath, baseParams, enqueue, state, pickModel, note, pickFile);
        await nav.PushModalAsync(p);
        await p._closed.Task;
    }
}
