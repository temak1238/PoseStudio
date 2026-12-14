using PoseStudio.Geometry;
using PoseStudio.Model;

namespace PoseStudio.Rendering;

/// <summary>Ansicht einer Figur von der Kamera aus als Danbooru-Tag (für Character Sheets): zeigt die Brust zur Kamera, weg oder seitlich.</summary>
public static class ViewTags
{
    public const string Front = "facing viewer", Side = "from side", Behind = "from behind";

    public static string Of(Mannequin f, OrbitCamera cam)
    {
        var w = f.ChestWorld;
        var o = w.Transform(new Point3D(0, 0, 0));
        var fwd = w.Transform(new Point3D(0, 0, 1)) - o;
        var toCam = cam.Position - f.PelvisWorld;
        fwd = new Vector3D(fwd.X, 0, fwd.Z); toCam = new Vector3D(toCam.X, 0, toCam.Z);
        if (fwd.Length < 1e-6 || toCam.Length < 1e-6) return "";
        double d = Vector3D.DotProduct(fwd, toCam) / (fwd.Length * toCam.Length);
        return d > 0.5 ? Front : d < -0.5 ? Behind : Side;
    }

    public static List<string> Of(IEnumerable<Mannequin> figures, OrbitCamera cam) => figures.Select(f => Of(f, cam)).ToList();
}
