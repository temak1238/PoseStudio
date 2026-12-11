using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PoseStudio.Model;
using G = PoseStudio.Geometry;

namespace PoseStudio.Rendering;

/// <summary>WPF-Darstellung einer Figur aus dem plattformunabhängigen Kern: legt je Teil ein GeometryModel3D an und
/// gleicht Netze, Transformationen, Farben, Auswahl und Cel-Shading nach jeder Änderung der Figur ab.
/// Materialien: Farbverlauf Grundfarbe → Schwarz; die Texturkoordinate u (Eigenschatten aus <see cref="ShadowCoords"/>)
/// bestimmt die Abdunklung. Cel-Shading: zwei harte Stufen (u &lt; 0,5 Grundfarbe, sonst Schattenfarbe).</summary>
public sealed class FigureVisual
{
    private readonly Mannequin _m;
    private readonly Dictionary<Part, GeometryModel3D> _models = new();
    private readonly Dictionary<GeometryModel3D, Part> _parts = new();
    private readonly Dictionary<Part, (long Shape, long Index, long Tex)> _versions = new();
    private readonly Dictionary<MaterialKind, ShadeBrush> _brushes = new();
    private readonly Dictionary<MaterialKind, Material> _mats = new();
    private readonly Material _highlight;
    private int _partsVersion = -1;

    public Model3DGroup Group { get; } = new();
    public bool Toon { get; private set; }
    private double _toonShadow = 0.74;
    private bool _lineart;

    public FigureVisual(Mannequin m)
    {
        _m = m;
        _highlight = MakeMaterial(new ShadeBrush(Mannequin.HighlightColor.ToWpf()).Brush, 0x40, false);
        foreach (MaterialKind k in Enum.GetValues<MaterialKind>())
        {
            _brushes[k] = new ShadeBrush(m.ColorOf(k).ToWpf());
            _mats[k] = MakeMaterial(_brushes[k].Brush, Mannequin.SpecularOf(k), false);
        }
        m.PartsRebuilt += Rebuild;
        m.Updated += Sync;
        m.AppearanceChanged += ApplyAppearance;
        Rebuild();
    }

    // ------------------------------------------------------------------ Abgleich mit dem Kern

    private void Rebuild()
    {
        Group.Children.Clear();
        _models.Clear(); _parts.Clear(); _versions.Clear();
        foreach (var p in _m.Parts)
        {
            var gm = new GeometryModel3D(p.Mesh.ToWpf(), _mats[p.Kind]) { Transform = new MatrixTransform3D(p.Transform.ToWpf()) };
            if (p.TwoSided) gm.BackMaterial = _mats[p.Kind];
            _models[p] = gm; _parts[gm] = p;
            _versions[p] = (p.Mesh.ShapeVersion, p.Mesh.IndexVersion, p.Mesh.TexVersion);
            Group.Children.Add(gm);
        }
        _partsVersion = _m.PartsVersion;
        ApplyAppearance();
    }

    /// <summary>Netze, Texturkoordinaten und Transformationen übernehmen, soweit geändert.</summary>
    public void Sync()
    {
        if (_partsVersion != _m.PartsVersion) { Rebuild(); return; }
        foreach (var p in _m.Parts)
        {
            if (!_models.TryGetValue(p, out var gm)) { Rebuild(); return; }
            var mesh = (MeshGeometry3D)gm.Geometry;
            var (shape, index, tex) = _versions[p];
            var cm = p.Mesh;
            if (cm.ShapeVersion != shape) { mesh.Positions = cm.Positions.ToWpf(); mesh.Normals = cm.Normals.ToWpf(); }
            if (cm.IndexVersion != index) mesh.TriangleIndices = cm.TriangleIndices.ToWpf();
            if (cm.TexVersion != tex) { var tc = cm.TextureCoordinates.ToWpf(); tc.Freeze(); mesh.TextureCoordinates = tc; }
            _versions[p] = (cm.ShapeVersion, cm.IndexVersion, cm.TexVersion);
            var t = (MatrixTransform3D)gm.Transform;
            var w = p.Transform.ToWpf();
            if (t.Matrix != w) t.Matrix = w;
        }
    }

    /// <summary>Farben aus der Figur übernehmen, Auswahl hervorheben.</summary>
    private void ApplyAppearance()
    {
        foreach (var (k, b) in _brushes)
        {
            var c = _m.ColorOf(k).ToWpf();
            if (b.Color != c) b.Color = c;
        }
        var sel = _m.Selected;
        bool propSel = _m.PropSelected;
        foreach (var (p, gm) in _models)
        {
            var mat = (sel != null && ReferenceEquals(p.Joint, sel)) || (propSel && _m.IsPropPart(p)) ? _highlight : _mats[p.Kind];
            if (!ReferenceEquals(gm.Material, mat)) gm.Material = mat;
            if (gm.BackMaterial != null && !ReferenceEquals(gm.BackMaterial, _mats[p.Kind])) gm.BackMaterial = _mats[p.Kind];
        }
    }

    // ------------------------------------------------------------------ Treffer (Anklicken in der Ansicht)

    /// <summary>Anzahl hervorgehobener Teile (Test).</summary>
    internal int HighlightedCount => _models.Values.Count(gm => ReferenceEquals(gm.Material, _highlight));

    internal bool TryGetPart(GeometryModel3D model, out Part part) => _parts.TryGetValue(model, out part!);

    // ------------------------------------------------------------------ Cel-Shading

    /// <summary>Cel-Shading ein/aus. shadow = Helligkeit der Schattenstufe (0..1); lineart = Strichzeichnung (alle Flächen weiß,
    /// nur Augen, Mund und Linien behalten ihre Farbe).</summary>
    public void SetToon(bool on, double shadow, bool lineart = false)
    {
        if (on == Toon && Math.Abs(shadow - _toonShadow) < 1e-6 && lineart == _lineart) return;
        bool switchMat = on != Toon;
        Toon = on; _toonShadow = shadow; _lineart = lineart;
        foreach (var (k, b) in _brushes)
        {
            b.SetToon(on, shadow, on && lineart && !Mannequin.KeepsColorInLineArt(k));
            if (switchMat) _mats[k] = MakeMaterial(b.Brush, Mannequin.SpecularOf(k), on);
        }
        if (!switchMat) return;
        foreach (var (p, gm) in _models)
            if (gm.BackMaterial != null) gm.BackMaterial = _mats[p.Kind];
        ApplyAppearance();
    }

    // ------------------------------------------------------------------ Kopien für den Export

    /// <summary>Tiefe Kopie der Figur ohne Auswahl-Markierung (für den Export).</summary>
    public Model3DGroup CreateSnapshot()
    {
        Sync();
        var group = new Model3DGroup();
        foreach (var (p, gm) in _models)
        {
            var c = new GeometryModel3D(gm.Geometry.CloneCurrentValue(), _mats[p.Kind]) { Transform = new MatrixTransform3D(((MatrixTransform3D)gm.Transform).Matrix) };
            if (gm.BackMaterial != null) c.BackMaterial = _mats[p.Kind];
            group.Children.Add(c);
        }
        return group;
    }

    /// <summary>Einfarbige Kopie für ControlNet-Bilder: flat = nur Farbfläche (Regionen-Karte),
    /// sonst glänzend schattiert. Haare/Kleidung/Sitzblock fallen weg (nackte Puppe wie im Trainingsmaterial).</summary>
    public Model3DGroup CreateControlSnapshot(Color color, bool flat, bool includeProps)
    {
        Sync();
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var mg = new MaterialGroup();
        if (flat)
        {
            mg.Children.Add(new DiffuseMaterial(Brushes.Black));
            mg.Children.Add(new EmissiveMaterial(brush));
        }
        else
        {
            mg.Children.Add(new DiffuseMaterial(brush));
            mg.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), 22));
        }
        mg.Freeze();
        var group = new Model3DGroup();
        foreach (var (p, gm) in _models)
        {
            if (p.Kind is MaterialKind.Hair or MaterialKind.Seat || Mannequin.IsCloth(p.Kind)) continue;
            if (_m.IsPropPart(p) && !includeProps) continue;
            group.Children.Add(new GeometryModel3D(gm.Geometry.CloneCurrentValue(), mg) { Transform = new MatrixTransform3D(((MatrixTransform3D)gm.Transform).Matrix) });
        }
        return group;
    }

    // ------------------------------------------------------------------ Materialien

    private static Material MakeMaterial(Brush brush, byte specular, bool toon)
    {
        var g = new MaterialGroup();
        if (toon)
        {
            // Flache Farbe unabhängig vom Licht; die Schattierung steckt ganz in der Texturkoordinate
            g.Children.Add(new DiffuseMaterial(Brushes.Black));
            g.Children.Add(new EmissiveMaterial(brush));
            return g;
        }
        g.Children.Add(new DiffuseMaterial(brush));
        g.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(specular, 0xFF, 0xFF, 0xFF)), 40));
        return g;
    }

    /// <summary>Farbverlauf für die Eigenschatten (u = 0 Grundfarbe, u = 1 schwarz) bzw. zwei Stufen im Cel-Shading.</summary>
    private sealed class ShadeBrush
    {
        private Color _color;
        private bool _toon, _white;
        private double _shadow = 0.74;
        public LinearGradientBrush Brush { get; } = new() { StartPoint = new System.Windows.Point(0, 0), EndPoint = new System.Windows.Point(1, 0) };
        public ShadeBrush(Color c) { _color = c; Rebuild(); }
        public Color Color { get => _color; set { _color = value; Rebuild(); } }

        public void SetToon(bool on, double shadow, bool white = false)
        {
            _toon = on; _shadow = shadow; _white = white;
            Rebuild();
        }

        private void Rebuild()
        {
            var stops = new GradientStopCollection();
            var baseColor = _white ? Colors.White : _color; // Strichzeichnung: alle Flächen weiß
            if (_toon)
            {
                // Anime-Schatten: dunkler und leicht ins Rötlich-Violette verschoben
                byte S(double v) => (byte)Math.Clamp(v, 0, 255);
                var sh = Color.FromRgb(S(baseColor.R * _shadow), S(baseColor.G * _shadow * 0.9), S(baseColor.B * _shadow * 0.97));
                stops.Add(new GradientStop(baseColor, 0)); stops.Add(new GradientStop(baseColor, 0.5));
                stops.Add(new GradientStop(sh, 0.5)); stops.Add(new GradientStop(sh, 1));
            }
            else
            {
                stops.Add(new GradientStop(_color, 0)); stops.Add(new GradientStop(Colors.Black, 1));
            }
            Brush.GradientStops = stops;
        }
    }
}

/// <summary>WPF-Zugriffe auf eine Figur (über ihre <see cref="FigureVisual"/>), damit Fenster und Rendering wie gewohnt
/// figure.Group, figure.CreateSnapshot() usw. schreiben können.</summary>
public static class FigureVisualExtensions
{
    private static readonly ConditionalWeakTable<Mannequin, FigureVisual> Visuals = new();

    public static FigureVisual Visual(this Mannequin m) => Visuals.GetValue(m, x => new FigureVisual(x));

    extension(Mannequin m)
    {
        /// <summary>WPF-Modelle der Figur (für die 3D-Ansicht).</summary>
        public Model3DGroup Group => m.Visual().Group;
        public bool Toon => m.Visual().Toon;
    }

    public static void SetToon(this Mannequin m, bool on, double shadow, bool lineart = false) => m.Visual().SetToon(on, shadow, lineart);
    public static Model3DGroup CreateSnapshot(this Mannequin m) => m.Visual().CreateSnapshot();
    public static Model3DGroup CreateControlSnapshot(this Mannequin m, Color color, bool flat, bool includeProps) => m.Visual().CreateControlSnapshot(color, flat, includeProps);

    /// <summary>Gelenk an einer getroffenen Stelle (Durchgehende Formen: das Kettengelenk des getroffenen Punkts).</summary>
    public static Joint? JointAt(this Mannequin m, GeometryModel3D model, int v1, int v2, int v3, double w1, double w2, double w3) =>
        m.Visual().TryGetPart(model, out var p) ? m.JointAt(p, v1, v2, v3, w1, w2, w3) : null;

    public static bool TryGetJoint(this Mannequin m, GeometryModel3D model, out Joint joint)
    {
        if (m.Visual().TryGetPart(model, out var p)) { joint = p.Joint; return true; }
        joint = null!;
        return false;
    }

    public static bool IsPropPart(this Mannequin m, GeometryModel3D model) => m.Visual().TryGetPart(model, out var p) && m.IsPropPart(p);
}

/// <summary>Eigenschatten wie bisher aufrufbar: schaltet das Cel-Shading der Darstellung und berechnet die Schattenwerte im Kern.</summary>
public static class SelfShadow
{
    public static void Apply(Mannequin figure, OrbitCamera cam, LightSettings light) => Apply(new[] { figure }, cam, light);

    public static void Apply(IEnumerable<Mannequin> figures, OrbitCamera cam, LightSettings light)
    {
        var figs = figures.ToList();
        bool toon = light.Toon;
        foreach (var fg in figs) fg.SetToon(toon, 0.6 + 0.3 * light.Ambient / 100, toon && light.ToonStyle == 2);
        ShadowCoords.Apply(figs, cam, light);
        foreach (var fg in figs) fg.Visual().Sync(); // neue Texturkoordinaten übernehmen
    }
}

/// <summary>WPF-Kamera aus der Kern-Kamera.</summary>
public static class OrbitCameraWpf
{
    /// <summary>WPF-Kamera für ein Bildverhältnis. WPF erwartet den horizontalen Bildwinkel;
    /// der vertikale bleibt konstant, damit die Figur in Quer- und Hochformat gleich groß erscheint.</summary>
    public static PerspectiveCamera CreateCamera(this OrbitCamera cam, double aspect)
    {
        double vf = cam.VerticalFov * Math.PI / 180;
        double hf = 2 * Math.Atan(Math.Tan(vf / 2) * aspect) * 180 / Math.PI;
        return new PerspectiveCamera(cam.Position.ToWpf(), (cam.LookDirection * cam.Distance).ToWpf(), new Vector3D(0, 1, 0), hf)
        {
            NearPlaneDistance = 0.05,
            FarPlaneDistance = 400
        };
    }

    public static void ApplyTo(this OrbitCamera cam, PerspectiveCamera target, double aspect)
    {
        var c = cam.CreateCamera(aspect);
        target.Position = c.Position;
        target.LookDirection = c.LookDirection;
        target.UpDirection = c.UpDirection;
        target.FieldOfView = c.FieldOfView;
        target.NearPlaneDistance = c.NearPlaneDistance;
        target.FarPlaneDistance = c.FarPlaneDistance;
    }
}
