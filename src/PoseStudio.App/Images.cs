using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SkiaSharp;

namespace PoseStudio.App;

/// <summary>Bild im Speicher, Zeile 0 oben, 4 Byte je Punkt.</summary>
public sealed record Pixels(byte[] Data, int Width, int Height);

/// <summary>Bilder lesen und schreiben (Skia), auf PC und Tablet gleich.</summary>
public static class Images
{
    /// <summary>RGBA (nicht vormultipliziert) als PNG oder JPG.</summary>
    public static byte[] Encode(byte[] rgba, int w, int h, bool png, int quality = 95)
    {
        using var b = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, png ? SKAlphaType.Unpremul : SKAlphaType.Opaque));
        Marshal.Copy(rgba, 0, b.GetPixels(), w * h * 4);
        using var d = b.Encode(png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, quality) ?? throw new InvalidOperationException("Das Bild ließ sich nicht kodieren.");
        return d.ToArray();
    }

    /// <summary>Breite durch Höhe einer Bilddatei; liest nur den Dateikopf. null = kein lesbares Bild.</summary>
    public static double? AspectOf(string file)
    {
        if (!File.Exists(file)) return null;
        using var from = File.OpenRead(file); using var codec = SKCodec.Create(from); if (codec == null || codec.Info.Height < 1) return null;
        double a = (double)codec.Info.Width / codec.Info.Height;
        return codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom ? 1 / a : a;
    }

    /// <summary>Graustufen (1 Byte je Punkt) als PNG.</summary>
    public static byte[] EncodeGray(byte[] gray, int w, int h)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++) { px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = gray[i]; px[i * 4 + 3] = 255; }
        return Encode(px, w, h, true);
    }

    /// <summary>Bild lesen, nach EXIF aufrichten und auf maxSide begrenzen; bgra für die Erkennung, sonst RGBA für Texturen.</summary>
    public static Pixels Decode(byte[] file, int maxSide, bool bgra)
    {
        using var data = SKData.CreateCopy(file);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("Das Bildformat wird nicht unterstützt.");
        using var raw = SKBitmap.Decode(codec) ?? throw new InvalidDataException("Das Bild ist beschädigt.");
        var o = codec.EncodedOrigin;
        bool turned = o is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int fw = turned ? raw.Height : raw.Width, fh = turned ? raw.Width : raw.Height;
        double s = Math.Min(1, (double)maxSide / Math.Max(fw, fh));
        int w = Math.Max(1, (int)Math.Round(fw * s)), h = Math.Max(1, (int)Math.Round(fh * s));
        using var b = new SKBitmap(new SKImageInfo(w, h, bgra ? SKColorType.Bgra8888 : SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(b))
        {
            c.Clear(SKColors.Transparent);
            c.Scale((float)w / fw, (float)h / fh);
            float rw = raw.Width, rh = raw.Height;
            c.Concat(o switch
            {
                SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, rw, 0, 1, 0, 0, 0, 1), SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, rw, 0, -1, rh, 0, 0, 1),
                SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, rh, 0, 0, 1), SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightTop => new SKMatrix(0, -1, rh, 1, 0, 0, 0, 0, 1), SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, rh, -1, 0, rw, 0, 0, 1),
                SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, rw, 0, 0, 1), _ => SKMatrix.Identity,
            });
            using var img = SKImage.FromBitmap(raw);
            c.DrawImage(img, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        var px = new byte[w * h * 4];
        Marshal.Copy(b.GetPixels(), px, 0, px.Length);
        return new Pixels(px, w, h);
    }

    /// <summary>Ausschnitt (x, y, cw, ch) auf w × h skalieren; RGBA.</summary>
    public static byte[] Resize(Pixels p, int x, int y, int cw, int ch, int w, int h)
    {
        var info = new SKImageInfo(p.Width, p.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var from = SKImage.FromPixelCopy(info, p.Data);
        using var to = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(to)) c.DrawImage(from, new SKRect(x, y, x + cw, y + ch), new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), null);
        var px = new byte[w * h * 4]; Marshal.Copy(to.GetPixels(), px, 0, px.Length);
        return px;
    }

    /// <summary>Größe eines Bildes nach EXIF, ohne es ganz zu lesen.</summary>
    public static (int W, int H) SizeOf(byte[] file)
    {
        using var data = SKData.CreateCopy(file); using var c = SKCodec.Create(data) ?? throw new InvalidDataException("Das Bildformat wird nicht unterstützt.");
        return c.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom ? (c.Info.Height, c.Info.Width) : (c.Info.Width, c.Info.Height);
    }

    /// <summary>Gewähltes Bild in den Datenordner kopieren. So bleibt es auch am Tablet nach einem Neustart erreichbar.</summary>
    public static string Import(string dataFolder, byte[] file)
    {
        string dir = Path.Combine(dataFolder, "Bilder"); Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, Convert.ToHexString(SHA256.HashData(file))[..20] + ".bild");
        if (!File.Exists(path)) { File.WriteAllBytes(path + ".neu", file); File.Move(path + ".neu", path, true); }
        return path;
    }

    /// <summary>Kopien löschen, auf die nichts mehr verweist (beim Start).</summary>
    public static void Prune(string dataFolder, IEnumerable<string?> used)
    {
        string dir = Path.Combine(dataFolder, "Bilder");
        if (!Directory.Exists(dir)) return;
        var keep = used.Where(u => u != null).Select(u => Path.GetFileName(u!)).ToHashSet();
        foreach (var f in Directory.EnumerateFiles(dir, "*.bild"))
            if (!keep.Contains(Path.GetFileName(f))) try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
