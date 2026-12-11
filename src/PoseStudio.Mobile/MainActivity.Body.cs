using Android.Graphics;
using Android.Views;
using Android.Widget;
using PoseStudio.Model;
using G = PoseStudio.Geometry;

namespace PoseStudio.Mobile;

/// <summary>Körper (Farbe, Größe, Proportionen, Körperform) im Reiter Figur und Hände im Reiter Pose.</summary>
public partial class MainActivity
{
    private Proportions _props = new() { HeightCm = 168 };
    private string? _bodyColor;          // null = Standardfarbe des Stils
    private LinearLayout _handBox = null!;
    private int _handSide = -1;          // -1 rechts, 1 links (wie im Kern)
    private readonly Dictionary<string, (SeekBar Bar, TextView Label)> _fingerBars = new();

    private static readonly string[] BodyPresets = { "#E3BEA2", "#F8E2D4", "#C68E6A", "#8D5A3B", "#5A3A28", "#D9B88F", "#E4E3E9", "#BDBDBD", "#7A7A7A", "#5C8DD6" };

    private G.Color BodyColorFor(FigureStyle st) =>
        _bodyColor != null ? G.Color.Parse(_bodyColor, G.Colors.Gray)
        : st == FigureStyle.Mannequin ? G.Color.FromRgb(0xD9, 0xB8, 0x8F) : st.IsSmooth() ? G.Color.FromRgb(0xE4, 0xE3, 0xE9)
        : st.IsAnime() ? G.Color.FromRgb(0xF8, 0xE2, 0xD4) : G.Color.FromRgb(0xE3, 0xBE, 0xA2);

    // ================================================================= Körper (Reiter Figur, oben)

    private void FillBody(LinearLayout b)
    {
        b.AddView(Label("KÖRPER"));
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        foreach (var hex in BodyPresets)
        {
            var sw = new View(this);
            sw.SetBackgroundColor(Color.ParseColor(hex));
            sw.Click += (_, _) => { _bodyColor = hex; var c = BodyColorFor(CurrentStyle); _view.Change(m => m.BodyColor = c); SaveState(); };
            row.AddView(sw, new LinearLayout.LayoutParams(Dp(22), Dp(22)) { RightMargin = Dp(3) });
        }
        b.AddView(row);
        b.AddView(MakeButton("Standardfarbe", (_, _) => { _bodyColor = null; var c = BodyColorFor(CurrentStyle); _view.Change(m => m.BodyColor = c); SaveState(); }));
        void P(string label, double min, double max, Func<Proportions, double> get, Action<Proportions, double> set) =>
            Slider(b, label, min, max, () => get(_props), v => { set(_props, v); RebuildFigure(); });
        P("Körpergröße (cm)", 50, 230, p => p.HeightCm, (p, v) => p.HeightCm = v);
        P("Armlänge (%)", 70, 130, p => p.Arm, (p, v) => p.Arm = v);
        P("Beinlänge (%)", 70, 130, p => p.Leg, (p, v) => p.Leg = v);
        P("Oberkörper (%)", 75, 125, p => p.Torso, (p, v) => p.Torso = v);
        P("Schulterbreite (%)", 75, 130, p => p.Shoulder, (p, v) => p.Shoulder = v);
        P("Kopfgröße (%)", 75, 140, p => p.Head, (p, v) => p.Head = v);
        P("Körperbau (%)", 70, 150, p => p.Build, (p, v) => p.Build = v);
        if (CurrentStyle.IsReal())
        {
            b.AddView(Note("Körperform (realistische Figur):"));
            P("Brust (%)", 30, 220, p => p.Bust, (p, v) => p.Bust = v);
            P("Taille (%)", 70, 140, p => p.Waist, (p, v) => p.Waist = v);
            P("Hüfte (%)", 75, 150, p => p.Hips, (p, v) => p.Hips = v);
            P("Gesäß (%)", 60, 170, p => p.Glutes, (p, v) => p.Glutes = v);
            P("Bauch (%)", 70, 180, p => p.Belly, (p, v) => p.Belly = v);
            P("Oberschenkel (%)", 70, 160, p => p.Thighs, (p, v) => p.Thighs = v);
            P("Waden (%)", 70, 160, p => p.Calves, (p, v) => p.Calves = v);
            P("Oberarme (%)", 70, 170, p => p.UpperArms, (p, v) => p.UpperArms = v);
            P("Halslänge (%)", 60, 150, p => p.Neck, (p, v) => p.Neck = v);
            P("Handgröße (%)", 75, 130, p => p.Hands, (p, v) => p.Hands = v);
        }
        b.AddView(MakeButton("Körper zurücksetzen", (_, _) =>
        {
            _props = new Proportions { HeightCm = CurrentStyle.IsFemale() ? 168 : 180 };
            RebuildFigure(); ShowTab(1);
        }));
        b.AddView(Label("KLEIDUNG"));
    }

    /// <summary>Figur mit aktuellem Stil und Körper neu aufbauen (Pose, Kleidung, Haare und Auswahl bleiben).</summary>
    private void RebuildFigure()
    {
        var s = Styles[_style];
        var props = _props.Clone();
        _view.Change(m =>
        {
            _view.CancelGesture();
            var pose = m.GetPose();
            var sel = m.Selected?.Id;
            m.SetFace(s.Face ?? FaceKinds.Real);
            m.SetFigure(s.Style, s.Style != FigureStyle.Mannequin, props);
            ApplyColors(m, s.Style);
            ApplyLook(m);
            m.SetPose(pose);
            m.Select(sel != null && m.Joints.Any(j => j.Id == sel) ? m[sel] : null);
            m.GroundToFloor();
        });
        SaveState();
    }

    // ================================================================= Hände (Reiter Pose)

    private View BuildHands()
    {
        _handBox = new LinearLayout(this) { Orientation = Orientation.Vertical };
        FillHands();
        return _handBox;
    }

    private void FillHands()
    {
        var b = _handBox;
        b.RemoveAllViews();
        _fingerBars.Clear();
        b.AddView(Label("HÄNDE"));
        var sides = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        var right = MakeButton("Rechte Hand", (_, _) => { _handSide = -1; FillHands(); });
        var left = MakeButton("Linke Hand", (_, _) => { _handSide = 1; FillHands(); });
        right.Background?.SetTint(_handSide < 0 ? Color.Rgb(0x2B, 0x7B, 0xD6) : Color.Rgb(0x50, 0x55, 0x5E));
        left.Background?.SetTint(_handSide > 0 ? Color.Rgb(0x2B, 0x7B, 0xD6) : Color.Rgb(0x50, 0x55, 0x5E));
        sides.AddView(right, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        sides.AddView(left, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        b.AddView(sides);
        var gestures = HandGesture.All.ToList();
        var names = new List<string> { "Handhaltung wählen …" };
        names.AddRange(gestures.Select(g => g.Name));
        Spinner? spin = null;
        spin = MakeSpinner(names, 0, i =>
        {
            if (i <= 0) return;
            var g = gestures[i - 1]; int s = _handSide;
            _view.Change(m => { _view.PushUndo(); m.ApplyGesture(s, g); m.Update(); });
            spin!.SetSelection(0, false);
            RefreshFingers();
        });
        b.AddView(spin);
        int side = _handSide;
        for (int f = 0; f < 5; f++)
        {
            int fi = f;
            Finger($"curl{f}", new[] { "Daumen", "Zeigefinger", "Mittelfinger", "Ringfinger", "Kleiner Finger" }[f] + " beugen", -20, 100,
                (m, v) => m.SetFingerCurl(side, fi, v));
            if (f == 0) Finger("thumb", "Daumen abspreizen", -40, 100, (m, v) => m.SetThumbSpread(side, v));
        }
        Finger("spread", "Finger spreizen", -60, 100, (m, v) => m.SetFingerSpread(side, v));
        RefreshFingers();
    }

    private void Finger(string key, string label, double min, double max, Action<Mannequin, double> set)
    {
        var t = Label($"{label}: –");
        _handBox.AddView(t);
        var sb = new SeekBar(this) { Max = (int)(max - min) };
        sb.StartTrackingTouch += (_, _) => _view.QueueEvent(_view.PushUndo);
        sb.ProgressChanged += (_, e) =>
        {
            if (!e.FromUser) return;
            double v = min + e.Progress;
            t.Text = $"{label}: {v:0}";
            _view.Change(m => { set(m, v); m.Update(); }, notify: false);
        };
        _handBox.AddView(sb);
        _fingerBars[key] = (sb, t);
        t.Tag = label; sb.Tag = min.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Finger-Regler auf die Werte der Figur setzen (gelesen im GL-Thread).</summary>
    private void RefreshFingers()
    {
        int s = _handSide;
        _view.QueueEvent(() =>
        {
            var m = _view.Figure; if (m == null) return;
            var vals = new Dictionary<string, double>();
            for (int f = 0; f < 5; f++) vals[$"curl{f}"] = m.GetFingerCurl(s, f);
            vals["thumb"] = m.GetThumbSpread(s);
            vals["spread"] = m.GetFingerSpread(s);
            RunOnUiThread(() =>
            {
                foreach (var (k, v) in vals)
                    if (_fingerBars.TryGetValue(k, out var fb))
                    {
                        double min = double.Parse(fb.Bar.Tag!.ToString()!, System.Globalization.CultureInfo.InvariantCulture);
                        fb.Bar.Progress = (int)Math.Round(v - min);
                        fb.Label.Text = $"{fb.Label.Tag}: {v:0}";
                    }
            });
        });
    }
}
