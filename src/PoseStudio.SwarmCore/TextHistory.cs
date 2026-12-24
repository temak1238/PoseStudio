namespace PoseStudio.Swarm;

/// <summary>Zurück/Vor für ein Textfeld: merkt sich Stände statt einzelner Zeichen. Zügiges Tippen zählt als ein Schritt; Einfügen,
/// Vorschläge und ersetzte Prompts sind immer ein eigener.</summary>
public sealed class TextHistory
{
    private const int Max = 100;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1.2);
    private readonly List<string> _v = new() { "" };
    private int _i;
    private bool _typing;
    private DateTime _last;
    private readonly bool _skipEmpty;

    /// <param name="skipEmpty">Leeren nicht als Stand merken (Vorschlagsfeld, das vor jeder Anfrage geleert wird).</param>
    public TextHistory(string start = "", bool skipEmpty = false) { _v[0] = start; _skipEmpty = skipEmpty; }

    public static string Norm(string? s) => (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>Geänderten Text melden (auch nach Undo/Redo erlaubt, dann passiert nichts).</summary>
    public void Changed(string? text, DateTime? now = null)
    {
        string t = text ?? "";
        if (Norm(t) == Norm(_v[_i]) || (_skipEmpty && t == "")) return;
        var at = now ?? DateTime.UtcNow;
        bool small = DiffSize(_v[_i], t) <= 2;
        bool merge = small && _typing && at - _last < Pause && _i == _v.Count - 1 && _i > 0;
        if (merge) _v[_i] = t;
        else
        {
            _v.RemoveRange(_i + 1, _v.Count - _i - 1);
            _v.Add(t);
            if (_v.Count > Max) _v.RemoveAt(0);
            _i = _v.Count - 1;
        }
        _typing = small; _last = at;
    }

    /// <summary>Von vorn beginnen (Programmstart).</summary>
    public void Reset(string? text) { _v.Clear(); _v.Add(text ?? ""); _i = 0; _typing = false; }

    private bool Away(string? current) => Norm(current) != Norm(_v[_i]);
    // leerer Anfangsstand eines Vorschlagsfelds ist kein Ziel
    private int First => _skipEmpty && _v[0] == "" ? 1 : 0;

    public bool CanUndo(string? current) => _i > First || (Away(current) && _i >= First);
    public bool CanRedo => _i < _v.Count - 1;

    /// <summary>Vorheriger Stand; null = keiner da.</summary>
    public string? Undo(string? current)
    {
        if (!CanUndo(current)) return null;
        if (!Away(current)) _i--;
        _typing = false;
        return _v[_i];
    }

    public string? Redo()
    {
        if (!CanRedo) return null;
        _typing = false;
        return _v[++_i];
    }

    /// <summary>Unabhängige Kopie (großer Editor: Abbrechen lässt den Verlauf der Hauptseite unberührt).</summary>
    public TextHistory Clone()
    {
        var c = new TextHistory("", _skipEmpty);
        c._v.Clear(); c._v.AddRange(_v); c._i = _i;
        return c;
    }

    /// <summary>Wie viele Zeichen sich höchstens unterscheiden (ohne gemeinsamen Anfang und Schluss).</summary>
    private static int DiffSize(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length), p = 0, s = 0;
        while (p < n && a[p] == b[p]) p++;
        while (s < n - p && a[a.Length - 1 - s] == b[b.Length - 1 - s]) s++;
        return Math.Max(a.Length, b.Length) - p - s;
    }

    /// <summary>Cursorstelle nach dem Wechsel von a nach b: hinter der geänderten Stelle.</summary>
    public static int CaretAfter(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length), s = 0;
        while (s < n && a[a.Length - 1 - s] == b[b.Length - 1 - s]) s++;
        return b.Length - s;
    }
}
