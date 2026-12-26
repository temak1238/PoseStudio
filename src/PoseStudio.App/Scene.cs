using System.Text.Json;
using PoseStudio.Detection;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.App;

/// <summary>Zustand der 3D-Szene ohne Oberfläche: Figuren, Auswahl, Kamera, Licht, Kulisse und Rückgängig. Alles im Oberflächen-Thread.</summary>
public sealed class Scene
{
    /// <summary>Figuren und aktive Figur zu einem Zeitpunkt (Licht, Kulisse und Kamera gehören nicht zum Rückgängig).</summary>
    public sealed record Snapshot(string[] Figures, int Active);

    private sealed class Extra { public string? Photo; public DetectedPose? Detected; }

    public static readonly G.Color Wood = G.Color.FromRgb(0xD9, 0xB8, 0x8F), Skin = G.Color.FromRgb(0xE3, 0xBE, 0xA2), AnimeSkin = G.Color.FromRgb(0xF2, 0xD4, 0xC2), Suit = G.Color.FromRgb(0xE4, 0xE3, 0xE9);
    private static readonly string[] Standards = new[] { Wood, Skin, AnimeSkin, Suit }.Select(Hex).ToArray();

    private readonly Settings _s;
    private readonly Dictionary<Mannequin, Extra> _extras = new(ReferenceEqualityComparer.Instance);
    private int _active;
    private string? _lastKey;
    private long _lastAt;
    private bool _interacting;

    public Scene(Settings settings)
    {
        _s = settings;
        Drag = new PoseDragger { Camera = Camera, Collision = settings.Collision };
        if (settings.Camera is { } c) Camera.FromData(c); else { Camera.Yaw = 25; Camera.Pitch = 6; }
    }

    public List<Mannequin> Figures { get; } = new();
    public int ActiveIndex => _active;
    public Mannequin? Active => _active >= 0 && _active < Figures.Count ? Figures[_active] : null;
    public OrbitCamera Camera { get; } = new() { Distance = 5.2 };
    public PoseDragger Drag { get; }
    public LightSettings Light => _s.Light;
    public SetSettings Set => _s.Set;
    public History<Snapshot> History { get; } = new();
    public GlImage? BackgroundImage { get; set; }

    /// <summary>Etwas Sichtbares hat sich geändert: neu zeichnen, Regler nachführen, bei Gelegenheit speichern.</summary>
    public event Action? Changed;
    /// <summary>Andere Figuren, andere aktive Figur oder anderer Figurenstil: Auswahllisten neu aufbauen.</summary>
    public event Action? Restructured;
    public event Action? SelectionChanged;
    public event Action<string>? Failed;

    public void Raise() => Changed?.Invoke();
    private void Structure() { Restructured?.Invoke(); SelectionChanged?.Invoke(); Raise(); }

    public static string Hex(G.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    // ================================================================= Daten

    public PoseData ToData(Mannequin m)
    {
        var p = m.GetPose();
        p.Figure = m.GetFigure(); p.BodyColor = Hex(m.BodyColor); p.HairColor = Hex(m.HairColor); p.ReferenceImage = PhotoOf(m);
        return p;
    }

    /// <summary>Figur aus gespeicherten Angaben aufbauen; darf in einem Arbeitsthread laufen, solange die Figur noch nirgends gezeigt wird.</summary>
    public static Mannequin Build(PoseData d) { var m = new Mannequin(); Fill(m, d); return m; }

    private static void Fill(Mannequin m, PoseData d)
    {
        if (d.Figure is { } f)
        {
            f.Upgrade();
            m.SetFace(f.Face); m.SetEyeColor(f.EyeColor); m.SetFigure(f.Style, f.Hair, f.Proportions);
            m.SetClothing(f.Clothing?.Clone() ?? new ClothingSettings()); m.SetHair(f.HairStyle?.Clone() ?? new HairSettings()); m.SetSeatBlock(f.SeatBlock);
        }
        if (d.BodyColor != null) m.BodyColor = G.Color.Parse(d.BodyColor, m.BodyColor);
        if (d.HairColor != null) m.HairColor = G.Color.Parse(d.HairColor, m.HairColor);
        m.SetPose(d);
    }

    /// <summary>Ganze Szene im Dateiformat .pose.json (gleich wie im heutigen Windows-Programm).</summary>
    public PoseData ToFile()
    {
        var p = Active is { } a ? ToData(a) : new PoseData();
        p.Camera = Camera.ToData(); p.Light = Light.Clone(); p.Set = Set.Clone();
        p.Figures = Figures.Select(ToData).ToList(); p.ActiveFigure = _active;
        return p;
    }

    /// <summary>Szene aus einer Datei übernehmen; ältere Dateien mit nur einer Figur ersetzen die aktive.</summary>
    public void FromFile(PoseData p)
    {
        var list = p.Figures is { Count: > 0 } figs ? figs : null;
        var built = (list ?? [p]).Select(d => (Build(d), d.ReferenceImage)).ToList();   // erst alles bauen: ein Fehler lässt die Szene unverändert
        if (Figures.Count > 0) Push(null);
        if (p.Light is { } l) { _s.Light = l.Clone(); _s.Light.Clamp(); }
        if (p.Set is { } s) { _s.Set = s.Clone(); _s.Set.Clamp(); }
        if (list != null) { Figures.Clear(); _extras.Clear(); _active = 0; }
        if (list == null && Active is { } old) { Figures[_active] = built[0].Item1; _extras.Remove(old); if (p.Figure == null) { Fill(built[0].Item1, new PoseData { Figure = old.GetFigure(), BodyColor = Hex(old.BodyColor), HairColor = Hex(old.HairColor) }); built[0].Item1.SetPose(p); } }
        else Figures.AddRange(built.Select(b => b.Item1));
        foreach (var (m, photo) in built) if (photo != null && File.Exists(photo)) SetPhoto(m, photo);
        if (list != null) _active = Math.Clamp(p.ActiveFigure, 0, Figures.Count - 1);
        if (p.Camera != null) Camera.FromData(p.Camera);
        ApplyDynamics(); Structure();
    }

    /// <summary>Beim Start: fertig gebaute Figuren übernehmen.</summary>
    public void Start(IEnumerable<(Mannequin Figure, string? Photo)> figures, int active)
    {
        foreach (var (m, photo) in figures) { Figures.Add(m); if (photo != null && File.Exists(photo)) SetPhoto(m, photo); }
        _active = Math.Clamp(active, 0, Math.Max(0, Figures.Count - 1));
        ApplyDynamics(); Structure();
    }

    // ================================================================= Rückgängig

    private static readonly JsonSerializerOptions Compact = new();
    private string Json(Mannequin m) => JsonSerializer.Serialize(ToData(m), Compact);
    private Snapshot Take() => new(Figures.Select(Json).ToArray(), _active);

    /// <summary>Stand merken. Mit gleichem Schlüssel kurz hintereinander (ein Zug am Regler) nur einmal.</summary>
    public void Push(string? key)
    {
        long now = Environment.TickCount64;
        bool same = key != null && key == _lastKey && now - _lastAt < 1200;
        _lastKey = key; _lastAt = now;
        if (!same && Figures.Count > 0) History.Push(Take());
    }

    public void Undo() { if (Figures.Count > 0 && History.Undo(Take()) is { } s) Restore(s); }
    public void Redo() { if (Figures.Count > 0 && History.Redo(Take()) is { } s) Restore(s); }

    private void Restore(Snapshot s)
    {
        _lastKey = null;
        string? selected = Active?.Selected?.Id;
        for (int i = 0; i < s.Figures.Length; i++)
        {
            if (i < Figures.Count && Json(Figures[i]) == s.Figures[i]) continue;
            var d = JsonSerializer.Deserialize<PoseData>(s.Figures[i], Compact)!;
            if (i < Figures.Count)
            {
                // Nur die Pose zurücksetzen, wenn sich sonst nichts geändert hat – das geht viel schneller
                var now = ToData(Figures[i]);
                if (JsonSerializer.Serialize(now.Figure, Compact) == JsonSerializer.Serialize(d.Figure, Compact)) { Figures[i].SetPose(d); Colors(Figures[i], d); }
                else Fill(Figures[i], d);
            }
            else Figures.Add(Build(d));
            if (d.ReferenceImage != PhotoOf(Figures[i])) SetPhoto(Figures[i], d.ReferenceImage);
        }
        while (Figures.Count > s.Figures.Length) { _extras.Remove(Figures[^1]); Figures.RemoveAt(Figures.Count - 1); }
        foreach (var f in Figures) { f.Select(null); f.SelectProp(false); }
        _active = Math.Clamp(s.Active, 0, Figures.Count - 1);
        if (selected != null && Active?.Joints.FirstOrDefault(j => j.Id == selected) is { } sel) Active.Select(sel);
        ApplyDynamics(); Structure();
    }

    private static void Colors(Mannequin m, PoseData d) { m.BodyColor = G.Color.Parse(d.BodyColor ?? "", m.BodyColor); m.HairColor = G.Color.Parse(d.HairColor ?? "", m.HairColor); }

    // ================================================================= Ändern

    /// <summary>Aktive Figur ändern: mit Rückgängig, Aufstellen auf den Boden und Schutz vor ungültigen Werten.</summary>
    /// <param name="key">Gleicher Schlüssel kurz hintereinander = ein Schritt; null = immer ein eigener.</param>
    public void Edit(string? key, Action<Mannequin> act, bool ground = true)
    {
        if (Active is not { } m) return;
        Push(key);
        Safe(m, () => { act(m); m.Update(); if (ground && _s.AutoGround) m.GroundToFloor(); });
        Raise();
    }

    /// <summary>Läuft etwas schief oder werden Gelenkwerte ungültig, bleibt die Pose von vorher.</summary>
    public bool Safe(Mannequin m, Action work)
    {
        var before = m.GetPose();
        try { work(); if (Valid(m)) return true; }
        catch (Exception ex) { Failed?.Invoke("Schritt verworfen: " + ex.Message); }
        try { m.SetPose(before); } catch (Exception ex) { Failed?.Invoke(ex.Message); }
        return false;
    }

    private static bool Valid(Mannequin m)
    {
        foreach (var j in m.Joints)
        {
            var w = j.World;
            if (!double.IsFinite(j.BendValue + j.SideValue + j.TwistValue + w.M11 + w.M22 + w.M33 + w.OffsetX + w.OffsetY + w.OffsetZ)) return false;
        }
        return double.IsFinite(m.RootPosition.X + m.RootPosition.Y + m.RootPosition.Z);
    }

    /// <summary>Stil, Körper, Kleidung, Frisur der aktiven Figur ändern; neu aufgebaut wird nur, was sich wirklich geändert hat.</summary>
    public void EditFigure(string? key, Action<FigureData> change)
    {
        if (Active is not { } m) return;
        var old = m.GetFigure(); var f = m.GetFigure();
        change(f);
        f.Proportions.Clamp();
        static string J(object? o) => JsonSerializer.Serialize(o, Compact);
        bool style = old.Style != f.Style || old.Face != f.Face, body = style || old.Hair != f.Hair || J(old.Proportions) != J(f.Proportions);
        bool cloth = J(old.Clothing) != J(f.Clothing), hair = J(old.HairStyle) != J(f.HairStyle), eye = old.EyeColor != f.EyeColor, seat = old.SeatBlock != f.SeatBlock;
        if (!body && !cloth && !hair && !eye && !seat) return;
        Push(key);
        string? selected = m.Selected?.Id;
        Safe(m, () =>
        {
            if (style && Standards.Contains(Hex(m.BodyColor))) m.BodyColor = StandardColor(f.Style, f.Face);
            if (eye) m.SetEyeColor(f.EyeColor);
            if (body) { if (style) m.SetFace(f.Face); m.SetFigure(f.Style, f.Hair, f.Proportions); }
            if (cloth || body) m.SetClothing(f.Clothing!);
            if (hair || body) m.SetHair(f.HairStyle!);
            if (seat) m.SetSeatBlock(f.SeatBlock);
            if (_s.AutoGround) m.GroundToFloor();
        });
        if (selected != null && !ReferenceEquals(m.Selected, m.Joints.FirstOrDefault(j => j.Id == selected))) m.Select(m.Joints.FirstOrDefault(j => j.Id == selected));
        if (style) Structure(); else Raise();
    }

    public static G.Color StandardColor(FigureStyle s, string? face) =>
        s == FigureStyle.Mannequin ? Wood : !s.IsAnime() ? Skin : face == FaceKinds.None ? Suit : AnimeSkin;

    public void SetAxis(string joint, int axis, double value) => Edit($"achse/{joint}/{axis}", m => Drag.SetAxis(m, m[joint], axis, value));
    public void Swivel(string joint, double degrees) => Edit("schwenken/" + joint, m => Drag.Swivel(m, m[joint], degrees));

    /// <summary>Vorlage anwenden; der Standort der Figur bleibt. Bringt sie kein Objekt mit, bleibt das vorhandene.</summary>
    public void ApplyPose(PoseData pose) => Edit(null, m => { var r = m.RootPosition; m.SetPose(PoseData.Clone(pose)); m.RootPosition = new G.Vector3D(r.X, m.RootPosition.Y, r.Z); });

    public void Mirror() => Edit(null, m => { var r = m.RootPosition; m.Mirror(); m.RootPosition = r; });
    public void ResetPose() => Edit(null, m => { var r = m.RootPosition; m.ResetAll(); m.RootPosition = r; });

    // ================================================================= Figuren und Auswahl

    public void Activate(int i)
    {
        if (i < 0 || i >= Figures.Count || i == _active) return;
        Active?.Select(null); Active?.SelectProp(false);
        _active = i; Structure();
    }

    public void Select(Joint? j)
    {
        if (Active is not { } m) return;
        m.SelectProp(false); m.Select(j);
        SelectionChanged?.Invoke(); Raise();
    }

    public void SelectProp()
    {
        if (Active is not { } m) return;
        m.Select(null); m.SelectProp(true);
        SelectionChanged?.Invoke(); Raise();
    }

    /// <summary>Neue Figur mit gleichem Aussehen, in Grundstellung, neben die anderen.</summary>
    public void AddFigure() { if (Active is { } m) { var d = ToData(m); var p = Presets.All[0].ToPose(); p.Figure = d.Figure; p.BodyColor = d.BodyColor; p.HairColor = d.HairColor; p.Prop = new PropSettings(); AddFigure(p); } }
    public void Duplicate() { if (Active is { } m) { var d = ToData(m); d.ReferenceImage = null; AddFigure(d); } }

    private void AddFigure(PoseData d)
    {
        var m = Build(d);
        Push(null);
        m.RootPosition = new G.Vector3D(Figures.Max(f => f.PelvisWorld.X) + 0.75, m.RootPosition.Y, Active!.RootPosition.Z);
        m.Update(); m.GroundToFloor();
        Active.Select(null); Active.SelectProp(false);
        Figures.Add(m); _active = Figures.Count - 1;
        ApplyDynamics(); Structure();
    }

    public bool RemoveFigure()
    {
        if (Figures.Count <= 1) return false;
        Push(null);
        _extras.Remove(Active!); Figures.RemoveAt(_active); _active = Math.Max(0, _active - 1);
        Structure();
        return true;
    }

    // ================================================================= Referenzfoto (gehört zur Figur, wird nie exportiert)

    public string? PhotoOf(Mannequin? m) => m != null && _extras.TryGetValue(m, out var e) ? e.Photo : null;
    public DetectedPose? DetectedOf(Mannequin? m) => m != null && _extras.TryGetValue(m, out var e) ? e.Detected : null;
    public void SetPhoto(Mannequin m, string? file) { if (file == null) _extras.Remove(m); else _extras[m] = new Extra { Photo = file }; }
    public void SetDetected(Mannequin m, DetectedPose? d) { if (_extras.TryGetValue(m, out var e)) e.Detected = d; }

    // ================================================================= Haare und Stoff

    /// <summary>Während Ziehen und Reglerbewegung schwingen Haare und Stoff je nach Einstellung nur starr mit; danach einmal genau rechnen.</summary>
    public void Interact(bool on)
    {
        if (_interacting == on) return;
        _interacting = on;
        ApplyDynamics();
        if (!on && _s.Dynamics == 1) Recompute();
    }

    public void ApplyDynamics() { foreach (var f in Figures) f.FreezeDynamics = _s.Dynamics == 2 || _s.Dynamics == 1 && _interacting; }
    public void Recompute() { foreach (var f in Figures) f.RecomputeDynamics(); Raise(); }

    // ================================================================= Kamera

    /// <summary>Alle Figuren ins Bild (aspect = Breite durch Höhe der Ansicht).</summary>
    public void FitAll(double aspect)
    {
        if (Figures.Count == 0) return;
        double top = Figures.Max(f => f.ComputeMaxY()), bottom = Figures.Min(f => f.ComputeMinY()), x0 = Figures.Min(f => f.PelvisWorld.X), x1 = Figures.Max(f => f.PelvisWorld.X);
        Camera.Target = new G.Point3D((x0 + x1) / 2, (top + bottom) / 2, Figures.Average(f => f.PelvisWorld.Z));
        double span = Math.Max(top - bottom, (x1 - x0 + 0.8) / aspect);
        SetDistance(span * 0.6 / Math.Tan(Camera.VerticalFov * Math.PI / 360) / Math.Min(1, aspect));
        Camera.Pitch = 5; Raise();
    }

    public void FitPortrait()
    {
        if (Active is not { } m) return;
        var head = m["head"].World.Transform(new G.Point3D(0, 0.05, 0));
        Camera.Target = new G.Point3D(head.X, head.Y - 0.12, head.Z);
        SetDistance(0.42 / Math.Tan(Camera.VerticalFov * Math.PI / 360));
        Camera.Pitch = 0; Raise();
    }

    public void SetDistance(double d) => Camera.Distance = Math.Clamp(d, OrbitCamera.MinDistance, OrbitCamera.MaxDistance);

    public void SetFocal(double mm, bool keepSize)
    {
        double before = Math.Tan(Camera.VerticalFov * Math.PI / 360);
        Camera.FocalLength = Math.Clamp(mm, 14, 200);
        if (keepSize) SetDistance(Camera.Distance * before / Math.Tan(Camera.VerticalFov * Math.PI / 360));
        Raise();
    }

    public static double Angle(double a) { a %= 360; return a > 180 ? a - 360 : a < -180 ? a + 360 : a; }

    // ================================================================= Zeichnen

    /// <summary>Einstellungen für ein Bild. look: -1 = wie eingestellt, sonst 0 normal, 1 Cel, 2 flach, 3 Strich.</summary>
    public GlSceneOptions Options(bool export, int look = -1)
    {
        var l = Light.Clone();
        if (look >= 0) { l.Toon = look > 0; l.ToonStyle = Math.Max(0, look - 1); }
        return new GlSceneOptions
        {
            Background = G.Color.Parse(_s.Background, G.Color.FromRgb(0xEE, 0xEE, 0xEE)), Floor = export ? _s.Export.Floor : _s.Floor, Shadow = export ? _s.Export.Shadow : _s.Shadow,
            Light = l, Set = Set.Clone(), BackgroundImage = BackgroundImage, BackgroundStretch = _s.Stretch,
        };
    }

    public IReadOnlyList<(G.MeshGeometry3D, G.Color)> LightMarker()
    {
        if (Active is not { } m) return [];
        var p = m.PelvisWorld;
        return DayLight.For(Light, Set.Type, Camera).Marker(new G.Point3D(p.X, Math.Max(0.5, p.Y), p.Z)).ToArray();
    }
}
