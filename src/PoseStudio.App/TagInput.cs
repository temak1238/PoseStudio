using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Textfeld mit Danbooru-Vorschlägen in einer Zeile darunter. Antippen übernimmt, Tab nimmt den ersten, Esc blendet aus.</summary>
internal sealed class TagInput : UserControl
{
    private readonly Func<bool> _enabled;
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly ScrollViewer _bar;
    private (int Start, bool Whole, List<BooruSuggestion> Items)? _now;
    private string? _dismissed;

    public TagInput(TextBox box, Func<bool> enabled)
    {
        Box = box; _enabled = enabled; BooruTags.Preload();
        _bar = new ScrollViewer { Content = _row, IsVisible = false, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 6, 0, 0) };
        Content = new StackPanel { Children = { box, _bar } };
        box.TextChanged += (_, _) => { if (box.IsFocused) Dispatcher.UIThread.Post(Update); };   // die Cursorstelle stimmt erst danach
        box.PropertyChanged += (_, e) => { if (e.Property == TextBox.CaretIndexProperty && box.IsFocused) Dispatcher.UIThread.Post(Update); };
        // Etwas später ausblenden, sonst verschwindet der Vorschlag unter dem Finger
        box.LostFocus += (_, _) => DispatcherTimer.RunOnce(() => { if (!box.IsFocused) Hide(); }, TimeSpan.FromMilliseconds(400));
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!_bar.IsVisible) return;
            if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None) { Accept(_now!.Value.Items[0].Tag); e.Handled = true; }
            else if (e.Key == Key.Escape) { _dismissed = box.Text; Hide(); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    public TextBox Box { get; }
    internal IReadOnlyList<string> Offered => _now?.Items.Select(i => i.Tag.Name).ToArray() ?? [];
    private void Hide() { _now = null; _bar.IsVisible = false; _row.Children.Clear(); }

    internal void Update()
    {
        string text = Box.Text ?? "";
        if (!_enabled() || _dismissed == text || BooruTags.Default?.SuggestAt(text, Math.Clamp(Box.CaretIndex, 0, text.Length)) is not { Items.Count: > 0 } r) { Hide(); return; }
        _dismissed = null;
        if (_now is { } old && old.Start == r.Start && old.Items.Select(i => i.Tag).SequenceEqual(r.Items.Select(i => i.Tag))) return;
        _now = r; _row.Children.Clear();
        foreach (var s in r.Items) { var b = Kit.Button(s.Tag.Name + (s.Via != null ? $"  ← {s.Via}" : "") + "  · " + s.Tag.CountText, () => Accept(s.Tag)); b.Focusable = false; _row.Children.Add(b); }
        _bar.Offset = default; _bar.IsVisible = true;
    }

    private void Accept(BooruTag tag)
    {
        if (_now is not { } n) return;
        string text = Box.Text ?? ""; var (t, caret) = BooruTags.Apply(text, n.Start, Math.Clamp(Box.CaretIndex, n.Start, text.Length), tag, n.Whole);
        _dismissed = t; Hide(); Box.Text = t; Box.Focus(); Box.CaretIndex = Math.Min(caret, t.Length);
    }
}
