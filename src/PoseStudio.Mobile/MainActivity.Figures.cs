using Android.Graphics;
using Android.Views;
using Android.Widget;
using PoseStudio.Model;
using G = PoseStudio.Geometry;

namespace PoseStudio.Mobile;

/// <summary>Einstellungen einer Figur (Stil, Körper, Kleidung, Haare) – je Figur der Szene.</summary>
public sealed class FigureSpec
{
    public int Style { get; set; }
    public Proportions Body { get; set; } = new() { HeightCm = 168 };
    public string? BodyColor { get; set; }
    public ClothingSettings Clothes { get; set; } = new();
    public HairSettings Hair { get; set; } = new();
    public string HairColor { get; set; } = "#5A3A2A";
    /// <summary>Augenfarbe; null = Standard (Braun).</summary>
    public string? EyeColor { get; set; }
    /// <summary>Pose (nur im gespeicherten Zustand).</summary>
    public PoseData? Pose { get; set; }

    public FigureSpec Clone() => new()
    {
        Style = Style, Body = Body.Clone(), BodyColor = BodyColor, Clothes = Clothes.Clone(), Hair = Hair.Clone(), HairColor = HairColor, EyeColor = EyeColor, Pose = Pose,
    };
}

/// <summary>Mehrere Figuren: Liste der Einstellungen, aktive Figur, Abschnitt „Figuren in der Szene“.
/// Die Felder _style, _props, _bodyColor, _clothes, _hair, _hairColor gehören immer der aktiven Figur.</summary>
public partial class MainActivity
{
    private List<FigureSpec> _specs = new();
    private int _active;
    private List<PoseData>? _lastPoses;

    private FigureSpec CaptureSpec() => new()
    {
        Style = _style, Body = _props.Clone(), BodyColor = _bodyColor, Clothes = _clothes.Clone(), Hair = _hair.Clone(), HairColor = _hairColor, EyeColor = _eyeColor,
    };

    private void LoadSpec(FigureSpec s)
    {
        _style = Math.Clamp(s.Style, 0, Styles.Length - 1);
        _props = s.Body.Clone(); _bodyColor = s.BodyColor; _clothes = s.Clothes.Clone(); _hair = s.Hair.Clone(); _hairColor = s.HairColor; _eyeColor = s.EyeColor;
    }

    private static G.Color BodyColorFor(FigureStyle st, string? custom, string? face) =>
        custom != null ? G.Color.Parse(custom, G.Colors.Gray)
        : st == FigureStyle.Mannequin ? G.Color.FromRgb(0xD9, 0xB8, 0x8F) : st.IsAnime() && face == FaceKinds.None ? G.Color.FromRgb(0xE4, 0xE3, 0xE9)
        : st.IsAnime() ? G.Color.FromRgb(0xF2, 0xD4, 0xC2) : G.Color.FromRgb(0xE3, 0xBE, 0xA2);

    /// <summary>Figur aus Einstellungen bauen (läuft im GL-Thread, liest nur die übergebenen Werte).</summary>
    private static Mannequin BuildFrom(FigureSpec sp, PoseData pose)
    {
        var s = Styles[Math.Clamp(sp.Style, 0, Styles.Length - 1)];
        var m = new Mannequin();
        if (s.Face != null) m.SetFace(s.Face);
        m.SetFigure(s.Style, true, sp.Body.Clone());
        m.BodyColor = BodyColorFor(s.Style, sp.BodyColor, s.Face);
        m.SetClothing(sp.Clothes.Clone());
        m.SetHair(sp.Hair.Clone());
        m.SetEyeColor(sp.EyeColor);
        m.HairColor = G.Color.Parse(sp.HairColor, G.Color.FromRgb(0x5A, 0x3A, 0x2A));
        m.SetPose(pose);
        m.GroundToFloor();
        return m;
    }

    /// <summary>Andere Figur wurde aktiv (Antippen in der Ansicht, Liste, Hinzufügen/Entfernen) – Bedienelemente umstellen.</summary>
    private void OnActiveChanged(int index)
    {
        RunOnUiThread(() =>
        {
            if (_active >= 0 && _active < _specs.Count) _specs[_active] = CaptureSpec();
            _active = Math.Clamp(index, 0, Math.Max(0, _specs.Count - 1));
            if (_active < _specs.Count) LoadSpec(_specs[_active]);
            UpdateLabels();
            ShowTab(_tab);
            RefreshFingers(); RefreshProp();
            SaveState();
        });
    }

    /// <summary>Abschnitt „Figuren in der Szene“ (oben im Reiter Figur).</summary>
    private void FillFigureList(LinearLayout parent)
    {
        var b = Section(parent, "Figuren in der Szene");
        if (_active >= 0 && _active < _specs.Count) _specs[_active] = CaptureSpec();
        for (int i = 0; i < _specs.Count; i++)
        {
            int idx = i;
            var btn = MakeButton($"Figur {i + 1} – {Styles[Math.Clamp(_specs[i].Style, 0, Styles.Length - 1)].Name}", (_, _) => _view.QueueEvent(() => _view.SetActive(idx)));
            btn.Background?.SetTint(i == _active ? Ds.AccentSoft : Ds.Field);
            b.AddView(btn);
        }
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal }.Gap(this, 8);
        row.AddView(MakeButton("+ Neu", (_, _) =>
        {
            var sp = CaptureSpec();
            sp.Clothes = new ClothingSettings(); sp.Hair = new HairSettings();   // neue Figur: gleicher Stil, ohne Kleidung, Standardfrisur
            AddFigure(sp, Presets.All.First(p => p.Name == "Neutral stehen (A-Pose)").ToPose());
        }), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        row.AddView(MakeButton("Duplizieren", (_, _) =>
        {
            var sp = CaptureSpec();
            _view.QueueEvent(() => { var pose = _view.Figure?.GetPose() ?? new PoseData(); RunOnUiThread(() => AddFigure(sp, pose)); });
        }), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        var del = MakeButton("Entfernen", (_, _) =>
        {
            if (_specs.Count <= 1) return;
            _specs.RemoveAt(_active);
            _active = -1;            // nicht in die entfernte Figur zurückschreiben
            _view.RemoveActive();
        });
        del.Enabled = _specs.Count > 1;
        row.AddView(del, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        for (int i = 0; i < row.ChildCount; i++) if (row.GetChildAt(i) is Button rb) { rb.TextSize = 14; rb.SetSingleLine(true); rb.SetPadding(Dp(6), 0, Dp(6), 0); }
        b.AddView(row);
        b.AddView(Note("Andere Figur antippen = auswählen. Am Becken ziehen verschiebt die Figur."));
    }

    private void AddFigure(FigureSpec sp, PoseData pose)
    {
        if (_active >= 0 && _active < _specs.Count) _specs[_active] = CaptureSpec();
        var copy = sp.Clone(); copy.Pose = null;
        _specs.Add(copy);
        _view.AddFigure(() => BuildFrom(copy, pose));   // meldet ActiveChanged mit dem neuen Index
    }
}
