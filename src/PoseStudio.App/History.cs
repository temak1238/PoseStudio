namespace PoseStudio.App;

/// <summary>Rückgängig und Wiederholen über Momentaufnahmen (z. B. Posen).</summary>
public sealed class History<T>(int limit = 100) where T : class
{
    private readonly List<T> _undo = new(), _redo = new();

    public event Action? Changed;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Stand vor einer Änderung merken.</summary>
    public void Push(T before)
    {
        _undo.Add(before); _redo.Clear();
        if (_undo.Count > limit) _undo.RemoveAt(0);
        Changed?.Invoke();
    }

    /// <param name="now">Aktueller Stand, wird für „Wiederholen“ gemerkt.</param>
    public T? Undo(T now) => Step(_undo, _redo, now);
    public T? Redo(T now) => Step(_redo, _undo, now);

    private T? Step(List<T> from, List<T> to, T now)
    {
        if (from.Count == 0) return null;
        var t = from[^1]; from.RemoveAt(from.Count - 1); to.Add(now);
        Changed?.Invoke();
        return t;
    }
}
