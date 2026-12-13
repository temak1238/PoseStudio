using ABitmap = Android.Graphics.Bitmap;
using ABitmapFactory = Android.Graphics.BitmapFactory;
using AExif = Android.Media.ExifInterface;

namespace PoseStudio.Tablet;

/// <summary>Fremdes Bild für den Bearbeiter vorbereiten: EXIF-Drehung anwenden (Handyfotos liegen sonst quer) und auf höchstens
/// 2048 px lange Seite verkleinern. SwarmUI rechnet ohnehin nur den Ausschnitt um die Maske, größere Bilder kosten nur Übertragung.</summary>
public static class ForeignImage
{
    public const int MaxSide = 2048;

    /// <summary>Schreibt das Bild in den Cache und gibt Pfad und Hinweis (verkleinert/gedreht) zurück.</summary>
    public static (string Path, string Note) Prepare(byte[] data, string name)
    {
        string dir = System.IO.Path.Combine(FileSystem.CacheDirectory, "inpaint");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)))
            try { File.Delete(old); } catch { }
        string stem = System.IO.Path.GetFileNameWithoutExtension(name);
        if (stem == "") stem = "bild";

        var bounds = new ABitmapFactory.Options { InJustDecodeBounds = true };
        ABitmapFactory.DecodeByteArray(data, 0, data.Length, bounds);
        int w = bounds.OutWidth, h = bounds.OutHeight;
        if (w <= 0 || h <= 0) throw new InvalidOperationException("Das Bild lässt sich nicht lesen.");
        int rot = Rotation(data);
        bool jpg = (bounds.OutMimeType ?? "").Contains("jpeg");

        if (rot == 0 && Math.Max(w, h) <= MaxSide)
        {
            string same = System.IO.Path.Combine(dir, $"{stem}-{DateTime.Now:HHmmss}{(jpg ? ".jpg" : ".png")}");
            if (jpg || (bounds.OutMimeType ?? "").Contains("png")) { File.WriteAllBytes(same, data); return (same, ""); }
        }

        int sample = 1;
        while (Math.Max(w, h) / (sample * 2) >= MaxSide) sample *= 2;
        using var raw = ABitmapFactory.DecodeByteArray(data, 0, data.Length, new ABitmapFactory.Options { InSampleSize = sample })
                        ?? throw new InvalidOperationException("Das Bild lässt sich nicht lesen.");
        float f = Math.Min(1f, MaxSide / (float)Math.Max(raw.Width, raw.Height));
        var m = new Android.Graphics.Matrix();
        if (f < 1) m.PostScale(f, f);
        if (rot != 0) m.PostRotate(rot);
        using var outBmp = ABitmap.CreateBitmap(raw, 0, 0, raw.Width, raw.Height, m, true)!;
        string path = System.IO.Path.Combine(dir, $"{stem}-{DateTime.Now:HHmmss}{(jpg ? ".jpg" : ".png")}");
        using (var fs = File.Create(path))
            outBmp.Compress(jpg ? ABitmap.CompressFormat.Jpeg! : ABitmap.CompressFormat.Png!, jpg ? 95 : 100, fs);
        var notes = new List<string>();
        if (Math.Max(w, h) > MaxSide) notes.Add($"verkleinert von {w}×{h} auf {outBmp.Width}×{outBmp.Height}");
        if (rot != 0) notes.Add("Drehung aus dem Foto übernommen");
        return (path, string.Join(", ", notes));
    }

    private static int Rotation(byte[] data)
    {
        try
        {
            using var ms = new MemoryStream(data);
            var exif = new AExif(ms);
            return exif.GetAttributeInt(AExif.TagOrientation, 1) switch { 6 => 90, 3 => 180, 8 => 270, _ => 0 };
        }
        catch { return 0; }
    }
}
