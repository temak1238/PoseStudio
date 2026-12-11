using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using PoseStudio.Model;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.Mobile;

/// <summary>Erste Ausbaustufe der Tablet-App: Figur ansehen, Kamera per Gesten, Posenvorlagen, Figurenstil und
/// Darstellung (normal, Cel-Shading, 2D, Strichzeichnung). Das Posieren einzelner Gelenke folgt in Stufe 3.</summary>
[Activity(Label = "@string/app_name", MainLauncher = true, ScreenOrientation = Android.Content.PM.ScreenOrientation.Unspecified,
    ConfigurationChanges = Android.Content.PM.ConfigChanges.Orientation | Android.Content.PM.ConfigChanges.ScreenSize | Android.Content.PM.ConfigChanges.ScreenLayout)]
public class MainActivity : Activity
{
    private static readonly (FigureStyle Style, string? Face, string Name)[] Styles =
    {
        (FigureStyle.RealFemale, FaceKinds.Real, "Realistisch w"),
        (FigureStyle.RealMale, FaceKinds.Real, "Realistisch m"),
        (FigureStyle.RealFemale, FaceKinds.Anime, "Realistisch w, Anime-Gesicht"),
        (FigureStyle.SmoothFemale, null, "Glatt w"),
        (FigureStyle.SmoothMale, null, "Glatt m"),
        (FigureStyle.AnimeFemale, null, "Anime w"),
        (FigureStyle.Female, null, "Mensch w"),
        (FigureStyle.Mannequin, null, "Gliederpuppe"),
    };
    private static readonly string[] Looks = { "Normal", "Cel-Shading", "2D flach", "Strichzeichnung" };

    private FigureView _view = null!;
    private TextView _poseName = null!, _info = null!;
    private Button _styleBtn = null!, _lookBtn = null!;
    private IReadOnlyList<PosePreset> _poses = Array.Empty<PosePreset>();
    private int _pose, _style, _look;
    private long _lastInfo;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _poses = Presets.All;
        _pose = Math.Max(0, _poses.ToList().FindIndex(p => p.Name == "Neutral stehen (A-Pose)"));

        var root = new FrameLayout(this);
        _view = new FigureView(this) { CreateFigure = () => BuildFigure(Styles[_style]) };
        root.AddView(_view, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        // Leiste oben
        var bar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        bar.SetBackgroundColor(Color.Argb(0xD8, 0x1E, 0x26, 0x33));
        bar.SetPadding(Dp(8), Dp(6), Dp(8), Dp(6));
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.AddView(MakeButton("◀", (_, _) => StepPose(-1)));
        _poseName = new TextView(this) { Gravity = GravityFlags.Center };
        _poseName.SetTextColor(Color.White); _poseName.TextSize = 16;
        _poseName.SetSingleLine(true); _poseName.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        bar.AddView(_poseName, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        bar.AddView(MakeButton("▶", (_, _) => StepPose(1)));
        _styleBtn = MakeButton("", (_, _) => StepStyle());
        bar.AddView(_styleBtn);
        _lookBtn = MakeButton("", (_, _) => StepLook());
        bar.AddView(_lookBtn);
        bar.AddView(MakeButton("Ansicht", (_, _) => _view.QueueEvent(() => { if (_view.Figure != null) { _view.Camera.Yaw = 0; _view.Camera.Pitch = 5; _view.FitCamera(_view.Figure); } _view.RequestRender(); })));
        root.AddView(bar, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Top));

        // Anzeige unten links: Zeit je Bild und Grafikchip
        _info = new TextView(this) { Text = "Figur wird geladen …" };
        _info.SetTextColor(Color.Argb(0xB0, 0x30, 0x30, 0x30)); _info.TextSize = 12;
        _info.SetPadding(Dp(10), Dp(6), Dp(10), Dp(8));
        root.AddView(_info, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.Left));

        _view.FrameDrawn += (ms, chip) =>
        {
            long now = System.Environment.TickCount64;
            if (now - _lastInfo < 300) return;
            _lastInfo = now;
            RunOnUiThread(() => _info.Text = $"{chip} · {ms:F1} ms je Bild · Version {PackageManager?.GetPackageInfo(PackageName!, 0)?.VersionName}");
        };
        SetContentView(root);
        UpdateLabels();
    }

    private Mannequin BuildFigure((FigureStyle Style, string? Face, string Name) s)
    {
        var m = new Mannequin();
        if (s.Face != null) m.SetFace(s.Face);
        m.SetFigure(s.Style, s.Style != FigureStyle.Mannequin, new Proportions { HeightCm = s.Style.IsFemale() ? 168 : 180 });
        ApplyColors(m, s.Style);
        m.SetPose(_poses[_pose].ToPose());
        m.GroundToFloor();
        return m;
    }

    private static void ApplyColors(Mannequin m, FigureStyle st)
    {
        m.BodyColor = st == FigureStyle.Mannequin ? G.Color.FromRgb(0xD9, 0xB8, 0x8F) : st.IsSmooth() ? G.Color.FromRgb(0xE4, 0xE3, 0xE9) : G.Color.FromRgb(0xE3, 0xBE, 0xA2);
        m.HairColor = G.Color.FromRgb(0x5A, 0x3A, 0x2A);
    }

    private void StepPose(int d)
    {
        _pose = (_pose + d + _poses.Count) % _poses.Count;
        var preset = _poses[_pose];
        _view.Change(m => { m.SetPose(preset.ToPose()); m.GroundToFloor(); });
        UpdateLabels();
    }

    private void StepStyle()
    {
        _style = (_style + 1) % Styles.Length;
        var s = Styles[_style];
        _info.Text = "Figur wird geladen …";
        _view.Change(m =>
        {
            var pose = m.GetPose();
            m.SetFace(s.Face ?? FaceKinds.Real);
            m.SetFigure(s.Style, s.Style != FigureStyle.Mannequin, new Proportions { HeightCm = s.Style.IsFemale() ? 168 : 180 });
            ApplyColors(m, s.Style);
            m.SetPose(pose);
            m.GroundToFloor();
        });
        UpdateLabels();
    }

    private void StepLook()
    {
        _look = (_look + 1) % Looks.Length;
        int look = _look;
        _view.QueueEvent(() =>
        {
            var l = _view.Options.Light;
            l.Toon = look > 0;
            l.ToonStyle = Math.Max(0, look - 1);
            _view.RequestRender();
        });
        UpdateLabels();
    }

    private void UpdateLabels()
    {
        var p = _poses[_pose];
        _poseName.Text = $"{p.Name}  ({_pose + 1}/{_poses.Count})";
        _styleBtn.Text = Styles[_style].Name;
        _lookBtn.Text = Looks[_look];
    }

    private Button MakeButton(string text, EventHandler click)
    {
        var b = new Button(this) { Text = text };
        b.SetAllCaps(false);
        b.TextSize = 15;
        b.SetMinWidth(Dp(56));
        b.Click += click;
        return b;
    }

    private int Dp(int v) => (int)(v * (Resources?.DisplayMetrics?.Density ?? 1));

    protected override void OnPause() { base.OnPause(); _view.OnPause(); }
    protected override void OnResume() { base.OnResume(); _view.OnResume(); }
}
