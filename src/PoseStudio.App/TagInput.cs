using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Textfeld mit Danbooru-Vorschlägen darunter, umbrochen auf drei Reihen, in schmalen Spalten vier ohne Anzahl. Antippen übernimmt, Tab nimmt den ersten, Esc blendet aus.</summary>
internal sealed class TagInput : UserControl
{
    private readonly Func<bool> _enabled;
    private const int Most = 12;
    private const double RowHeight = 36, Space = 6;
    // Was nicht mehr in die Reihen passt, wird abgeschnitten: Die Höhe geht genau auf, es bleibt kein halber Knopf stehen
    private readonly WrapPanel _bar = new() { IsVisible = false, ItemSpacing = Space, LineSpacing = Space, ClipToBounds = true, Margin = new Thickness(0, 6, 0, 0) };
    private (int Start, bool Whole, List<BooruSuggestion> Items)? _now;
    private string? _dismissed;

    public TagInput(TextBox box, Func<bool> enabled)
    {
        Box = box; _enabled = enabled; BooruTags.Preload();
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
    private void Hide() { _now = null; _bar.IsVisible = false; _bar.Children.Clear(); }

    internal void Update()
    {
        string text = Box.Text ?? "";
        if (!_enabled() || _dismissed == text || BooruTags.Default?.SuggestAt(text, Math.Clamp(Box.CaretIndex, 0, text.Length), Most) is not { Items.Count: > 0 } r) { Hide(); return; }
        _dismissed = null;
        if (_now is { } old && old.Start == r.Start && old.Items.Select(i => i.Tag).SequenceEqual(r.Items.Select(i => i.Tag))) return;
        _now = r; _bar.Children.Clear();
        bool narrow = Bounds.Width < 480; int rows = narrow ? 4 : 3; _bar.MaxHeight = rows * RowHeight + (rows - 1) * Space;
        foreach (var s in r.Items) _bar.Children.Add(Chip(s, !narrow));
        _bar.IsVisible = true;
        // am Tablet nicht hinter der Bildschirmtastatur verstecken; zwei Reihen genügen, sonst rutscht der Text oben hinaus
        Dispatcher.UIThread.Post(() => { if (_bar.IsVisible) _bar.BringIntoView(new Rect(0, 0, 1, Math.Min(_bar.Bounds.Height, 2 * RowHeight + Space))); }, DispatcherPriority.Background);
    }

    private Button Chip(BooruSuggestion s, bool withCount)
    {
        var name = new TextBlock { Text = s.Tag.Name + (s.Via != null ? $"  ← {s.Via}" : ""), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        var count = new TextBlock { Text = s.Tag.CountText, FontSize = 12, Opacity = 0.6, IsVisible = withCount, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) }; Grid.SetColumn(count, 1);
        var b = new Button { Content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { name, count } }, MinHeight = RowHeight, Height = RowHeight, Padding = new Thickness(10, 0), Focusable = false, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(b, s.Tag.Name); b.Click += (_, _) => Accept(s.Tag); return b;
    }

    private void Accept(BooruTag tag)
    {
        if (_now is not { } n) return;
        string text = Box.Text ?? ""; var (t, caret) = BooruTags.Apply(text, n.Start, Math.Clamp(Box.CaretIndex, n.Start, text.Length), tag, n.Whole);
        _dismissed = t; Hide(); Box.Text = t; Box.Focus(); Box.CaretIndex = Math.Min(caret, t.Length);
    }
}
