using W = System.Windows.Media.Media3D;
using G = PoseStudio.Geometry;

namespace PoseStudio.Rendering;

/// <summary>Umrechnung zwischen den Geometrietypen des Kerns (PoseStudio.Geometry) und WPF.</summary>
public static class WpfConvert
{
    public static W.Point3D ToWpf(this G.Point3D p) => new(p.X, p.Y, p.Z);
    public static W.Vector3D ToWpf(this G.Vector3D v) => new(v.X, v.Y, v.Z);
    public static G.Point3D ToCore(this W.Point3D p) => new(p.X, p.Y, p.Z);
    public static G.Vector3D ToCore(this W.Vector3D v) => new(v.X, v.Y, v.Z);

    public static W.Matrix3D ToWpf(this G.Matrix3D m) => new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34, m.OffsetX, m.OffsetY, m.OffsetZ, m.M44);
    public static G.Matrix3D ToCore(this W.Matrix3D m) => new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34, m.OffsetX, m.OffsetY, m.OffsetZ, m.M44);

    public static System.Windows.Media.Color ToWpf(this G.Color c) => System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B);
    public static G.Color ToCore(this System.Windows.Media.Color c) => G.Color.FromArgb(c.A, c.R, c.G, c.B);

    public static System.Windows.Point ToWpf(this G.Point p) => new(p.X, p.Y);

    public static W.Point3DCollection ToWpf(this G.Point3DCollection c)
    {
        var r = new W.Point3DCollection(c.Count);
        foreach (var p in c) r.Add(new W.Point3D(p.X, p.Y, p.Z));
        return r;
    }

    public static W.Vector3DCollection ToWpf(this G.Vector3DCollection c)
    {
        var r = new W.Vector3DCollection(c.Count);
        foreach (var v in c) r.Add(new W.Vector3D(v.X, v.Y, v.Z));
        return r;
    }

    public static System.Windows.Media.PointCollection ToWpf(this G.PointCollection c)
    {
        var r = new System.Windows.Media.PointCollection(c.Count);
        foreach (var p in c) r.Add(new System.Windows.Point(p.X, p.Y));
        return r;
    }

    public static System.Windows.Media.Int32Collection ToWpf(this G.Int32Collection c)
    {
        var r = new System.Windows.Media.Int32Collection(c.Count);
        foreach (var i in c) r.Add(i);
        return r;
    }

    /// <summary>Neues WPF-Netz mit denselben Daten.</summary>
    public static W.MeshGeometry3D ToWpf(this G.MeshGeometry3D m) => new()
    {
        Positions = m.Positions.ToWpf(), Normals = m.Normals.ToWpf(),
        TextureCoordinates = m.TextureCoordinates.ToWpf(), TriangleIndices = m.TriangleIndices.ToWpf()
    };

    /// <summary>Kern-Netz aus einem WPF-Netz (z. B. für Kulissen).</summary>
    public static G.MeshGeometry3D ToCore(this W.MeshGeometry3D m)
    {
        var r = new G.MeshGeometry3D();
        foreach (var p in m.Positions) r.Positions.Add(p.ToCore());
        foreach (var n in m.Normals) r.Normals.Add(n.ToCore());
        foreach (var t in m.TextureCoordinates) r.TextureCoordinates.Add(new G.Point(t.X, t.Y));
        foreach (var i in m.TriangleIndices) r.TriangleIndices.Add(i);
        return r;
    }
}
