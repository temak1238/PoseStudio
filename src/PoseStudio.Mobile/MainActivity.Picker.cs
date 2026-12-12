using Android.Views;
using Android.Widget;

namespace PoseStudio.Mobile;

public partial class MainActivity
{
    private readonly Dictionary<string, Button> _pickButtons = new();

    /// <summary>Körperteil-Auswahl als Körperkarte: rechts | Mitte | links (wie von vorne gesehen).</summary>
    private View BuildJointPicker()
    {
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical }.Gap(this, 6);
        box.AddView(Ds.Caption(this, "Körperteil wählen"));
        (string Id, string Name)?[][] rows =
        {
            new (string, string)?[] { null, ("head", "Kopf"), null },
            new (string, string)?[] { ("shoulder_r", "Oberarm"), ("neck", "Hals"), ("shoulder_l", "Oberarm") },
            new (string, string)?[] { ("elbow_r", "Unterarm"), ("chest", "Brust"), ("elbow_l", "Unterarm") },
            new (string, string)?[] { ("wrist_r", "Hand"), ("spine", "Bauch"), ("wrist_l", "Hand") },
            new (string, string)?[] { ("hip_r", "Oberschenkel"), ("pelvis", "Becken"), ("hip_l", "Oberschenkel") },
            new (string, string)?[] { ("knee_r", "Unterschenkel"), null, ("knee_l", "Unterschenkel") },
            new (string, string)?[] { ("ankle_r", "Fuß"), null, ("ankle_l", "Fuß") },
        };
        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal }.Gap(this, 6);
        foreach (var t in new[] { "Rechts", "Mitte", "Links" })
        {
            var tv = new TextView(this) { Text = t, TextSize = 12, Gravity = GravityFlags.Center };
            tv.SetTextColor(Ds.Muted);
            head.AddView(tv, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        }
        box.AddView(head);
        foreach (var r in rows)
        {
            var line = new LinearLayout(this) { Orientation = Orientation.Horizontal }.Gap(this, 6);
            foreach (var cell in r)
            {
                var lp = new LinearLayout.LayoutParams(0, Dp(40), 1);
                if (cell is not { } c) { line.AddView(new View(this), lp); continue; }
                var b = MakeButton(c.Name, (_, _) => _view.SelectJoint(c.Id));
                b.TextSize = 13; b.SetSingleLine(true); b.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
                b.SetPadding(Dp(4), 0, Dp(4), 0); b.SetMinHeight(0); b.SetMinimumHeight(0);
                _pickButtons[c.Id] = b;
                line.AddView(b, lp);
            }
            box.AddView(line);
        }
        MarkPicker(null);
        return box;
    }

    private void MarkPicker(string? id)
    {
        foreach (var (k, b) in _pickButtons)
            b.Background = Ds.Round(this, k == id ? Ds.AccentSoft : Ds.Field, 10, k == id ? Ds.Accent : null);
    }
}
