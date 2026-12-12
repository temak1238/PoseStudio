using Android.Graphics;
using Android.Views;
using Android.Widget;
using PoseStudio.Model;

namespace PoseStudio.Mobile;

/// <summary>Einklappbare Abschnitte der Seitenleiste und der Abschnitt „Objekt in der Hand“.</summary>
public partial class MainActivity
{
    private HashSet<string>? _open;

    private HashSet<string> OpenSections
    {
        get
        {
            if (_open != null) return _open;
            var saved = GetSharedPreferences("posieren", Android.Content.FileCreationMode.Private)?.GetString("abschnitte", null);
            _open = saved == null ? new HashSet<string> { "Körper", "Kleidung", "Licht", "Hände" } : saved.Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            return _open;
        }
    }

    /// <summary>Abschnitt mit Kopfzeile (▾/▸ zum Ein- und Ausklappen); liefert den Inhaltsbereich.</summary>
    private LinearLayout Section(LinearLayout parent, string title)
    {
        var head = new TextView(this) { TextSize = 15 };
        head.SetTextColor(Color.White);
        head.SetTypeface(null, TypefaceStyle.Bold);
        head.SetPadding(0, Dp(14), 0, Dp(6));
        head.SetTextColor(Ds.Text);
        var content = new LinearLayout(this) { Orientation = Orientation.Vertical }.Gap(this, 8);
        void Show()
        {
            bool open = OpenSections.Contains(title);
            head.Text = (open ? "▾  " : "▸  ") + title;
            content.Visibility = open ? ViewStates.Visible : ViewStates.Gone;
        }
        head.Click += (_, _) =>
        {
            if (!OpenSections.Remove(title)) OpenSections.Add(title);
            GetSharedPreferences("posieren", Android.Content.FileCreationMode.Private)?.Edit()?.PutString("abschnitte", string.Join('|', OpenSections))?.Apply();
            Show();
        };
        Show();
        parent.AddView(head);
        parent.AddView(content);
        return content;
    }

    // ================================================================= Objekt in der Hand

    private static readonly (PropType Type, string Name)[] PropTypeNames =
    {
        (PropType.None, "Keins"), (PropType.Sword, "Schwert"), (PropType.Wand, "Zauberstab"),
        (PropType.Stick, "Stock"), (PropType.Staff, "Langer Stab"), (PropType.Spear, "Speer"),
    };
    private static readonly (HoldMode Mode, string Name)[] HoldNames =
    {
        (HoldMode.Right, "Rechte Hand"), (HoldMode.Left, "Linke Hand"),
        (HoldMode.BothRightTop, "Beide Hände (rechte oben)"), (HoldMode.BothLeftTop, "Beide Hände (linke oben)"),
    };
    private LinearLayout _propBox = null!;
    private PropSettings _prop = new();

    private View BuildProp()
    {
        var holder = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _propBox = Section(holder, "Objekt in der Hand");
        FillProp();
        _view.PropMoved += () => RunOnUiThread(RefreshProp);
        return holder;
    }

    private void FillProp()
    {
        var b = _propBox;
        b.RemoveAllViews();
        b.AddView(MakeSpinner(PropTypeNames.Select(p => p.Name).ToList(), Math.Max(0, Array.FindIndex(PropTypeNames, p => p.Type == _prop.Type)), i =>
        {
            bool was = _prop.Active;
            _prop.Type = PropTypeNames[i].Type;
            if (_prop.Active && !was) _prop.ApplyDefaultPlacement();
            ApplyProp(); FillProp();
        }));
        if (!_prop.Active) { b.AddView(Note("Schwert, Stab, Speer … – die Hände greifen automatisch. Am Objekt ziehen verschiebt es.")); return; }
        b.AddView(MakeSpinner(HoldNames.Select(h => h.Name).ToList(), Math.Max(0, Array.FindIndex(HoldNames, h => h.Mode == _prop.Hold)), i =>
        {
            _prop.Hold = HoldNames[i].Mode; _prop.ApplyDefaultPlacement(); ApplyProp(); FillProp();
        }));
        b.AddView(MakeButton("Standardposition", (_, _) => { _prop.ApplyDefaultPlacement(); ApplyProp(); FillProp(); }));
        void A(string label, double min, double max, Func<double> get, Action<double> set) =>
            Slider(b, label, min, max, get, v => { set(v); ApplyProp(); }, live: true);
        A("Vor/zurück (cm)", -100, 120, () => _prop.Z, v => _prop.Z = v);
        A("Höhe (cm)", -150, 120, () => _prop.Y, v => _prop.Y = v);
        A("Links/rechts (cm)", -120, 120, () => _prop.X, v => _prop.X = v);
        A("Spitze vor/zurück (°)", -180, 180, () => _prop.Pitch, v => _prop.Pitch = v);
        A("Spitze seitlich (°)", -90, 90, () => _prop.Tilt, v => _prop.Tilt = v);
        A("Drehen (°)", -180, 180, () => _prop.Yaw, v => _prop.Yaw = v);
        A("Um eigene Achse (°)", -180, 180, () => _prop.Roll, v => _prop.Roll = v);
        if (_prop.TwoHanded) A("Griffabstand (cm)", 8, 80, () => _prop.GripSpacing, v => _prop.GripSpacing = v);
    }

    private bool _propUndoPushed;

    private void ApplyProp()
    {
        var p = _prop.Clone(); p.Clamp();
        bool push = !_propUndoPushed; _propUndoPushed = true;
        _view.Change(m => { if (push) _view.PushUndo(); m.SetProp(p); m.GroundToFloor(); }, notify: false);
        // erst nach einer Pause wieder einen Rückgängig-Schritt anlegen (ein Regler-Zug = ein Schritt)
        _propBox.RemoveCallbacks(ResetPropUndo); _propBox.PostDelayed(ResetPropUndo, 800);
    }

    private void ResetPropUndo() => _propUndoPushed = false;

    /// <summary>Objektwerte aus der Figur übernehmen (nach Ziehen, Rückgängig, Vorlage).</summary>
    private void RefreshProp()
    {
        _view.QueueEvent(() =>
        {
            var p = _view.Figure?.Prop; if (p == null) return;
            RunOnUiThread(() =>
            {
                bool changedType = p.Type != _prop.Type || p.Hold != _prop.Hold;
                _prop = p;
                if (changedType || _propBox.Visibility == ViewStates.Visible) FillProp();
            });
        });
    }
}
