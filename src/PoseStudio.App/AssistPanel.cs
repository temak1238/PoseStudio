using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>„Prompt verbessern“ und „Bild → Prompt“ mit einem Sprachmodell. Übernommen wird erst auf Knopfdruck.</summary>
internal sealed class AssistPanel : StackPanel
{
    private readonly SwarmHub _hub;
    private readonly AssistRequest _request;
    private readonly bool _image;
    private byte[]? _jpeg;
    private CancellationTokenSource? _run;
    private AssistResult? _result;
    private readonly Dictionary<string, AssistResult> _known = new();   // Hinweise zu jedem Vorschlag (Zurück/Vor)
    private readonly TextBox _new = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 130, MaxHeight = 320, PlaceholderText = "Hier erscheint der Vorschlag. Du kannst ihn ändern." };
    private readonly TextBlock _changes = Kit.Text("", "dim"), _status = Kit.Text("");
    private readonly Image _picture = new() { MaxHeight = 240, Stretch = Stretch.Uniform };
    private readonly Button _go, _drop;

    public AssistPanel(SwarmHub hub, AssistRequest request, Func<Task> setup)
    {
        _hub = hub; _request = request; _image = request.Mode == AssistMode.Image; _jpeg = request.Jpeg; Spacing = 14; var s = hub.S.Llm;
        AutomationProperties.SetName(_new, "Vorschlag");
        _go = Kit.Button("Vorschlag holen", () => { if (_run != null) _run.Cancel(); else hub.Host.Run(RunAsync); }, "go");
        _drop = Kit.Button("Unbekannte Tags entfernen", () => { if (_result is not { } r) return; _result = r with { Added = r.Added.Except(r.Unknown).ToList(), Unknown = [] }; _new.Text = PromptAssist.Without(_new.Text ?? "", r.Unknown); ShowChanges(); });
        ComboBox Pick(string name, string[] items, int at, Action<int> set) { var c = new ComboBox { ItemsSource = items, SelectedIndex = Math.Clamp(at, 0, items.Length - 1) }; AutomationProperties.SetName(c, name); c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) { set(c.SelectedIndex); hub.Touch(); } }; return c; }
        if (_image)
        {
            var parts = new WrapPanel();
            for (int i = 0; i < PromptAssist.PartNames.Length; i++)
            {
                var part = (ImageParts)(1 << i); var b = new ToggleButton { Content = PromptAssist.PartNames[i], IsChecked = s.Parts.HasFlag(part), Classes = { "tag" } };
                b.IsCheckedChanged += (_, _) => { s.Parts = b.IsChecked == true ? s.Parts | part : s.Parts & ~part; hub.Touch(); }; parts.Children.Add(b);
            }
            Children.AddRange([_picture, Kit.Button("Anderes Bild …", () => hub.Host.Run(PickAsync)), Kit.Labeled("Was beschreiben", parts), Kit.Labeled("Form", Pick("Form", PromptAssist.FormatNames, (int)s.Format, i => s.Format = (AssistFormat)i))]); ShowPicture();
        }
        else Children.AddRange([Kit.Labeled("Bisheriger Prompt", new SelectableTextBlock { Text = request.Prompt == "" ? "(leer)" : request.Prompt, TextWrapping = TextWrapping.Wrap, FontSize = 13 }), Kit.Labeled("Aufgabe", Pick("Aufgabe", PromptAssist.Modes, (int)s.Mode, i => s.Mode = (AssistMode)i))]);
        var ask = new TextBox { Text = s.Instruction, PlaceholderText = "auch deutsch, z. B. mehr Abendstimmung", MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center }; AutomationProperties.SetName(ask, "Anweisung"); ask.TextChanged += (_, _) => { s.Instruction = (ask.Text ?? "").Trim(); hub.Touch(); };
        var undo = new UndoBar(_new, new TextHistory("", skipEmpty: true), "Vorschlag");
        _new.TextChanged += (_, _) => { if (_known.TryGetValue(TextHistory.Norm(_new.Text), out var r)) { _result = r; ShowChanges(); } };
        Children.AddRange([Kit.Labeled("Anweisung (freiwillig)", ask), _go, _status, Kit.Labeled("Vorschlag", _new), undo, _changes, _drop, Kit.Button("Sprachmodell einstellen …", () => hub.Host.Run(setup))]);
        DetachedFromVisualTree += (_, _) => _run?.Cancel();
        ShowChanges();
    }

    /// <summary>Der Vorschlag, wie er im Feld steht.</summary>
    public string Text => (_new.Text ?? "").Trim();
    internal Button Go => _go;
    internal string Status => _status.Text ?? "";

    private void ShowPicture() => _picture.Source = _jpeg == null ? null : new Bitmap(new MemoryStream(_jpeg));

    private async Task PickAsync()
    {
        if (await _hub.Host.PickFileAsync("Bild wählen", Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll) is not { } f) return;
        _run?.Cancel(); _jpeg = await Task.Run(() => ToJpeg(f.Data)); _result = null; _new.Text = ""; ShowPicture(); ShowChanges();
    }

    /// <summary>Bild fürs Sprachmodell: aufgerichtet, höchstens 1024 Punkte lang, ohne Metadaten.</summary>
    public static byte[] ToJpeg(byte[] file) { var p = Images.Decode(file, 1024, false); return Images.Encode(p.Data, p.Width, p.Height, false, 90); }

    private async Task RunAsync()
    {
        var s = _hub.S.Llm; var run = _run = new CancellationTokenSource(); _result = null; ShowChanges();
        _go.Content = "Stopp"; _status.Text = $"{s.Model} {(_image ? "sieht sich das Bild an" : "schreibt")} …";
        try
        {
            var r = await PromptAssist.RunAsync(s, _request with { Mode = _image ? AssistMode.Image : s.Mode, Instruction = s.Instruction, Jpeg = _jpeg, Parts = s.Parts, Format = s.Format }, run.Token);
            _result = r; _known[TextHistory.Norm(r.Prompt)] = r; _new.Text = r.Prompt; _status.Text = r.Notes == "" ? "Fertig." : r.Notes; ShowChanges();
        }
        catch (OperationCanceledException) { _status.Text = "Abgebrochen."; }
        catch (LlmException ex) { _status.Text = ex.Message; }
        finally { run.Dispose(); _run = null; _go.Content = "Vorschlag holen"; }
    }

    private void ShowChanges()
    {
        var l = new List<string>();
        if (_result is { } r)
        {
            if (r.Added.Except(r.Unknown).ToList() is { Count: > 0 } add) l.Add("Neu: " + string.Join(", ", add));
            if (r.Removed.Count > 0) l.Add("Entfallen: " + string.Join(", ", r.Removed));
            if (r.Unknown.Count > 0) l.Add("Keine Danbooru-Tags: " + string.Join(", ", r.Unknown));
        }
        _changes.Text = string.Join("\n", l); _changes.IsVisible = l.Count > 0; _drop.IsVisible = _result is { Unknown.Count: > 0 };
    }
}
