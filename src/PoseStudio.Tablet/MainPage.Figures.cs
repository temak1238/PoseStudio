using Microsoft.Maui.Controls.Shapes;
using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>Regional Prompt auf dem Tablet: Bereiche der Figuren aus der Regionen-Karte der Vorlage (regionen.png), je Figur ein
/// einklappbarer Abschnitt mit Charakter, Prompt und Nachbessern. Gilt nur für Posen-Vorlagen.</summary>
public sealed partial class MainPage
{
    private readonly VerticalStackLayout _figuresBox = new() { Spacing = 8, IsVisible = false };
    private List<FigureRegions.Region> _regions = new();
    /// <summary>Ansicht je Figur aus der Vorlage (vorlage.json, neuere Exporte), sonst null.</summary>
    private List<string>? _templateViews;
    private string? _regionsFor;

    /// <summary>Bereiche der aktuellen Vorlage (leer, wenn keine Posen-Vorlage oder nur eine Figur).</summary>
    private IReadOnlyList<FigureRegions.Region>? TemplateRegions => _source.SelectedIndex == 1 && _regions.Count >= 2 ? _regions : null;

    /// <summary>Regionen-Karte der Vorlage lesen (im Hintergrund) und die Abschnitte neu aufbauen.</summary>
    private async Task LoadRegionsAsync()
    {
        var t = _source.SelectedIndex == 1 ? CurrentTemplate() : null;
        string? uri = t?.Files.GetValueOrDefault(TabletTemplate.RegionsFile);
        if (uri == _regionsFor && _figuresBox.Children.Count > 0) return;
        _regionsFor = uri;
        var list = new List<FigureRegions.Region>();
        List<string>? views = null;
        if (t?.Files.GetValueOrDefault(TabletTemplate.InfoFile) is { } infoUri)
            try { views = await Task.Run(() => System.Text.Json.JsonSerializer.Deserialize<TabletTemplate.Info>(AndroidStore.Read(infoUri))?.Views); } catch { }
        if (uri != null)
        {
            try
            {
                list = await Task.Run(() =>
                {
                    byte[] data = AndroidStore.Read(uri);
                    using var bmp = Android.Graphics.BitmapFactory.DecodeByteArray(data, 0, data.Length) ?? throw new InvalidOperationException("Regionen-Karte nicht lesbar.");
                    var px = new int[bmp.Width * bmp.Height];
                    bmp.GetPixels(px, 0, bmp.Width, 0, 0, bmp.Width, bmp.Height);
                    return FigureRegions.Detect(px, bmp.Width, bmp.Height, FigureRegions.Palette.Length);
                });
            }
            catch (Exception ex) { _status.Text = "Regionen-Karte: " + ex.Message; }
        }
        if (uri != _regionsFor) return;   // inzwischen andere Vorlage
        _regions = list;
        _templateViews = views is { Count: > 0 } ? views : null;
        BuildFiguresBox();
    }

    private string CurrentFamily => FindModel(S.Model)?.Family ?? "";

    private void BuildFiguresBox()
    {
        _figuresBox.Children.Clear();
        _figuresBox.IsVisible = TemplateRegions != null;
        if (TemplateRegions is not { } regions) return;
        var on = new Switch { IsToggled = S.Regional, OnColor = Ui.Accent, VerticalOptions = LayoutOptions.Center };
        on.Toggled += (_, e) => { S.Regional = e.Value; SaveSoon(); BuildFiguresBox(); };
        bool sentences = FigureRegions.ModeFor(CurrentFamily) == FigureRegions.Mode.Sentences;
        _figuresBox.Add(new HorizontalStackLayout { Spacing = 8, Children = { on, new Label { Text = $"Prompt je Figur ({regions.Count} Figuren in der Vorlage)", TextColor = Ui.Text, FontSize = 14, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center } } });
        _figuresBox.Add(new Label
        {
            FontSize = 12, TextColor = Ui.Muted, LineBreakMode = LineBreakMode.WordWrap,
            Text = sentences ? "Anima: als Ortssätze an den Prompt („On the left: …“). Der Prompt oben beschreibt Szene und Stil."
                             : "SDXL: jede Figur bekommt ihren Bildbereich (<region>). Der Prompt oben beschreibt Szene und Stil.",
        });
        if (SwarmSettings.PersonYolo == null && _yolos.Count > 0)
            ((Label)_figuresBox.Children[^1]).Text += " Für „Nachbessern“ je Figur fehlt auf dem Server ein YOLO-Personenmodell (z. B. person_yolov8s-seg.pt).";
        if (!S.Regional) return;
        var same = new Switch { IsToggled = S.SameCharacter, OnColor = Ui.Accent, VerticalOptions = LayoutOptions.Center };
        same.Toggled += (_, e) => { S.SameCharacter = e.Value; SaveSoon(); BuildFiguresBox(); };
        _figuresBox.Add(new HorizontalStackLayout { Spacing = 8, Children = { same, new Label { Text = "Gleicher Charakter (Character Sheet)", TextColor = Ui.Text, FontSize = 14, VerticalOptions = LayoutOptions.Center } } });
        if (S.SameCharacter)
        {
            _figuresBox.Add(new Label { FontSize = 12, TextColor = Ui.Muted, LineBreakMode = LineBreakMode.WordWrap,
                Text = "Charakter und Aussehen oben eintragen (gilt für alle Figuren). Pose Studio ergänzt „multiple views“ (und hält Schrift per Negativ-Prompt fern); je Figur optional ein Zusatz (Pose, Ausdruck)."
                       + (_templateViews == null ? " Diese Vorlage ist älter und kennt die Ansichten nicht – „from behind“ usw. ins Zusatzfeld schreiben oder die Vorlage neu exportieren." : "") });
            if (_templateViews != null)
            {
                var auto = new Switch { IsToggled = S.SheetViews, OnColor = Ui.Accent, VerticalOptions = LayoutOptions.Center };
                auto.Toggled += (_, e) => { S.SheetViews = e.Value; SaveSoon(); BuildFiguresBox(); };
                _figuresBox.Add(new HorizontalStackLayout { Spacing = 8, Children = { auto, new Label { Text = "Ansicht je Figur automatisch (aus der Vorlage)", TextColor = Ui.Text, FontSize = 14, VerticalOptions = LayoutOptions.Center } } });
            }
            foreach (var r in regions) _figuresBox.Add(SheetSection(r.Figure, FigureRegions.GermanLocation(regions, r.Figure)));
            return;
        }
        foreach (var r in regions) _figuresBox.Add(FigureSection(r.Figure, FigureRegions.GermanLocation(regions, r.Figure)));
    }

    private View SheetSection(int fi, string location)
    {
        var fp = S.FigurePromptAt(fi);
        string view = S.SheetViews && _templateViews != null && fi < _templateViews.Count ? _templateViews[fi] : "";
        var e = new Entry { Text = fp.SheetText, Placeholder = view != "" ? "Zusatz, z. B. arms crossed, smile" : "Zusatz, z. B. from behind, arms crossed", TextColor = Ui.Text, PlaceholderColor = Ui.Muted };
        e.TextChanged += (_, _) => { fp.SheetText = e.Text ?? ""; SaveSoon(); };
        return Row($"Figur {fi + 1} ({location})" + (view != "" ? $"\n{FigureRegions.GermanView(view)}" : ""), e);
    }

    private View FigureSection(int fi, string location)
    {
        var fp = S.FigurePromptAt(fi);
        var head = new Label { FontSize = 15, FontAttributes = FontAttributes.Bold, TextColor = Ui.Text, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1, Padding = new Thickness(0, 6) };
        var body = new VerticalStackLayout { Spacing = 8, Padding = new Thickness(14, 0, 0, 6) };
        void Head() { head.Text = (fp.Open ? "▾  " : "▸  ") + $"Figur {fi + 1} ({location})" + (fp.IsEmpty ? " – leer" : " – " + fp.Full); body.IsVisible = fp.Open; }
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => { fp.Open = !fp.Open; Head(); SaveSoon(); };
        head.GestureRecognizers.Add(tap);

        var chr = new Entry { Text = fp.Character, Placeholder = "Charakter dieser Figur", TextColor = Ui.Text, PlaceholderColor = Ui.Muted };
        chr.TextChanged += (_, _) =>
        {
            fp.Character = chr.Text ?? "";
            if (fp.CharacterTrigger != "" && !fp.Character.Contains(fp.CharacterTrigger, StringComparison.OrdinalIgnoreCase)) fp.CharacterTrigger = "";
            Head(); SaveSoon();
        };
        var find = Btn("Suchen …", () => AnimaDexPage.ShowAsync(Navigation, S, (entry, text) =>
        {
            fp.CharacterTrigger = entry.PromptText(false);
            chr.Text = text;
        }, false));
        var clr = Btn("✕", () => { chr.Text = ""; fp.CharacterTrigger = ""; return Task.CompletedTask; });
        body.Add(Row("Charakter", chr, Cols(find, clr)));

        var prompt = new Editor { Text = fp.Text, Placeholder = "Haare, Kleidung, Ausdruck … (englische Tags)", AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 60,
                                  TextColor = Ui.Text, PlaceholderColor = Ui.Muted, BackgroundColor = Ui.PanelLight };
        prompt.TextChanged += (_, _) => { fp.Text = prompt.Text ?? ""; Head(); SaveSoon(); };
        body.Add(prompt);

        var refOn = new Switch { IsToggled = fp.Refine > 0, OnColor = Ui.Accent, VerticalOptions = LayoutOptions.Center };
        var refSl = new Slider { Minimum = 0.2, Maximum = 0.8, Value = fp.Refine > 0 ? fp.Refine : 0.45, MinimumTrackColor = Ui.Accent, MaximumTrackColor = Ui.Stroke, ThumbColor = Ui.AccentText, IsEnabled = fp.Refine > 0 };
        var refVal = new Label { TextColor = Ui.Text, FontSize = 14, WidthRequest = 48, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.End };
        var refText = new Entry { Text = fp.RefineText, Placeholder = "Prompt fürs Nachbessern (leer = wie oben, z. B. <lora:…>)", TextColor = Ui.Text, PlaceholderColor = Ui.Muted, IsVisible = fp.Refine > 0 };
        void ShowVal() => refVal.Text = Ui.F(Math.Round(refSl.Value, 2));
        ShowVal();
        refOn.Toggled += (_, e) => { fp.Refine = e.Value ? Math.Round(refSl.Value, 2) : 0; refSl.IsEnabled = e.Value; refText.IsVisible = e.Value; SaveSoon(); };
        refSl.ValueChanged += (_, _) => { ShowVal(); if (refOn.IsToggled) { fp.Refine = Math.Round(refSl.Value, 2); SaveSoon(); } };
        refText.TextChanged += (_, _) => { fp.RefineText = refText.Text ?? ""; SaveSoon(); };
        var refRow = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        refRow.Add(refOn, 0);
        refRow.Add(new Label { Text = "Nachbessern", TextColor = Ui.Text, FontSize = 14, VerticalOptions = LayoutOptions.Center }, 1);
        refRow.Add(refSl, 2); refRow.Add(refVal, 3);
        body.Add(refRow);
        body.Add(refText);
        Head();
        return new Border { StrokeThickness = 0, BackgroundColor = Colors.Transparent, Content = new VerticalStackLayout { Spacing = 0, Children = { head, body } } };
    }
}
