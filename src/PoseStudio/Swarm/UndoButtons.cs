using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PoseStudio.Swarm;

/// <summary>Knöpfe ↶ ↷ für ein Textfeld. Strg+Z/Strg+Y im Feld nutzen denselben Verlauf, damit beide nicht auseinanderlaufen.</summary>
internal sealed class UndoButtons : StackPanel
{
    private readonly TextBox _box;
    private readonly TextHistory _h;
    private readonly Button _undo = Make("↶", "Zurück (Strg+Z)"), _redo = Make("↷", "Vor (Strg+Y)");

    /// <summary>Text wurde über Zurück/Vor gewechselt.</summary>
    public event Action<string>? Moved;

    private static Button Make(string text, string tip)
    {
        var b = new Button { Content = text, ToolTip = tip, FontSize = 16, Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(0, 0, 4, 0), Focusable = false };
        ToolTipService.SetShowOnDisabled(b, true);
        return b;
    }

    public UndoButtons(TextBox box, bool skipEmpty = false)
    {
        _box = box; _h = new TextHistory(box.Text, skipEmpty);
        Orientation = Orientation.Horizontal;
        Children.Add(_undo); Children.Add(_redo);
        box.IsUndoEnabled = false;
        box.TextChanged += (_, _) => { _h.Changed(box.Text); Show(); };
        box.PreviewKeyDown += (_, e) =>
        {
            var m = Keyboard.Modifiers;
            if (m == ModifierKeys.Control && e.Key == Key.Z) { Undo(); e.Handled = true; }
            else if ((m == ModifierKeys.Control && e.Key == Key.Y) || (m == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z)) { Redo(); e.Handled = true; }
        };
        _undo.Click += (_, _) => Undo();
        _redo.Click += (_, _) => Redo();
        Show();
    }

    /// <summary>Aktuellen Text als Anfang nehmen.</summary>
    public void Reset() { _h.Reset(_box.Text); Show(); }

    public void Undo() => Go(_h.Undo(_box.Text));
    public void Redo() => Go(_h.Redo());

    private void Go(string? text)
    {
        if (text == null) return;
        int caret = TextHistory.CaretAfter(_box.Text, text);
        _box.Text = text;
        _box.CaretIndex = Math.Min(caret, _box.Text.Length);
        Show();
        Moved?.Invoke(text);
    }

    private void Show() { _undo.IsEnabled = _h.CanUndo(_box.Text); _redo.IsEnabled = _h.CanRedo; }

    internal (bool Undo, bool Redo) TestState => (_undo.IsEnabled, _redo.IsEnabled);
}
