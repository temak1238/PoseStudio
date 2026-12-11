using System.Collections.ObjectModel;
using System.Globalization;

namespace PoseStudio.Geometry;

// Schlanke, plattformunabhängige Nachbildung der benötigten WPF-3D-Typen (System.Windows.Media.Media3D).
// Gleiche Namen, gleiche Rechenregeln (Zeilenvektoren: p' = p · M, Rotate/Scale/Translate/Append hängen rechts an),
// damit der Figuren-Code unverändert auf Windows (WPF) und Android (OpenGL) läuft.

/// <summary>Punkt im Raum.</summary>
public struct Point3D : IEquatable<Point3D>
{
    public double X, Y, Z;
    public Point3D(double x, double y, double z) { X = x; Y = y; Z = z; }

    public static Point3D operator +(Point3D p, Vector3D v) => new(p.X + v.X, p.Y + v.Y, p.Z + v.Z);
    public static Point3D operator -(Point3D p, Vector3D v) => new(p.X - v.X, p.Y - v.Y, p.Z - v.Z);
    public static Vector3D operator -(Point3D a, Point3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Point3D operator *(Point3D p, Matrix3D m) => m.Transform(p);
    public static explicit operator Vector3D(Point3D p) => new(p.X, p.Y, p.Z);
    public static bool operator ==(Point3D a, Point3D b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;
    public static bool operator !=(Point3D a, Point3D b) => !(a == b);
    public bool Equals(Point3D o) => this == o;
    public override bool Equals(object? obj) => obj is Point3D p && this == p;
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{X},{Y},{Z}");
}

/// <summary>Richtung/Verschiebung im Raum.</summary>
public struct Vector3D : IEquatable<Vector3D>
{
    public double X, Y, Z;
    public Vector3D(double x, double y, double z) { X = x; Y = y; Z = z; }

    public readonly double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public readonly double LengthSquared => X * X + Y * Y + Z * Z;

    /// <summary>Auf Länge 1 bringen (wie WPF: Nullvektor ergibt NaN).</summary>
    public void Normalize()
    {
        // wie WPF: erst durch den größten Betrag teilen (genauer bei sehr kleinen/großen Werten)
        double m = Math.Max(Math.Abs(X), Math.Max(Math.Abs(Y), Math.Abs(Z)));
        X /= m; Y /= m; Z /= m;
        double l = Math.Sqrt(X * X + Y * Y + Z * Z);
        X /= l; Y /= l; Z /= l;
    }

    public void Negate() { X = -X; Y = -Y; Z = -Z; }

    public static double DotProduct(Vector3D a, Vector3D b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vector3D CrossProduct(Vector3D a, Vector3D b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static double AngleBetween(Vector3D a, Vector3D b)
    {
        a.Normalize(); b.Normalize();
        double d = DotProduct(a, b);
        double r = d < 0 ? Math.PI - 2 * Math.Asin((-a - b).Length / 2) : 2 * Math.Asin((a - b).Length / 2);
        return r * 180 / Math.PI;
    }

    public static Vector3D operator +(Vector3D a, Vector3D b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3D operator -(Vector3D a, Vector3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3D operator -(Vector3D a) => new(-a.X, -a.Y, -a.Z);
    public static Vector3D operator *(Vector3D a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public static Vector3D operator *(double k, Vector3D a) => new(a.X * k, a.Y * k, a.Z * k);
    public static Vector3D operator /(Vector3D a, double k) => new(a.X / k, a.Y / k, a.Z / k);
    public static Point3D operator +(Vector3D v, Point3D p) => new(p.X + v.X, p.Y + v.Y, p.Z + v.Z);
    public static Vector3D operator *(Vector3D v, Matrix3D m) => m.Transform(v);
    public static explicit operator Point3D(Vector3D v) => new(v.X, v.Y, v.Z);
    public static bool operator ==(Vector3D a, Vector3D b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;
    public static bool operator !=(Vector3D a, Vector3D b) => !(a == b);
    public bool Equals(Vector3D o) => this == o;
    public override bool Equals(object? obj) => obj is Vector3D v && this == v;
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{X},{Y},{Z}");
}

/// <summary>Punkt in der Ebene (Texturkoordinaten).</summary>
public struct Point : IEquatable<Point>
{
    public double X, Y;
    public Point(double x, double y) { X = x; Y = y; }
    public bool Equals(Point o) => X == o.X && Y == o.Y;
    public override bool Equals(object? obj) => obj is Point p && Equals(p);
    public override int GetHashCode() => HashCode.Combine(X, Y);
    public static bool operator ==(Point a, Point b) => a.Equals(b);
    public static bool operator !=(Point a, Point b) => !a.Equals(b);
}

/// <summary>Drehung (Einheits-Quaternion). Konstruktor wie WPF: Achse + Winkel in Grad.</summary>
public struct Quaternion
{
    public double X, Y, Z, W;
    public Quaternion(double x, double y, double z, double w) { X = x; Y = y; Z = z; W = w; }

    public Quaternion(Vector3D axis, double angleInDegrees)
    {
        double len = axis.Length;
        if (len == 0 || double.IsNaN(len)) throw new InvalidOperationException("Drehachse hat die Länge 0");
        angleInDegrees %= 360;
        double half = angleInDegrees * (Math.PI / 180) * 0.5;
        var a = axis / len;
        double s = Math.Sin(half);
        X = a.X * s; Y = a.Y * s; Z = a.Z * s; W = Math.Cos(half);
    }

    public static Quaternion Identity => new(0, 0, 0, 1);
}

/// <summary>4×4-Matrix für Zeilenvektoren (p' = p · M), Verschiebung in OffsetX/Y/Z – wie WPF Matrix3D.</summary>
public struct Matrix3D
{
    public double M11, M12, M13, M14, M21, M22, M23, M24, M31, M32, M33, M34, OffsetX, OffsetY, OffsetZ, M44;

    public Matrix3D(double m11, double m12, double m13, double m14, double m21, double m22, double m23, double m24,
                    double m31, double m32, double m33, double m34, double offsetX, double offsetY, double offsetZ, double m44)
    {
        M11 = m11; M12 = m12; M13 = m13; M14 = m14; M21 = m21; M22 = m22; M23 = m23; M24 = m24;
        M31 = m31; M32 = m32; M33 = m33; M34 = m34; OffsetX = offsetX; OffsetY = offsetY; OffsetZ = offsetZ; M44 = m44;
    }

    public static Matrix3D Identity => new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);

    public readonly bool IsIdentity =>
        M11 == 1 && M12 == 0 && M13 == 0 && M14 == 0 && M21 == 0 && M22 == 1 && M23 == 0 && M24 == 0 &&
        M31 == 0 && M32 == 0 && M33 == 1 && M34 == 0 && OffsetX == 0 && OffsetY == 0 && OffsetZ == 0 && M44 == 1;

    public readonly bool IsAffine => M14 == 0 && M24 == 0 && M34 == 0 && M44 == 1;

    public static Matrix3D operator *(Matrix3D a, Matrix3D b) => new(
        a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31 + a.M14 * b.OffsetX,
        a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32 + a.M14 * b.OffsetY,
        a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33 + a.M14 * b.OffsetZ,
        a.M11 * b.M14 + a.M12 * b.M24 + a.M13 * b.M34 + a.M14 * b.M44,
        a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31 + a.M24 * b.OffsetX,
        a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32 + a.M24 * b.OffsetY,
        a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33 + a.M24 * b.OffsetZ,
        a.M21 * b.M14 + a.M22 * b.M24 + a.M23 * b.M34 + a.M24 * b.M44,
        a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31 + a.M34 * b.OffsetX,
        a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32 + a.M34 * b.OffsetY,
        a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33 + a.M34 * b.OffsetZ,
        a.M31 * b.M14 + a.M32 * b.M24 + a.M33 * b.M34 + a.M34 * b.M44,
        a.OffsetX * b.M11 + a.OffsetY * b.M21 + a.OffsetZ * b.M31 + a.M44 * b.OffsetX,
        a.OffsetX * b.M12 + a.OffsetY * b.M22 + a.OffsetZ * b.M32 + a.M44 * b.OffsetY,
        a.OffsetX * b.M13 + a.OffsetY * b.M23 + a.OffsetZ * b.M33 + a.M44 * b.OffsetZ,
        a.OffsetX * b.M14 + a.OffsetY * b.M24 + a.OffsetZ * b.M34 + a.M44 * b.M44);

    public static Matrix3D Multiply(Matrix3D a, Matrix3D b) => a * b;

    public void Append(Matrix3D m) => this = this * m;
    public void Prepend(Matrix3D m) => this = m * this;

    public void Rotate(Quaternion q) => this = this * RotationMatrix(q);
    public void RotatePrepend(Quaternion q) => this = RotationMatrix(q) * this;
    public void Scale(Vector3D s) => this = this * new Matrix3D(s.X, 0, 0, 0, 0, s.Y, 0, 0, 0, 0, s.Z, 0, 0, 0, 0, 1);
    public void ScalePrepend(Vector3D s) => this = new Matrix3D(s.X, 0, 0, 0, 0, s.Y, 0, 0, 0, 0, s.Z, 0, 0, 0, 0, 1) * this;
    public void Translate(Vector3D t) => this = this * new Matrix3D(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, t.X, t.Y, t.Z, 1);
    public void TranslatePrepend(Vector3D t) => this = new Matrix3D(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, t.X, t.Y, t.Z, 1) * this;

    /// <summary>Drehmatrix aus einer Quaternion (gleiche Formel wie WPF).</summary>
    public static Matrix3D RotationMatrix(Quaternion q)
    {
        double x2 = q.X + q.X, y2 = q.Y + q.Y, z2 = q.Z + q.Z;
        double xx = q.X * x2, xy = q.X * y2, xz = q.X * z2, yy = q.Y * y2, yz = q.Y * z2, zz = q.Z * z2;
        double wx = q.W * x2, wy = q.W * y2, wz = q.W * z2;
        return new Matrix3D(
            1 - (yy + zz), xy + wz, xz - wy, 0,
            xy - wz, 1 - (xx + zz), yz + wx, 0,
            xz + wy, yz - wx, 1 - (xx + yy), 0,
            0, 0, 0, 1);
    }

    public readonly Point3D Transform(Point3D p)
    {
        double x = p.X * M11 + p.Y * M21 + p.Z * M31 + OffsetX;
        double y = p.X * M12 + p.Y * M22 + p.Z * M32 + OffsetY;
        double z = p.X * M13 + p.Y * M23 + p.Z * M33 + OffsetZ;
        if (!IsAffine)
        {
            double w = p.X * M14 + p.Y * M24 + p.Z * M34 + M44;
            x /= w; y /= w; z /= w;
        }
        return new Point3D(x, y, z);
    }

    public readonly Vector3D Transform(Vector3D v) =>
        new(v.X * M11 + v.Y * M21 + v.Z * M31, v.X * M12 + v.Y * M22 + v.Z * M32, v.X * M13 + v.Y * M23 + v.Z * M33);

    public readonly double Determinant
    {
        get
        {
            double[] m = ToArray();
            return Det4(m);
        }
    }

    public readonly bool HasInverse => Math.Abs(Determinant) >= 10 * 2.2204460492503131e-016; // wie WPF DoubleUtil.IsZero

    /// <summary>Umkehrmatrix (wie WPF: Fehler, wenn nicht umkehrbar).</summary>
    public void Invert()
    {
        double[] m = ToArray();
        var inv = new double[16];
        inv[0] = m[5] * m[10] * m[15] - m[5] * m[11] * m[14] - m[9] * m[6] * m[15] + m[9] * m[7] * m[14] + m[13] * m[6] * m[11] - m[13] * m[7] * m[10];
        inv[4] = -m[4] * m[10] * m[15] + m[4] * m[11] * m[14] + m[8] * m[6] * m[15] - m[8] * m[7] * m[14] - m[12] * m[6] * m[11] + m[12] * m[7] * m[10];
        inv[8] = m[4] * m[9] * m[15] - m[4] * m[11] * m[13] - m[8] * m[5] * m[15] + m[8] * m[7] * m[13] + m[12] * m[5] * m[11] - m[12] * m[7] * m[9];
        inv[12] = -m[4] * m[9] * m[14] + m[4] * m[10] * m[13] + m[8] * m[5] * m[14] - m[8] * m[6] * m[13] - m[12] * m[5] * m[10] + m[12] * m[6] * m[9];
        inv[1] = -m[1] * m[10] * m[15] + m[1] * m[11] * m[14] + m[9] * m[2] * m[15] - m[9] * m[3] * m[14] - m[13] * m[2] * m[11] + m[13] * m[3] * m[10];
        inv[5] = m[0] * m[10] * m[15] - m[0] * m[11] * m[14] - m[8] * m[2] * m[15] + m[8] * m[3] * m[14] + m[12] * m[2] * m[11] - m[12] * m[3] * m[10];
        inv[9] = -m[0] * m[9] * m[15] + m[0] * m[11] * m[13] + m[8] * m[1] * m[15] - m[8] * m[3] * m[13] - m[12] * m[1] * m[11] + m[12] * m[3] * m[9];
        inv[13] = m[0] * m[9] * m[14] - m[0] * m[10] * m[13] - m[8] * m[1] * m[14] + m[8] * m[2] * m[13] + m[12] * m[1] * m[10] - m[12] * m[2] * m[9];
        inv[2] = m[1] * m[6] * m[15] - m[1] * m[7] * m[14] - m[5] * m[2] * m[15] + m[5] * m[3] * m[14] + m[13] * m[2] * m[7] - m[13] * m[3] * m[6];
        inv[6] = -m[0] * m[6] * m[15] + m[0] * m[7] * m[14] + m[4] * m[2] * m[15] - m[4] * m[3] * m[14] - m[12] * m[2] * m[7] + m[12] * m[3] * m[6];
        inv[10] = m[0] * m[5] * m[15] - m[0] * m[7] * m[13] - m[4] * m[1] * m[15] + m[4] * m[3] * m[13] + m[12] * m[1] * m[7] - m[12] * m[3] * m[5];
        inv[14] = -m[0] * m[5] * m[14] + m[0] * m[6] * m[13] + m[4] * m[1] * m[14] - m[4] * m[2] * m[13] - m[12] * m[1] * m[6] + m[12] * m[2] * m[5];
        inv[3] = -m[1] * m[6] * m[11] + m[1] * m[7] * m[10] + m[5] * m[2] * m[11] - m[5] * m[3] * m[10] - m[9] * m[2] * m[7] + m[9] * m[3] * m[6];
        inv[7] = m[0] * m[6] * m[11] - m[0] * m[7] * m[10] - m[4] * m[2] * m[11] + m[4] * m[3] * m[10] + m[8] * m[2] * m[7] - m[8] * m[3] * m[6];
        inv[11] = -m[0] * m[5] * m[11] + m[0] * m[7] * m[9] + m[4] * m[1] * m[11] - m[4] * m[3] * m[9] - m[8] * m[1] * m[7] + m[8] * m[3] * m[5];
        inv[15] = m[0] * m[5] * m[10] - m[0] * m[6] * m[9] - m[4] * m[1] * m[10] + m[4] * m[2] * m[9] + m[8] * m[1] * m[6] - m[8] * m[2] * m[5];
        double det = m[0] * inv[0] + m[1] * inv[4] + m[2] * inv[8] + m[3] * inv[12];
        if (Math.Abs(det) < 10 * 2.2204460492503131e-016) throw new InvalidOperationException("Matrix ist nicht umkehrbar");
        for (int i = 0; i < 16; i++) inv[i] /= det;
        this = FromArray(inv);
    }

    private readonly double[] ToArray() => new[] { M11, M12, M13, M14, M21, M22, M23, M24, M31, M32, M33, M34, OffsetX, OffsetY, OffsetZ, M44 };
    private static Matrix3D FromArray(double[] a) => new(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11], a[12], a[13], a[14], a[15]);

    private static double Det4(double[] m) =>
        m[0] * (m[5] * (m[10] * m[15] - m[11] * m[14]) - m[6] * (m[9] * m[15] - m[11] * m[13]) + m[7] * (m[9] * m[14] - m[10] * m[13]))
        - m[1] * (m[4] * (m[10] * m[15] - m[11] * m[14]) - m[6] * (m[8] * m[15] - m[11] * m[12]) + m[7] * (m[8] * m[14] - m[10] * m[12]))
        + m[2] * (m[4] * (m[9] * m[15] - m[11] * m[13]) - m[5] * (m[8] * m[15] - m[11] * m[12]) + m[7] * (m[8] * m[13] - m[9] * m[12]))
        - m[3] * (m[4] * (m[9] * m[14] - m[10] * m[13]) - m[5] * (m[8] * m[14] - m[10] * m[12]) + m[6] * (m[8] * m[13] - m[9] * m[12]));
}

/// <summary>Achsparalleler Quader (Bounds eines Netzes).</summary>
public struct Rect3D
{
    public double X, Y, Z, SizeX, SizeY, SizeZ;
    public Rect3D(double x, double y, double z, double sx, double sy, double sz) { X = x; Y = y; Z = z; SizeX = sx; SizeY = sy; SizeZ = sz; }
    public bool IsEmpty { get; private init; }
    public static Rect3D Empty => new() { IsEmpty = true };
}

/// <summary>Farbe (8 Bit je Kanal) – wie WPF Color.</summary>
public struct Color : IEquatable<Color>
{
    public byte A, R, G, B;
    public static Color FromRgb(byte r, byte g, byte b) => new() { A = 255, R = r, G = g, B = b };
    public static Color FromArgb(byte a, byte r, byte g, byte b) => new() { A = a, R = r, G = g, B = b };

    /// <summary>„#RRGGBB“ oder „#AARRGGBB“ (wie WPF ColorConverter für Hex-Werte).</summary>
    public static bool TryParse(string? s, out Color c)
    {
        c = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim().TrimStart('#');
        if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        if (s.Length == 6) { c = FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v); return true; }
        if (s.Length == 8) { c = FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v); return true; }
        return false;
    }

    public static Color Parse(string s, Color fallback) => TryParse(s, out var c) ? c : fallback;

    public bool Equals(Color o) => A == o.A && R == o.R && G == o.G && B == o.B;
    public override bool Equals(object? obj) => obj is Color c && Equals(c);
    public override int GetHashCode() => HashCode.Combine(A, R, G, B);
    public static bool operator ==(Color a, Color b) => a.Equals(b);
    public static bool operator !=(Color a, Color b) => !a.Equals(b);
    public override string ToString() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
}

public static class Colors
{
    public static Color Black => Color.FromRgb(0, 0, 0);
    public static Color White => Color.FromRgb(255, 255, 255);
    public static Color Gray => Color.FromRgb(0x80, 0x80, 0x80);
}

/// <summary>Liste mit Änderungszähler (die Darstellung erkennt daran, ob sie neu abgleichen muss).</summary>
public class TrackedCollection<T> : Collection<T>
{
    public TrackedCollection() { }
    public TrackedCollection(int capacity) : base(new List<T>(capacity)) { }
    public TrackedCollection(IEnumerable<T> items) : base(new List<T>(items)) { }
    public int Version { get; private set; }
    protected override void InsertItem(int index, T item) { base.InsertItem(index, item); Version++; }
    protected override void SetItem(int index, T item) { base.SetItem(index, item); Version++; }
    protected override void RemoveItem(int index) { base.RemoveItem(index); Version++; }
    protected override void ClearItems() { base.ClearItems(); Version++; }
    /// <summary>Ohne Bedeutung (WPF-Kompatibilität).</summary>
    public void Freeze() { }
}

public sealed class Point3DCollection : TrackedCollection<Point3D>
{
    public Point3DCollection() { }
    public Point3DCollection(int capacity) : base(capacity) { }
    public Point3DCollection(IEnumerable<Point3D> items) : base(items) { }
}

public sealed class Vector3DCollection : TrackedCollection<Vector3D>
{
    public Vector3DCollection() { }
    public Vector3DCollection(int capacity) : base(capacity) { }
    public Vector3DCollection(IEnumerable<Vector3D> items) : base(items) { }
}

public sealed class PointCollection : TrackedCollection<Point>
{
    public PointCollection() { }
    public PointCollection(int capacity) : base(capacity) { }
    public PointCollection(IEnumerable<Point> items) : base(items) { }
}

public sealed class Int32Collection : TrackedCollection<int>
{
    public Int32Collection() { }
    public Int32Collection(int capacity) : base(capacity) { }
    public Int32Collection(IEnumerable<int> items) : base(items) { }
}

/// <summary>Dreiecksnetz – wie WPF MeshGeometry3D, mit Änderungszählern für die Darstellung.</summary>
public sealed class MeshGeometry3D
{
    private Point3DCollection _pos = new();
    private Vector3DCollection _nrm = new();
    private PointCollection _tex = new();
    private Int32Collection _tri = new();
    private int _rPos, _rNrm, _rTex, _rTri;

    public Point3DCollection Positions { get => _pos; set { _pos = value ?? new(); _rPos++; } }
    public Vector3DCollection Normals { get => _nrm; set { _nrm = value ?? new(); _rNrm++; } }
    public PointCollection TextureCoordinates { get => _tex; set { _tex = value ?? new(); _rTex++; } }
    public Int32Collection TriangleIndices { get => _tri; set { _tri = value ?? new(); _rTri++; } }

    /// <summary>Änderungszähler von Punkten und Normalen.</summary>
    public long ShapeVersion => ((long)_rPos << 40) + ((long)_rNrm << 20) + _pos.Version * 3L + _nrm.Version;
    /// <summary>Änderungszähler der Dreiecke.</summary>
    public long IndexVersion => ((long)_rTri << 32) + _tri.Version;
    /// <summary>Änderungszähler der Texturkoordinaten (Eigenschatten).</summary>
    public long TexVersion => ((long)_rTex << 32) + _tex.Version;

    public Rect3D Bounds
    {
        get
        {
            if (_pos.Count == 0) return Rect3D.Empty;
            double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
            foreach (var p in _pos)
            {
                if (p.X < x0) x0 = p.X; if (p.Y < y0) y0 = p.Y; if (p.Z < z0) z0 = p.Z;
                if (p.X > x1) x1 = p.X; if (p.Y > y1) y1 = p.Y; if (p.Z > z1) z1 = p.Z;
            }
            return new Rect3D(x0, y0, z0, x1 - x0, y1 - y0, z1 - z0);
        }
    }

    public MeshGeometry3D Clone() => new()
    {
        Positions = new Point3DCollection(_pos), Normals = new Vector3DCollection(_nrm),
        TextureCoordinates = new PointCollection(_tex), TriangleIndices = new Int32Collection(_tri)
    };

    public MeshGeometry3D CloneCurrentValue() => Clone();

    /// <summary>Ohne Bedeutung (WPF-Kompatibilität).</summary>
    public void Freeze() { }
    public bool IsFrozen => false;
}
