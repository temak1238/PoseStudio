using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Video aus einem Ergebnis: Bewegung, Endbild, Ton, Länge und Modell. Der Auftrag geht in die normale Warteschlange.</summary>
internal sealed class VideoPanel : StackPanel
{
    private static readonly int[] Sizes = [480, 544, 720];
    private readonly SwarmHub _hub;
    private readonly ResultItem _start;
    private readonly byte[] _startData;
    private readonly int _w, _h;
    private byte[]? _end;
    private List<SwarmModel?> _loras = [null];
    private readonly TextBox _prompt = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 96, MaxHeight = 240, PlaceholderText = "auf Englisch, z. B. She smiles and waves at the camera." };
    private readonly TextBox _sound = new() { MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center, PlaceholderText = "Geräusche, Musik oder Sprache auf Englisch; leer = das Modell entscheidet" };
    private readonly ComboBox _model = new(), _lora = new(), _size = new();
    private readonly SwitchRow _withSound;
    private readonly StackPanel _soundBox;
    private readonly ContentControl _length = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Image _endPicture = new() { Height = 190, Stretch = Stretch.Uniform };
    private readonly TextBlock _endHint = Kit.Text(VideoModels.EndImageHint, "dim"), _endNone = Kit.Text("Kein Endbild", "dim"), _info = Kit.Text("");
    private readonly Button _endClear;
    private NumberSlider _seconds = null!;
    private bool _filling;

    public VideoPanel(SwarmHub hub, ResultItem start, byte[] startData)
    {
        _hub = hub; _start = start; _startData = startData; Spacing = 14; (_w, _h) = Images.SizeOf(startData); var v = hub.S.Video;
        AutomationProperties.SetName(_prompt, "Bewegung"); AutomationProperties.SetName(_sound, "Klang"); AutomationProperties.SetName(_model, "Videomodell"); AutomationProperties.SetName(_lora, "Beschleunigung"); AutomationProperties.SetName(_size, "Größe");
        _endClear = Kit.Button("Kein Endbild", () => SetEnd(null)); _endNone.HorizontalAlignment = HorizontalAlignment.Center; _endNone.VerticalAlignment = VerticalAlignment.Center;
        Control Frame(string name, Control picture) { var b = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(4), Child = picture }; b[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Edge"); return Kit.Labeled(name, b); }
        var ends = Frame("Endbild (freiwillig)", new Panel { Height = 190, Children = { _endNone, _endPicture } }); Grid.SetColumn(ends, 2);
        Children.AddRange([new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), Children = { Frame("Startbild", new Image { Source = new Bitmap(new MemoryStream(startData)), Height = 190, Stretch = Stretch.Uniform }), ends } },
            Kit.Tiles(3, Kit.Button("Ergebnis …", () => hub.Host.Run(EndFromListAsync)), Kit.Button("Bild …", () => hub.Host.Run(EndFromFileAsync)), _endClear), _endHint]);

        _prompt.Text = v.LastPrompt; var moves = new WrapPanel();
        foreach (var (label, text) in VideoModels.Moves) { var b = Kit.Button("+ " + label, () => _prompt.Text = ((_prompt.Text ?? "").TrimEnd() + " " + text).Trim()); b.Margin = new Thickness(0, 0, 6, 6); b.Padding = new Thickness(10, 0); moves.Children.Add(b); }
        _withSound = Kit.Switch("Ton erzeugen", v.WithSound, _ => Show()); _sound.Text = v.Sound; _soundBox = new StackPanel { Spacing = 8, Children = { _withSound, _sound } };
        Children.AddRange([Kit.Labeled("Was sich bewegt", _prompt), moves, _soundBox, _length, Kit.Text(VideoModels.LengthTip, "dim"),
            new Section(hub.All, "Video", "Modell und Größe", Kit.Labeled("Modell", _model), Kit.Labeled("Beschleunigung", _lora), Kit.Labeled("Größe", _size)), _info]);

        var models = hub.Link.Videos; _model.ItemsSource = models.Select(m => $"{Path.GetFileNameWithoutExtension(m.Name)} ({Family(m).Label})").ToArray();
        int at = models.ToList().FindIndex(m => m.Id == v.Model || m.Name == v.Model); if (at < 0) at = Math.Max(0, models.ToList().FindIndex(m => VideoModels.FamilyOf(m) == VideoModels.MiniMaxH3));
        _model.SelectedIndex = at; _model.SelectionChanged += (_, _) => FillModel(); _lora.SelectionChanged += (_, _) => { if (!_filling) Show(); }; _size.SelectionChanged += (_, _) => { if (!_filling) Show(); };
        SetEnd(null); FillModel();
    }

    private static VideoFamily Family(SwarmModel m) => VideoModels.FamilyOf(m) ?? VideoModels.Other;
    private SwarmModel Model => _hub.Link.Videos[Math.Max(0, _model.SelectedIndex)];
    private int ShortSide => Sizes[Math.Clamp(_size.SelectedIndex, 0, Sizes.Length - 1)];
    internal string Info => _info.Text ?? "";

    /// <summary>LoRAs, Größen und Länge nach dem Modell richten.</summary>
    private void FillModel()
    {
        var m = Model; var f = Family(m); var v = _hub.S.Video; _filling = true;
        var auto = VideoModels.DefaultTurbo(m, _hub.Link.Loras); _loras = [null, .. VideoModels.LorasFor(m, _hub.Link.Loras)];
        _lora.ItemsSource = _loras.Select(l => l == null ? $"Ohne ({f.Steps} Schritte)" : Path.GetFileNameWithoutExtension(l.Name) + (VideoModels.TurboSteps(l.Name) is { } n ? $" ({n} Schritte)" : "")).ToArray();
        _lora.SelectedIndex = v.Lora == "-" ? 0 : Math.Max(0, _loras.FindIndex(l => l != null && (v.Lora == l.Name || (v.Lora == "" && l == auto))));
        int size = _size.SelectedIndex >= 0 ? _size.SelectedIndex : Math.Max(0, Array.IndexOf(Sizes, v.ShortSide));
        _size.ItemsSource = Sizes.Select(s => { var (w, h) = VideoRequest.SizeFor(_w, _h, s, f.Align); return $"{s}p ({w} × {h})"; }).ToArray(); _size.SelectedIndex = size;
        double seconds = Math.Clamp(_seconds?.Value * 0.5 ?? v.Seconds, 1, f.MaxSeconds);
        _length.Content = _seconds = new NumberSlider("Länge in Sekunden", 2, f.MaxSeconds * 2, (int)Math.Round(seconds * 2), null, 0.5); _seconds.ValueChanged += _ => Show();
        _soundBox.IsVisible = f.Audio; _filling = false; Show();
    }

    private VideoRequest Request() => new()
    {
        Prompt = _prompt.Text ?? "", Model = Model, Lora = _loras[Math.Max(0, _lora.SelectedIndex)], Seconds = _seconds.Value * 0.5, ShortSide = ShortSide, WithSound = _withSound.IsChecked, Sound = _sound.Text ?? "",
        ImageModel = _start.Sent?["model"]?.ToString() is { Length: > 0 } m ? m : _hub.S.Model,
    };

    private void Show()
    {
        var r = Request(); var (w, h) = VideoRequest.SizeFor(_w, _h, ShortSide, r.Family.Align); _sound.IsVisible = r.WithSound;
        _info.Text = $"{w} × {h}, {r.Frames} Bilder ({r.Family.SecondsOf(r.Frames):0.0} s), {r.Steps} Schritte. Geschätzt {Math.Ceiling(VideoRequest.EstimateSeconds(r.Family, w, h, r.Frames, r.Steps) / 60):0} min, beim ersten Lauf eines Modells länger.";
    }

    private void SetEnd(byte[]? data) { _end = data; _endPicture.Source = data == null ? null : new Bitmap(new MemoryStream(data)); _endNone.IsVisible = data == null; _endHint.IsVisible = _endClear.IsEnabled = data != null; }

    private async Task EndFromListAsync()
    {
        var tiles = _hub.Results.Done.Where(r => !r.IsVideo && r != _start).Take(200).Select(r => new Tile(r.Caption, r.Starred ? "Mit Stern" : "Ohne Stern", r, _ => _hub.ThumbAsync(r))).ToList();
        if (tiles.Count == 0) { await _hub.Host.MessageAsync("Endbild", "Es gibt noch kein anderes Ergebnis."); return; }
        if (await _hub.Host.ShowAsync("Endbild wählen", new TilePicker(_hub.Host, tiles, 150, 190), true, ("Abbrechen", null)) is ResultItem r) { await _hub.Results.NeedAsync(r); SetEnd(await File.ReadAllBytesAsync(r.File!)); }
    }

    private async Task EndFromFileAsync() { if (await _hub.Host.PickFileAsync("Endbild wählen", Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll) is { } f) { Images.SizeOf(f.Data); SetEnd(f.Data); } }

    /// <summary>Auftrag bauen und die Wahl für das nächste Mal merken.</summary>
    public async Task<(JsonObject P, string What, bool Lora)> BuildAsync()
    {
        var r = Request(); if (r.Prompt.Trim() == "") throw new InvalidOperationException("Bitte beschreiben, was sich bewegen soll.");
        if (r.ImageModel == "") throw new InvalidOperationException("Bitte zuerst unter „Modell“ ein Bildmodell wählen, SwarmUI verlangt auch für Videos eins.");
        var v = _hub.S.Video; v.Model = r.Model.Id; v.Lora = r.Lora?.Name ?? "-"; v.Seconds = r.Seconds; v.ShortSide = r.ShortSide; v.Sound = r.Sound; v.WithSound = r.WithSound; v.LastPrompt = r.Prompt; _hub.Touch();
        var (w, h) = VideoRequest.SizeFor(_w, _h, r.ShortSide, r.Family.Align); var end = _end;
        static string Url(byte[] jpg) => "data:image/jpeg;base64," + Convert.ToBase64String(jpg);
        var p = await Task.Run(() => r.Build(Url(GenRequest.Fit(_startData, w, h, new NoiseSettings(0, 1, 0, 1, false))), w, h, end == null ? null : Url(GenRequest.Fit(end, w, h, new NoiseSettings(0, 1, 0, 1, false)))));
        return (p, r.Describe(w, h, end != null), r.Lora != null);
    }
}
