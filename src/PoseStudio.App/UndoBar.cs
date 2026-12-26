using Avalonia.Controls;
using Avalonia.Layout;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Zurück und Vor für ein Textfeld. Der Verlauf kommt von außen, damit er einen Neuaufbau der Seite übersteht.</summary>
internal sealed class UndoBar : StackPanel
{
    private readonly TextBox _box;
    private readonly TextHistory _history;
    private readonly Button _undo, _redo;

    public UndoBar(TextBox box, TextHistory history, string what)
    {
        _box = box; _history = history; Orientation = Orientation.Horizontal; Spacing = 6; HorizontalAlignment = HorizontalAlignment.Right;
        _undo = Kit.Icon("undo", $"{what}: Zurück", () => Go(_history.Undo(_box.Text))); _redo = Kit.Icon("redo", $"{what}: Vor", () => Go(_history.Redo()));
        Children.Add(_undo); Children.Add(_redo);
        box.TextChanged += (_, _) => { _history.Changed(_box.Text); Show(); };
        Show();
    }

    private void Go(string? text)
    {
        if (text == null) return;
        int caret = TextHistory.CaretAfter(_box.Text ?? "", text); _box.Text = text; _box.CaretIndex = Math.Min(caret, text.Length); Show();
    }

    private void Show() { _undo.IsEnabled = _history.CanUndo(_box.Text); _redo.IsEnabled = _history.CanRedo; }
}
