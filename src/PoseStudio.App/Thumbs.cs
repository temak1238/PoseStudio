using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.App;

/// <summary>Vorschaubilder für Vorlagen und Frisuren. Eine Hilfsfigur wird im Hintergrund umgestellt, die Ansicht zeichnet sie; fertige Bilder liegen im Datenordner.</summary>
internal sealed class Thumbs(Settings settings, SceneView view)
{
    public const int PoseW = 150, PoseH = 190, HairSize = 150;
    // Hochzählen, wenn sich das Aussehen der Figuren ändert
    private const int Look = 1;

    private readonly SemaphoreSlim _one = new(1);
    private Mannequin? _model;
    private string _modelKey = "";

    private static readonly GlSceneOptions Plain = new() { Background = G.Color.FromRgb(0xEC, 0xEC, 0xEC), Floor = false, Shadow = false, Light = new LightSettings { CastShadow = false } };

    private static string Key(PoseData figure) => JsonSerializer.Serialize(new { figure.Figure, figure.BodyColor, figure.HairColor });

    /// <param name="figure">Aussehen (Stil, Kleidung, Farben).</param>
    public Task<byte[]?> PoseAsync(PoseData figure, PoseData pose, CancellationToken stop) => CachedAsync("pose" + Key(figure) + JsonSerializer.Serialize(pose.Joints) + JsonSerializer.Serialize(pose.Prop), figure, m =>
    {
        var p = PoseData.Clone(pose); p.RootPosition = new double[3]; p.Prop ??= new PropSettings();
        m.SetPose(p); m.GroundToFloor();
        return PoseCamera(m);
    }, PoseW, PoseH, stop);

    public static OrbitCamera PoseCamera(Mannequin m)
    {
        double min = m.ComputeMinY(), max = m.ComputeMaxY(); var pel = m.PelvisWorld;
        var cam = new OrbitCamera { Yaw = 28, Pitch = 10, Target = new G.Point3D(pel.X, (min + max) / 2, pel.Z) };
        cam.Distance = Math.Clamp(Math.Max((max - min) / 2 * 1.15, 0.45) / Math.Tan(cam.VerticalFov * Math.PI / 360), OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
        return cam;
    }

    public Task<byte[]?> HairAsync(PoseData figure, HairOption hair, CancellationToken stop) => CachedAsync("haar" + Key(figure) + hair.MhHair + "/" + hair.Style, figure, m =>
    {
        var h = figure.Figure!.HairStyle?.Clone() ?? new HairSettings(); h.MhHair = hair.MhHair; h.Style = hair.Style; h.Wind = 0; h.Lift = 0;
        m.SetHair(h); m.SetPose(new PoseData { Prop = new PropSettings() }); m.GroundToFloor();
        var n = m.NoseWorld;
        return new OrbitCamera { Yaw = 30, Pitch = 4, Distance = 0.95, Target = new G.Point3D(n.X, n.Y - 0.03, n.Z - 0.1) };
    }, HairSize, HairSize, stop);

    private async Task<byte[]?> CachedAsync(string key, PoseData figure, Func<Mannequin, OrbitCamera> prepare, int w, int h, CancellationToken stop)
    {
        string? file = settings.DataFolder is { } d ? Path.Combine(d, "Vorschau", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Look + key)))[..24] + ".jpg") : null;
        if (file != null && File.Exists(file)) return await File.ReadAllBytesAsync(file, stop);
        await _one.WaitAsync(stop);   // es gibt nur eine Hilfsfigur
        try
        {
            var cam = await Task.Run(() =>
            {
                string k = Key(figure);
                if (_model == null || _modelKey != k) { var f = PoseData.Clone(figure); f.Joints.Clear(); f.Prop = new PropSettings(); _model = Scene.Build(f); _modelKey = k; }
                return prepare(_model);
            }, stop);
            var px = await view.RenderAsync(r => r.RenderImage([_model!], cam, Plain, w, h)).WaitAsync(stop);
            return await Task.Run(() =>
            {
                var jpg = Images.Encode(px, w, h, false, 88);
                if (file != null) try { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllBytes(file, jpg); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return jpg;
            }, stop);
        }
        finally { _one.Release(); }
    }

    /// <summary>Vorschaubild zu einer Vorlage, die gespeichert wird (PNG wie in den heutigen Programmen).</summary>
    public static byte[] ForSaving(SceneRenderer r, Mannequin m)
    {
        var sel = m.Selected; bool prop = m.PropSelected; m.Select(null); m.SelectProp(false);
        try { return Images.Encode(r.RenderImage([m], PoseCamera(m), Plain, PoseW, PoseH), PoseW, PoseH, true); }
        finally { m.Select(sel); m.SelectProp(prop); }
    }
}
