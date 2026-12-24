using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>Knöpfe ↶ ↷ für ein Textfeld (Verlauf wie am PC, <see cref="TextHistory"/>).</summary>
public sealed class UndoBar : HorizontalStackLayout
{
    private readonly Editor _box;
    private readonly Button _undo, _redo;
    public TextHistory History { get; }

    /// <summary>Text wurde über Zurück/Vor gewechselt.</summary>
    public event Action<string>? Moved;

    public UndoBar(Editor box, TextHistory? history = null)
    {
        _box = box; History = history ?? new TextHistory(box.Text ?? "");
        Spacing = 6;
        Button B(string text, string what, Action act)
        {
            var b = new Button { Text = text, FontSize = 20, BackgroundColor = Ui.PanelLight, TextColor = Colors.White, WidthRequest = 52, HeightRequest = 40, Padding = 0 };
            SemanticProperties.SetDescription(b, what);
            b.Clicked += (_, _) => act();
            return b;
        }
        _undo = B("↶", "Zurück", () => Go(History.Undo(_box.Text)));
        _redo = B("↷", "Vor", () => Go(History.Redo()));
        Children.Add(_undo); Children.Add(_redo);
        box.TextChanged += (_, _) => { History.Changed(_box.Text); Show(); };
        Show();
    }

    /// <summary>Aktuellen Text als Anfang nehmen.</summary>
    public void Reset() { History.Reset(_box.Text); Show(); }

    private void Go(string? text)
    {
        if (text == null) return;
        int caret = TextHistory.CaretAfter(_box.Text ?? "", text);
        _box.Text = text;
        _box.CursorPosition = Math.Min(caret, text.Length);
        Show();
        Moved?.Invoke(text);
    }

    private void Show()
    {
        _undo.IsEnabled = History.CanUndo(_box.Text); _redo.IsEnabled = History.CanRedo;
        _undo.Opacity = _undo.IsEnabled ? 1 : 0.4; _redo.Opacity = _redo.IsEnabled ? 1 : 0.4;
    }
}
