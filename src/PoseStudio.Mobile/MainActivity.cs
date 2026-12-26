using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using PoseStudio.Model;
using PoseStudio.Rendering;
using PoseStudio.Render;
using PoseStudio.Swarm;
using G = PoseStudio.Geometry;

namespace PoseStudio.Mobile;

/// <summary>Pose Studio Posieren: Figur posieren (antippen, ziehen, Regler), Vorlagen, Figurenstil, Darstellung und
/// Format; „Speichern“ legt eine Tablet-Vorlage für die Swarm-App ab.</summary>
[Activity(Label = "@string/app_name", MainLauncher = true, ScreenOrientation = Android.Content.PM.ScreenOrientation.Unspecified,
    ConfigurationChanges = Android.Content.PM.ConfigChanges.Orientation | Android.Content.PM.ConfigChanges.ScreenSize | Android.Content.PM.ConfigChanges.ScreenLayout)]
public partial class MainActivity : Activity
{
    private const int PickFolder = 41;

    private static readonly (FigureStyle Style, string? Face, string Name)[] Styles =
    {
        (FigureStyle.RealFemale, FaceKinds.Real, "Realistisch w"),
        (FigureStyle.RealMale, FaceKinds.Real, "Realistisch m"),
        (FigureStyle.RealFemale, FaceKinds.Anime, "Realistisch w, Anime-Gesicht"),
        // gespeichert wird der Listenplatz: Neues nur hinten anhängen
        (FigureStyle.AnimeFemale, FaceKinds.None, "Anime w, ohne Gesicht"),
        (FigureStyle.AnimeMale, FaceKinds.None, "Anime m, ohne Gesicht"),
        (FigureStyle.AnimeFemale, FaceKinds.Anime, "Anime w"),
        (FigureStyle.Female, null, "Mensch w"),
        (FigureStyle.Mannequin, null, "Gliederpuppe"),
        (FigureStyle.AnimeMale, FaceKinds.Anime, "Anime m"),
        (FigureStyle.Male, null, "Mensch m"),
    };
    private static readonly string[] Looks = { "Normal", "Cel-Shading", "2D flach", "Strichzeichnung" };
    private static readonly (string Name, double Aspect)[] Formats =
    {
        ("2:3 hoch", 2.0 / 3), ("3:4 hoch", 3.0 / 4), ("9:16 hoch", 9.0 / 16), ("1:1", 1), ("4:3 quer", 4.0 / 3), ("3:2 quer", 3.0 / 2), ("16:9 quer", 16.0 / 9),
    };

    private FigureView _view = null!;
    private AspectFrame _frame = null!;
    private TextView _poseName = null!, _info = null!, _jointTitle = null!;
    private View _undoBtn = null!, _redoBtn = null!;
    private TextView _poseCat = null!;
    private LinearLayout _namesBox = null!;
    private Button[] _lookItems = Array.Empty<Button>();
    private LinearLayout _axesBox = null!, _jointButtons = null!;
    private IReadOnlyList<PosePreset> _poses = Array.Empty<PosePreset>();
    private int _pose, _style, _look, _format;
    private long _lastInfo;
    private string _status = "Figur wird geladen …";
    private JointUi? _joint;
    private bool _updatingSliders;
    private bool _saveAfterPick;
    private bool _collisionStart = true;

    protected override void AttachBaseContext(Context? @base) => base.AttachBaseContext(UiScale.Wrap(@base));

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        // Absturz merken und beim nächsten Start zeigen (Ursache für die Fehlersuche)
        Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => SaveCrash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) SaveCrash(ex); };
        _poses = Presets.All;
        _pose = Math.Max(0, _poses.ToList().FindIndex(p => p.Name == "Neutral stehen (A-Pose)"));
        var saved = LoadState();
        if (saved != null)
        {
            _style = Math.Clamp(saved.Style, 0, Styles.Length - 1);
            _look = Math.Clamp(saved.Look, 0, Looks.Length - 1);
            _format = Math.Clamp(saved.Format, 0, Formats.Length - 1);
            _pose = Math.Clamp(saved.Preset, 0, _poses.Count - 1);
            _savedPose = saved.Pose;
            if (saved.Clothes != null) _clothes = saved.Clothes;
            if (saved.Hair != null) _hair = saved.Hair;
            if (saved.HairColor != null) _hairColor = saved.HairColor;
            _eyeColor = saved.EyeColor;
            if (saved.Light != null) _light = saved.Light;
            if (saved.Background != null) _bgColor = saved.Background;
            _floor = saved.Floor; _shadow = saved.Shadow;
            if (saved.Set != null) _set = saved.Set;
            _bgImageUri = saved.BackgroundImage; _bgStretch = saved.Stretch;
            if (saved.Body != null) _props = saved.Body;
            _bodyColor = saved.BodyColor;
        }
        if (saved?.Figures is { Count: > 0 } figs)
        {
            _specs = figs;
            _active = Math.Clamp(saved.ActiveFigure, 0, figs.Count - 1);
            LoadSpec(_specs[_active]);
        }
        else _specs = new List<FigureSpec> { CaptureSpecWithPose(_savedPose) };

        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(Ds.Bg);

        // ---- Kopfleiste (Design: Vorlagen-Chip, Rückgängig, Darstellung, Kollision, Speichern, Menü)
        var bar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.SetPadding(Dp(14), Dp(10), Dp(14), Dp(10));
        var chip = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        chip.SetGravity(GravityFlags.CenterVertical);
        chip.Background = Ds.Round(this, Ds.Field, 12);
        Button Arrow(string t, int d)
        {
            var btn = new Button(this) { Text = t, ContentDescription = d < 0 ? "Vorherige Vorlage" : "Nächste Vorlage" }.Secondary(this);
            btn.Background = null; btn.TextSize = 20;
            btn.Click += (_, _) => StepPose(d);
            return btn;
        }
        chip.AddView(Arrow("‹", -1));
        var names = _namesBox = new LinearLayout(this) { Orientation = Orientation.Vertical, Clickable = true };
        names.SetGravity(GravityFlags.CenterVertical);
        _poseCat = new TextView(this) { TextSize = 11 }; _poseCat.SetTextColor(Ds.Muted); _poseCat.SetSingleLine(true);
        _poseName = new TextView(this) { TextSize = 15 };
        _poseName.SetTextColor(Ds.Text); _poseName.SetTypeface(null, TypefaceStyle.Bold);
        _poseName.SetSingleLine(true); _poseName.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        names.AddView(_poseCat); names.AddView(_poseName);
        names.Click += (_, _) => ChooseTemplate();   // Name antippen = Vorlage aus der Liste wählen
        chip.AddView(names, new LinearLayout.LayoutParams(Dp(210), ViewGroup.LayoutParams.WrapContent));
        chip.AddView(Arrow("›", 1));
        bar.AddView(chip, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(48)));
        _undoBtn = Ds.IconButton(this, Resource.Drawable.ic_undo, "Rückgängig", () => _view.Undo()); _undoBtn.Enabled = false; bar.AddView(_undoBtn);
        _redoBtn = Ds.IconButton(this, Resource.Drawable.ic_redo, "Wiederholen", () => _view.Redo()); _redoBtn.Enabled = false; bar.AddView(_redoBtn);
        var spacerL = new View(this); bar.AddView(spacerL, new LinearLayout.LayoutParams(0, 1, 1));
        (var looks, _lookItems) = Ds.Segments(this, new[] { "Normal", "Cel", "2D", "Strich" }, SetLook);
        _looksGroup = looks;
        bar.AddView(looks, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = Dp(12), RightMargin = Dp(12) });
        var spacerR = new View(this); bar.AddView(spacerR, new LinearLayout.LayoutParams(0, 1, 1));
        var prefs = GetSharedPreferences("posieren", Android.Content.FileCreationMode.Private);
        bool collision = _collisionStart = prefs?.GetBoolean("kollision", true) ?? true;
        var colBtn = new Button(this) { Text = "Kollision" }.Secondary(this);
        void PaintCollision()
        {
            var dot = new Android.Graphics.Drawables.GradientDrawable(); dot.SetShape(Android.Graphics.Drawables.ShapeType.Oval);
            dot.SetColor(collision ? Ds.Ok : Color.ParseColor("#5A6170")); dot.SetSize(Dp(8), Dp(8));
            colBtn.SetCompoundDrawablesWithIntrinsicBounds(dot, null, null, null); colBtn.CompoundDrawablePadding = Dp(8);
            colBtn.ContentDescription = collision ? "Kollision an" : "Kollision aus";
        }
        PaintCollision();
        colBtn.Click += (_, _) =>
        {
            collision = !collision;
            _view.Collision = collision;
            PaintCollision();
            Toast.MakeText(this, collision ? "Kollision an" : "Kollision aus", ToastLength.Short)?.Show();
            prefs?.Edit()?.PutBoolean("kollision", collision)?.Apply();
        };
        bar.AddView(colBtn, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(48)) { RightMargin = Dp(6) });
        var save = new Button(this) { Text = "Speichern" }.Primary(this);
        save.Click += (_, _) => Save();
        bar.AddView(save, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(48)));
        var more = Ds.IconButton(this, Resource.Drawable.ic_more, "Mehr", () => { });
        more.Click += (_, _) => ShowMoreMenu(more);
        bar.AddView(more);
        var scroll = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false, FillViewport = true };
        scroll.SetBackgroundColor(Ds.Bar);
        scroll.AddView(bar, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        root.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        var line = new View(this); line.SetBackgroundColor(Color.ParseColor("#242833"));
        root.AddView(line, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(1)));

        // ---- Mitte: Ansicht im Exportformat + Seitenleiste
        var middle = _middle = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _frame = new AspectFrame(this); _frame.SetPadding(Dp(14), Dp(70), Dp(14), Dp(70));
        var startSpecs = _specs.Select(sp => sp.Clone()).ToList();
        var startPose = _poses[_pose].ToPose();
        _view = new FigureView(this)
        {
            CreateFigures = () => startSpecs.Select(sp => BuildFrom(sp, sp.Pose ?? startPose)).ToList(),
            StartActive = _active, StartCamera = saved?.Camera,
        };
        _view.PropMoved += () => RunOnUiThread(RefreshProp);
        _view.StateChanged += (poses, active, cam) => RunOnUiThread(() => { _lastPoses = poses; _lastCam = cam; SaveState(); RefreshFingers(); RefreshProp(); });
        _view.ActiveChanged += OnActiveChanged;
        ApplyScene();
        if (_bgImageUri != null) LoadBackgroundImage();
        _view.Collision = _collisionStart;
        _frame.AddView(_view);
        var viewColumn = _viewColumn = new FrameLayout(this);
        viewColumn.SetBackgroundColor(Ds.Viewport);
        viewColumn.AddView(_frame, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        BuildViewOverlays(viewColumn);
        middle.AddView(viewColumn);
        middle.AddView(BuildRail());
        middle.AddView(BuildPanel());
        ApplyOrientation();
        root.AddView(middle, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));

        _view.FrameDrawn += (ms, chip) =>
        {
            long now = System.Environment.TickCount64;
            if (now - _lastInfo < 400) return;
            _lastInfo = now;
            double step = _view.LastStepMs;
            RunOnUiThread(() => _info.Text = $"{_status}   ·   {chip}, {Runtime}, Bild {ms:F1} ms" + (step > 0 ? $", Schritt {step:F0} ms" : ""));
        };
        _view.FigureReady += () => { _status = "Körperteil antippen oder ziehen"; _view.NotifySelection(); };
        _view.SelectionChanged += j => RunOnUiThread(() => ShowJoint(j));
        _view.UndoChanged += (u, r) => RunOnUiThread(() => { _undoBtn.Enabled = u; _redoBtn.Enabled = r; });
        _view.Error += ex => { SaveCrash(ex, crash: false); RunOnUiThread(() => Toast.MakeText(this, "Fehler abgefangen: " + ex.Message, ToastLength.Long)?.Show()); };
        SetContentView(root);
        _frame.Aspect = Formats[_format].Aspect;
        UpdateLabels();
        ShowLastCrash();
        LoadUserTemplates();
    }

    private void SaveCrash(Exception ex, bool crash = true)
    {
        try
        {
            var text = $"{DateTime.Now:dd.MM. HH:mm:ss} {(crash ? "Absturz" : "abgefangen")} (Version {PackageManager?.GetPackageInfo(PackageName!, 0)?.VersionName}):\n{ex}";
            GetSharedPreferences("posieren", Android.Content.FileCreationMode.Private)?.Edit()?.PutString("letzter_fehler", text)?.Commit();
        }
        catch { }
    }

    private void ShowLastCrash()
    {
        var prefs = GetSharedPreferences("posieren", Android.Content.FileCreationMode.Private);
        var text = prefs?.GetString("letzter_fehler", null);
        if (string.IsNullOrEmpty(text)) return;
        prefs!.Edit()?.Remove("letzter_fehler")?.Apply();
        var tv = new TextView(this) { Text = text, TextSize = 11 };
        tv.SetTextIsSelectable(true);
        tv.SetPadding(Dp(16), Dp(8), Dp(16), Dp(8));
        var sv = new ScrollView(this); sv.AddView(tv);
        new AlertDialog.Builder(this)
            .SetTitle("Letzter Fehler")!
            .SetView(sv)!
            .SetPositiveButton("Kopieren", (_, _) =>
            {
                var cm = (Android.Content.ClipboardManager?)GetSystemService(ClipboardService);
                if (cm != null) cm.PrimaryClip = Android.Content.ClipData.NewPlainText("Pose Studio Fehler", text);
            })!
            .SetNegativeButton("Schließen", (_, _) => { })!
            .Show();
    }

    // ================================================================= Seitenleiste

    private LinearLayout _middle = null!, _panelInner = null!, _jointSection = null!, _poseSection = null!;
    private FrameLayout _viewColumn = null!;
    private View _panelScroll = null!, _help = null!;
    private ScrollView? _contentScroll;

    /// <summary>Querformat: Leiste rechts (untereinander). Hochformat: Leiste unten, Gelenk-Regler links, Pose-Knöpfe rechts.</summary>
    private void ApplyOrientation()
    {
        var dm = Resources!.DisplayMetrics!;
        bool portrait = dm.HeightPixels > dm.WidthPixels;
        _middle.Orientation = portrait ? Orientation.Vertical : Orientation.Horizontal;
        _viewColumn.LayoutParameters = portrait
            ? new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1)
            : new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1);
        bool collapsed = !portrait && _panelCollapsed;
        _panelScroll.Visibility = collapsed ? ViewStates.Gone : ViewStates.Visible;
        _rail.Visibility = collapsed ? ViewStates.Visible : ViewStates.Gone;
        _handle.Visibility = portrait ? ViewStates.Gone : ViewStates.Visible;
        _rail.LayoutParameters = new LinearLayout.LayoutParams(Dp(72), ViewGroup.LayoutParams.MatchParent);
        _panelScroll.LayoutParameters = portrait
            ? new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(dm.HeightPixels * 0.42))
            : new LinearLayout.LayoutParams(Dp(360), ViewGroup.LayoutParams.MatchParent);
        _panelScroll.Background = portrait
            ? Ds.Round(this, Ds.Surface, 0, null, new float[] { 20, 20, 20, 20, 0, 0, 0, 0 })
            : new Android.Graphics.Drawables.ColorDrawable(Ds.Surface);
        _panelInner.Orientation = portrait ? Orientation.Horizontal : Orientation.Vertical;
        _jointSection.LayoutParameters = portrait
            ? new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1.7f)
            : new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        var poseLp = portrait
            ? new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f) { LeftMargin = Dp(14) }
            : new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(10) };
        _poseSection.LayoutParameters = poseLp;
        _poseSection.Orientation = Orientation.Vertical;
        _help.Visibility = portrait ? ViewStates.Gone : ViewStates.Visible;
        // Hochformat: Darstellung als Chip in der Ansicht, damit die Kopfleiste ohne Scrollen passt
        _looksGroup.Visibility = portrait ? ViewStates.Gone : ViewStates.Visible;
        if (_lookChip != null) _lookChip.Visibility = portrait ? ViewStates.Visible : ViewStates.Gone;
        _namesBox.LayoutParameters = new LinearLayout.LayoutParams(Dp(portrait ? 150 : 210), ViewGroup.LayoutParams.WrapContent);
    }

    public override void OnConfigurationChanged(Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        ApplyOrientation();
    }

    private View BuildPanel()
    {
        var panel = _panelInner = new LinearLayout(this) { Orientation = Orientation.Vertical };
        panel.SetBackgroundColor(Color.Transparent);
        panel.SetPadding(Dp(16), Dp(8), Dp(16), Dp(16));

        var joint = _jointSection = new LinearLayout(this) { Orientation = Orientation.Vertical }.Gap(this, 6);
        _jointTitle = new TextView(this);
        _jointTitle.SetTextColor(Ds.Text); _jointTitle.TextSize = 20; _jointTitle.SetTypeface(null, TypefaceStyle.Bold);
        joint.AddView(_jointTitle);
        _axesBox = new LinearLayout(this) { Orientation = Orientation.Vertical };
        joint.AddView(_axesBox);
        _jointButtons = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _jointButtons.AddView(MakeButton("Zurücksetzen", (_, _) =>
        {
            var id = _joint?.Id; if (id == null) return;
            _view.Change(m => { _view.PushUndo(); m.ResetJoint(m[id]); m.GroundToFloor(); });
        }));
        joint.AddView(_jointButtons);
        // Handhaltung + Finger erscheinen unter den Reglern, sobald eine Hand gewählt ist
        _handBox = new LinearLayout(this) { Orientation = Orientation.Vertical, Visibility = ViewStates.Gone }.Gap(this, 6);
        _handBox.SetPadding(0, Dp(8), 0, 0);
        joint.AddView(_handBox);
        panel.AddView(joint);

        var pose = _poseSection = new LinearLayout(this) { Orientation = Orientation.Vertical }.Gap(this, 8);
        pose.AddView(BuildJointPicker());
        pose.AddView(Ds.Caption(this, "Ganze Pose"));
        LinearLayout Pair(View a, View b)
        {
            var r = new LinearLayout(this) { Orientation = Orientation.Horizontal }.Gap(this, 8);
            foreach (var v in new[] { a, b }) if (v is Button bt) { bt.SetSingleLine(true); bt.Ellipsize = Android.Text.TextUtils.TruncateAt.End; bt.TextSize = 14; bt.SetPadding(Dp(6), 0, Dp(6), 0); }
            r.AddView(a, new LinearLayout.LayoutParams(0, Dp(48), 1));
            r.AddView(b, new LinearLayout.LayoutParams(0, Dp(48), 1));
            return r;
        }
        // Standort der Figur bleibt (wichtig bei mehreren Figuren)
        pose.AddView(Pair(
            MakeButton("Spiegeln", (_, _) => _view.Change(m => { _view.PushUndo(); var r = m.RootPosition; m.Mirror(); m.RootPosition = r; m.Update(); m.GroundToFloor(); })),
            MakeButton("Grundstellung", (_, _) => _view.Change(m => { _view.PushUndo(); var r = m.RootPosition; m.ResetAll(); m.RootPosition = r; m.Update(); m.GroundToFloor(); }))));
        pose.AddView(Pair(MakeButton("Vorlage wählen …", (_, _) => ChooseTemplate()), MakeButton("Als Vorlage …", (_, _) => SaveUserTemplate())));
        pose.AddView(Pair(MakeButton("Aus Foto …", (_, _) => ChoosePhoto()), BuildModelButton()));
        var help = new TextView(this)
        {
            Text = "Antippen: Körperteil wählen\nAm Körper ziehen: bewegen (Hand/Fuß folgen dem Finger, Becken verschiebt die Figur)\n" +
                   "Ins Leere ziehen: Kamera drehen\nZwei Finger: zoomen und verschieben"
        };
        help.SetTextColor(Color.Argb(0x90, 0xFF, 0xFF, 0xFF)); help.TextSize = 12;
        help.SetPadding(0, Dp(12), 0, 0);
        _help = help;
        pose.AddView(help);
        panel.AddView(pose);

        var outer = new LinearLayout(this) { Orientation = Orientation.Vertical };
        outer.SetBackgroundColor(Color.Transparent);
        outer.AddView(panel);
        _clothBox = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _clothBox.SetPadding(Dp(16), 0, Dp(16), Dp(16)); _clothBox.Gap(this, 6);
        _hairBox = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _hairBox.SetPadding(Dp(16), 0, Dp(16), Dp(16)); _hairBox.Gap(this, 6);
        _sceneBox = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _sceneBox.SetPadding(Dp(16), 0, Dp(16), Dp(16)); _sceneBox.Gap(this, 6);
        outer.AddView(_clothBox); outer.AddView(_hairBox); outer.AddView(_sceneBox);
        var sv = new ScrollView(this);
        sv.SetBackgroundColor(Color.Transparent);
        sv.AddView(outer);
        // Reiter bleiben oben stehen, nur der Inhalt scrollt
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        box.AddView(BuildTabs());
        box.AddView(sv, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        _panelScroll = box; _contentScroll = sv;
        ShowJoint(null);
        ShowTab(0);
        return box;
    }

    private void ShowJoint(JointUi? j)
    {
        bool same = j != null && _joint != null && j.Id == _joint.Id;
        _joint = j;
        MarkPicker(j?.Id);
        int hand = j?.Id switch { "wrist_r" => -1, "wrist_l" => 1, _ => 0 };
        if (hand == 0) _handBox.Visibility = ViewStates.Gone;
        else if (_handBox.Visibility != ViewStates.Visible || _handSide != hand)
        {
            _handSide = hand; _handBox.Visibility = ViewStates.Visible; FillHands();
        }
        if (j == null)
        {
            _jointTitle.Text = "Kein Körperteil gewählt";
            _axesBox.RemoveAllViews();
            _jointButtons.Visibility = ViewStates.Gone;
            return;
        }
        _jointTitle.Text = j.Name;
        _jointButtons.Visibility = ViewStates.Visible;
        if (same && _axesBox.ChildCount > 0)
        {
            // Nur Werte nachführen (beim Ziehen)
            _updatingSliders = true;
            int k = 0;
            foreach (var a in j.Axes)
            {
                if (_axesBox.FindViewWithTag(a.Key) is SeekBar sb) sb.Progress = (int)Math.Round((a.Value - a.Min) * 2);
                if (_axesBox.FindViewWithTag(a.Key + "_v") is TextView tv) tv.Text = $"{a.Label}: {a.Value:0.#}°";
                k++;
            }
            _updatingSliders = false;
            return;
        }
        _axesBox.RemoveAllViews();
        foreach (var a in j.Axes)
        {
            var label = new TextView(this) { Text = $"{a.Label}: {a.Value:0.#}°", Tag = a.Key + "_v" };
            label.SetTextColor(Ds.TextSoft);
            label.SetPadding(0, Dp(8), 0, 0);
            _axesBox.AddView(label);
            var sb = new SeekBar(this) { Max = (int)Math.Round((a.Max - a.Min) * 2), Tag = a.Key }.Slider();
            sb.Progress = (int)Math.Round((a.Value - a.Min) * 2);
            var axis = a;
            sb.StartTrackingTouch += (_, _) => _view.QueueEvent(_view.PushUndo);
            sb.ProgressChanged += (_, e) =>
            {
                if (_updatingSliders || !e.FromUser || _joint == null) return;
                double v = axis.Min + e.Progress / 2.0;
                label.Text = $"{axis.Label}: {v:0.#}°";
                _view.SetAxis(_joint.Id, axis.Key == "bend" ? 0 : axis.Key == "side" ? 1 : 2, v);
            };
            _axesBox.AddView(sb);
        }
        if (j.Limb)
        {
            // Ellbogen/Knie um die Achse Schulter–Hand bzw. Hüfte–Fuß schwenken (Hand/Fuß bleiben stehen)
            var label = new TextView(this) { Text = "Schwenken (Ellbogen/Knie)" };
            label.SetTextColor(Ds.TextSoft); label.SetPadding(0, Dp(8), 0, 0);
            _axesBox.AddView(label);
            var sb = new SeekBar(this) { Max = 180 }.Slider();
            sb.Progress = 90;
            int last = 90;
            sb.StartTrackingTouch += (_, _) => { last = 90; _view.QueueEvent(_view.PushUndo); };
            sb.StopTrackingTouch += (_, _) => { _updatingSliders = true; sb.Progress = 90; _updatingSliders = false; };
            sb.ProgressChanged += (_, e) =>
            {
                if (_updatingSliders || !e.FromUser || _joint == null) return;
                int d = e.Progress - last; last = e.Progress;
                _view.Swivel(_joint.Id, d);
            };
            _axesBox.AddView(sb);
        }
    }

    // ================================================================= Kopfleiste

    private FigureSpec CaptureSpecWithPose(PoseData? pose) { var sp = CaptureSpec(); sp.Pose = pose; return sp; }

    // ================================================================= Zustand behalten

    private sealed class TabletState
    {
        public int Style { get; set; }
        public int Look { get; set; }
        public int Format { get; set; }
        public int Preset { get; set; }
        public PoseData? Pose { get; set; }
        public CameraData? Camera { get; set; }
        public ClothingSettings? Clothes { get; set; }
        public HairSettings? Hair { get; set; }
        public string? HairColor { get; set; }
        public string? EyeColor { get; set; }
        public LightSettings? Light { get; set; }
        public string? Background { get; set; }
        public bool Floor { get; set; } = true;
        public bool Shadow { get; set; } = true;
        public SetSettings? Set { get; set; }
        public string? BackgroundImage { get; set; }
        public ImageStretch Stretch { get; set; } = ImageStretch.UniformToFill;
        public Proportions? Body { get; set; }
        public string? BodyColor { get; set; }
        public List<FigureSpec>? Figures { get; set; }
        public int ActiveFigure { get; set; }
    }

    private PoseData? _savedPose;
    private CameraData? _lastCam;

    private TabletState? LoadState()
    {
        var prefs = GetSharedPreferences("posieren", Android.Content.FileCreationMode.Private);
        var json = prefs?.GetString("zustand", null);
        if (string.IsNullOrEmpty(json)) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<TabletState>(json); }
        catch (Exception ex)
        {
            // nicht still verwerfen: Sicherung behalten (wird nicht überschrieben) und melden
            prefs?.Edit()?.PutString("zustand_defekt", json)?.Commit();
            SaveCrash(new InvalidOperationException("Gemerkter Zustand nicht lesbar", ex), crash: false);
            Toast.MakeText(this, "Gemerkter Zustand war nicht lesbar – Sicherung behalten, Start mit Standard.", ToastLength.Long)?.Show();
            return null;
        }
    }

    /// <summary>Zustand speichern (aus jedem Thread; SharedPreferences schreibt im Hintergrund).</summary>
    private void SaveState()
    {
        try
        {
            if (_active >= 0 && _active < _specs.Count) _specs[_active] = CaptureSpec();
            var figs = _specs.Select((sp, i) => { var c = sp.Clone(); c.Pose = _lastPoses != null && i < _lastPoses.Count ? _lastPoses[i] : sp.Pose; return c; }).ToList();
            var st = new TabletState { Style = _style, Look = _look, Format = _format, Preset = _pose, Camera = _lastCam, Figures = figs, ActiveFigure = Math.Max(0, _active),
                Clothes = _clothes, Hair = _hair, HairColor = _hairColor, EyeColor = _eyeColor, Light = _light, Background = _bgColor, Floor = _floor, Shadow = _shadow,
                Set = _set, BackgroundImage = _bgImageUri, Stretch = _bgStretch, Body = _props, BodyColor = _bodyColor };
            GetSharedPreferences("posieren", Android.Content.FileCreationMode.Private)?.Edit()?.PutString("zustand", System.Text.Json.JsonSerializer.Serialize(st))?.Apply();
        }
        catch { }
    }

    private void ApplyColors(Mannequin m, FigureStyle st)
    {
        m.BodyColor = BodyColorFor(st, _bodyColor, m.Face);
        m.HairColor = G.Color.FromRgb(0x5A, 0x3A, 0x2A);
        m.SetEyeColor(_eyeColor);
    }

    private void StepPose(int d)
    {
        _pose = (_pose + d + _poses.Count) % _poses.Count;
        var preset = _poses[_pose];
        _view.Change(m =>
        {
            _view.PushUndo();
            // Vorlage ändert nur die Haltung – die Figur bleibt, wo sie steht (wie am PC)
            var pose = preset.ToPose();
            pose.RootPosition = new[] { m.RootPosition.X, m.RootPosition.Y, m.RootPosition.Z };
            m.SetPose(pose); m.GroundToFloor();
        });
        UpdateLabels();
    }

    private void StepStyle()
    {
        bool wasFemale = Styles[_style].Style.IsFemale();
        _style = (_style + 1) % Styles.Length;
        bool female = Styles[_style].Style.IsFemale();
        // Standardgröße an das Geschlecht anpassen, eigene Größe behalten
        if (wasFemale != female && Math.Abs(_props.HeightCm - (wasFemale ? 168 : 180)) < 0.5) _props.HeightCm = female ? 168 : 180;
        RebuildFigure();
        UpdateLabels();
        if (_tab != 0) ShowTab(_tab);   // Listen hängen vom Stil ab
    }

    private void StepLook()
    {
        _look = (_look + 1) % Looks.Length;
        ApplyScene();
        UpdateLabels();
        if (_tab == 3) FillScene();   // Konturbreite nur im Cel-Shading
    }

    private void StepFormat()
    {
        _format = (_format + 1) % Formats.Length;
        _frame.Aspect = Formats[_format].Aspect;
        UpdateLabels();
        SaveState();
    }

    private void UpdateLabels()
    {
        var p = _poses[_pose];
        _poseCat.Text = $"Vorlage · {(p.Category == UserCategory ? "★ Eigene" : p.Category)}  ({_pose + 1}/{_poses.Count})";
        _poseName.Text = p.Name;
        Ds.MarkSegments(this, _lookItems, _look);
        if (_formatChip != null) _formatChip.Text = Formats[_format].Name + " ▾";
        if (_lookChip != null) _lookChip.Text = Looks[_look] + " ▾";
        RefreshFigureChips();
    }

    // ================================================================= Speichern

    private void ChooseFolder()
    {
        var intent = new Intent(Intent.ActionOpenDocumentTree);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantPersistableUriPermission);
        StartActivityForResult(intent, PickFolder);
        Toast.MakeText(this, "Den Ordner wählen, den auch „Pose Studio Swarm“ als Vorlagen-Ordner nutzt.", ToastLength.Long)?.Show();
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == PickImage && resultCode == Result.Ok && data?.Data is { } img) { OnImagePicked(img); return; }
        if (requestCode == PickPhoto && resultCode == Result.Ok && data?.Data is { } photo) { OnPhotoPicked(photo); return; }
        if (requestCode == PickModels && resultCode == Result.Ok && data?.Data is { } models) { OnModelFolderPicked(models); return; }
        if (requestCode != PickFolder || resultCode != Result.Ok || data?.Data is not { } uri) return;
        try { ContentResolver?.TakePersistableUriPermission(uri, ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission); }
        catch { }
        TemplateStore.SetFolder(this, uri.ToString()!);
        LoadUserTemplates();
        Toast.MakeText(this, "Vorlagen-Ordner: " + TemplateStore.FolderLabel(this, uri.ToString()!), ToastLength.Short)?.Show();
        if (_saveAfterPick) { _saveAfterPick = false; Save(); }
    }

    private void Save()
    {
        var folder = TemplateStore.Folder(this);
        if (folder == null) { _saveAfterPick = true; ChooseFolder(); return; }
        var (w, h) = new SwarmSettings { SideLength = 1280 }.SizeFor(Formats[_format].Aspect);
        string name = _poses[_pose].Name;
        _status = "Vorlage wird gespeichert …";
        _info.Text = _status;
        _view.RenderTemplate(w, h, (img, ex) =>
        {
            if (img == null) { RunOnUiThread(() => Done("Speichern fehlgeschlagen: " + ex?.Message)); return; }
            Task.Run(() =>
            {
                try
                {
                    var dir = TemplateStore.Save(this, folder, name, img);
                    RunOnUiThread(() => Done($"Gespeichert: {dir} ({w}×{h})"));
                }
                catch (Exception e2) { RunOnUiThread(() => Done("Speichern fehlgeschlagen: " + e2.Message)); }
            });
        });
    }

    private void Done(string msg)
    {
        _status = msg;
        _info.Text = msg;
        Toast.MakeText(this, msg, ToastLength.Long)?.Show();
    }

    // ================================================================= Hilfen

    private Button MakeButton(string text, EventHandler click)
    {
        var b = new Button(this) { Text = text }.Secondary(this);
        b.Click += click;
        return b;
    }

    private static readonly string Runtime = Type.GetType("Mono.Runtime") != null ? "Mono" : "CoreCLR";

    private int Dp(int v) => (int)(v * (Resources?.DisplayMetrics?.Density ?? 1));

    protected override void OnPause() { SaveState(); base.OnPause(); _view.OnPause(); }
    protected override void OnResume() { base.OnResume(); _view.OnResume(); }
}
