using Android.Content;
using Android.Graphics;
using AUri = Android.Net.Uri;

namespace PoseStudio.Mobile;

/// <summary>Bilder aus der Galerie laden: verkleinert, nach EXIF aufgerichtet, als BGRA- oder RGBA-Bytes.
/// Wichtig: Pixel über GetPixels(int[]) lesen – CopyPixelsToBuffer(ByteBuffer.Wrap(byte[])) schreibt unter .NET für
/// Android in eine Java-Kopie und lässt das .NET-Array leer (schwarzes Bild).</summary>
public static class ImageLoader
{
    /// <summary>Bild laden; Rückgabe BGRA (Zeile 0 oben).</summary>
    public static (byte[] Bgra, int W, int H) LoadBgra(Context c, AUri uri, int maxSide)
    {
        var cr = c.ContentResolver!;
        var opt = new BitmapFactory.Options { InJustDecodeBounds = true };
        using (var s0 = cr.OpenInputStream(uri)) BitmapFactory.DecodeStream(s0, null, opt);
        int sample = 1;
        while (Math.Max(opt.OutWidth, opt.OutHeight) / sample > maxSide) sample *= 2;
        Bitmap bmp;
        using (var s1 = cr.OpenInputStream(uri))
            bmp = BitmapFactory.DecodeStream(s1, null, new BitmapFactory.Options { InSampleSize = sample, InPreferredConfig = Bitmap.Config.Argb8888 })
                  ?? throw new IOException("Bild nicht lesbar");
        // Handyfotos liegen oft gedreht in der Datei (EXIF-Ausrichtung)
        int rot = 0;
        try
        {
            using var s2 = cr.OpenInputStream(uri)!;
            var exif = new Android.Media.ExifInterface(s2);
            rot = exif.GetAttributeInt(Android.Media.ExifInterface.TagOrientation, 1) switch { 6 => 90, 3 => 180, 8 => 270, _ => 0 };
        }
        catch { }
        if (rot != 0)
        {
            var m = new Matrix(); m.PostRotate(rot);
            var r = Bitmap.CreateBitmap(bmp, 0, 0, bmp.Width, bmp.Height, m, true)!;
            bmp.Dispose(); bmp = r;
        }
        using (bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            var argb = new int[w * h];
            bmp.GetPixels(argb, 0, w, 0, 0, w, h);
            var px = new byte[w * h * 4];
            Buffer.BlockCopy(argb, 0, px, 0, px.Length);   // 0xAARRGGBB im Speicher (little endian) = B, G, R, A
            return (px, w, h);
        }
    }

    /// <summary>Bild laden; Rückgabe RGBA (für Texturen).</summary>
    public static (byte[] Rgba, int W, int H) LoadRgba(Context c, AUri uri, int maxSide)
    {
        var (px, w, h) = LoadBgra(c, uri, maxSide);
        for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
        return (px, w, h);
    }
}
