using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>Tag-Vorschläge wie die Wortvorschläge einer Handy-Tastatur: eine Zeile ganz unten auf der Seite – bei offener Tastatur
/// schiebt sie sich selbst direkt darüber (Android verkleinert die Seite nicht, die Tastatur liegt darüber). Gilt für mehrere Textfelder; es zählt das, in dem gerade
/// getippt wird. Solange die Tastatur offen ist, rückt auch der übrige Seiteninhalt so weit hoch, dass das Textfeld über der Zeile steht. Antippen ersetzt das angefangene Wort; nicht antippen = es passiert nichts.</summary>
public sealed class TagSuggestBar : ContentView
{
    private readonly Func<bool> _enabled;
    private readonly HorizontalStackLayout _row = new() { Spacing = 6, Padding = new Thickness(8, 6) };
    private Editor? _box;
    private (int Start, bool Whole, List<BooruSuggestion> Items)? _cur;
    private string? _dismissed;

    public TagSuggestBar(Func<bool> enabled)
    {
        _enabled = enabled;
        BackgroundColor = Ui.Panel;
        Content = new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = _row };
        IsVisible = false;
        BooruTags.Preload();
        HandlerChanged += (_, _) => HookKeyboard();
    }

    private bool _hooked;

    /// <summary>Bei jeder Layout-Änderung des Fensters (Tastatur auf/zu, Seite verschoben) die Zeile neu über die Tastatur setzen.</summary>
    private void HookKeyboard()
    {
        if (_hooked || Platform.CurrentActivity?.Window?.DecorView is not { } decor || decor.ViewTreeObserver is not { } vto) return;
        _hooked = true;
        vto.GlobalLayout += (_, _) => Reposition();
    }

    /// <summary>Wo beginnt die Tastatur (Bildschirm-Pixel)? Liegt die Zeile darunter, um den Unterschied nach oben schieben.</summary>
    private void Reposition()
    {
        try
        {
            if (Handler?.PlatformView is not Android.Views.View v || Platform.CurrentActivity?.Window?.DecorView is not { } decor) return;
            int ime = 0;
            var ins = AndroidX.Core.View.ViewCompat.GetRootWindowInsets(decor);
            if (ins != null) ime = ins.GetInsets(AndroidX.Core.View.WindowInsetsCompat.Type.Ime()).Bottom;
            if (ime <= 0)
            {   // Rückfallebene: sichtbarer Fensterbereich
                var r = new Android.Graphics.Rect();
                decor.GetWindowVisibleDisplayFrame(r);
                int gap = decor.RootView!.Height - r.Bottom;
                if (gap > decor.RootView.Height / 5) ime = gap;
            }
            float shift = 0;
            ShiftContent(v, decor, ime);
            if (ime > 0 && IsVisible)
            {
                var loc = new int[2];
                v.GetLocationOnScreen(loc);
                float bottom = loc[1] - v.TranslationY + v.Height;   // Unterkante ohne Verschiebung
                float kbTop = decor.RootView!.Height - ime;
                shift = Math.Min(0, kbTop - bottom);
            }
            if (Math.Abs(v.TranslationY - shift) > 1) v.TranslationY = shift;
        }
        catch { /* nur Komfort – nie abstürzen */ }
    }

    private float _shift;   // aktuelle Verschiebung des Seiteninhalts nach oben (Pixel)

    /// <summary>Alles außer der Vorschlagszeile so weit hochschieben, dass das Textfeld über ihr steht. Der Platz für die Zeile bleibt
    /// auch frei, wenn gerade nichts vorgeschlagen wird – sonst springt die Seite beim Tippen.</summary>
    private void ShiftContent(Android.Views.View bar, Android.Views.View decor, int ime)
    {
        if (bar.Parent is not Android.Views.ViewGroup page) return;
        float shift = 0;
        if (ime > 0 && _box is { IsFocused: true } && _box.Handler?.PlatformView is Android.Widget.EditText box)
        {
            float dp = box.Resources?.DisplayMetrics?.Density ?? 1;
            float barHeight = !_enabled() ? 0 : IsVisible && bar.Height > 0 ? bar.Height : 50 * dp;
            var loc = new int[2];
            box.GetLocationOnScreen(loc);
            float top = loc[1] + _shift, caretTop = top, caretBottom = top + box.Height;
            if (box.Layout is { } l)
            {
                int line = l.GetLineForOffset(Math.Max(0, box.SelectionEnd));
                float text = top + box.TotalPaddingTop - box.ScrollY;
                caretTop = text + l.GetLineTop(line); caretBottom = text + l.GetLineBottom(line);
            }
            int status = AndroidX.Core.View.ViewCompat.GetRootWindowInsets(decor)?.GetInsets(AndroidX.Core.View.WindowInsetsCompat.Type.SystemBars()).Top ?? 0;
            shift = KeyboardShift.Compute(top, top + box.Height, caretTop, caretBottom, status + 8 * dp, decor.RootView!.Height - ime - barHeight, 6 * dp);
        }
        if (Math.Abs(shift - _shift) <= 1 && (shift != 0 || _shift == 0)) return;
        _shift = shift;
        for (int i = 0; i < page.ChildCount; i++)
            if (page.GetChildAt(i) is { } c && c != bar) c.TranslationY = -shift;
    }

    private IDispatcherTimer? _follow;

    /// <summary>Solange ein Feld den Fokus hat, der Tastatur folgen: Nicht jedes Auf- und Zuklappen löst ein neues Layout aus.</summary>
    private void Follow()
    {
        if (_follow == null)
        {
            _follow = Dispatcher.CreateTimer();
            _follow.Interval = TimeSpan.FromMilliseconds(150);
            _follow.Tick += (_, _) => { Reposition(); if (_box == null || Handler == null) _follow.Stop(); };
        }
        if (!_follow.IsRunning) _follow.Start();
    }

    /// <summary>Textfeld anmelden.</summary>
    public TagSuggestBar Attach(Editor box)
    {
        box.Focused += (_, _) => { _box = box; Update(); Follow(); };
        box.Unfocused += (_, _) => Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(400), () => { if (_box == box && !box.IsFocused) { _box = null; Hide(); Reposition(); } });
        box.TextChanged += (_, _) => { if (box.IsFocused) { _box = box; Dispatcher.Dispatch(Update); } };   // Cursorstelle ist erst danach aktuell
        box.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Editor.CursorPosition) && box.IsFocused) { _box = box; Update(); } };
        return this;
    }

    public void Hide()
    {
        _cur = null;
        if (IsVisible) { _row.Children.Clear(); IsVisible = false; }
    }

    public void Update()
    {
        var box = _box;
        string text = box?.Text ?? "";
        if (box == null || !_enabled() || _dismissed == text) { Hide(); return; }
        _dismissed = null;
        int caret = Math.Clamp(box.CursorPosition, 0, text.Length);
        var res = BooruTags.Default?.SuggestAt(text, caret);
        if (res == null) { Hide(); return; }
        if (_cur is { } old && old.Start == res.Value.Start && old.Items.Select(x => x.Tag).SequenceEqual(res.Value.Items.Select(x => x.Tag))) return;
        _cur = res;
        _row.Children.Clear();
        foreach (var s in res.Value.Items)
        {
            var b = new Button
            {
                Text = s.Tag.Name + (s.Via != null ? $"  ← {s.Via}" : "") + "  · " + s.Tag.CountText,
                FontSize = 14, CornerRadius = 18, Padding = new Thickness(14, 0), HeightRequest = 38,
                BackgroundColor = Ui.PanelLight, TextColor = Colors.White, BorderColor = Ui.Accent, BorderWidth = 1,
            };
            var tag = s.Tag;
            b.Clicked += (_, _) => Accept(tag);
            _row.Children.Add(b);
        }
        IsVisible = true;
        Dispatcher.Dispatch(Reposition);
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(350), Reposition);   // Tastatur fährt evtl. noch hoch
    }

    private void Accept(BooruTag tag)
    {
        if (_cur is not { } c || _box is not { } box) return;
        string text = box.Text ?? "";
        int caret = Math.Clamp(box.CursorPosition, c.Start, text.Length);
        var (t, newCaret) = BooruTags.Apply(text, c.Start, caret, tag, c.Whole);
        _dismissed = t;   // nicht gleich denselben Tag wieder vorschlagen
        Hide();
        box.Text = t;
        box.Focus();
        Dispatcher.Dispatch(() => box.CursorPosition = Math.Min(newCaret, (box.Text ?? "").Length));
    }
}
