using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PoseStudio.Swarm;

/// <summary>Fremdes Bild für den Bearbeiter vorbereiten: EXIF-Drehung anwenden und auf höchstens 2048 px lange Seite verkleinern.
/// Das Ergebnis liegt als Kopie im Temp-Ordner; das Original bleibt unangetastet.</summary>
public static class ForeignImage
{
    public const int MaxSide = 2048;

    /// <summary>Arbeitsordner für vorbereitete Bilder (Dateien älter als 2 Tage werden entfernt).</summary>
    internal static string WorkDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PoseStudio", "inpaint");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)))
            try { File.Delete(old); } catch { }
        return dir;
    }

    public static (string Path, string Note) Prepare(string file)
    {
        byte[] data = File.ReadAllBytes(file);
        var dec = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var frame = dec.Frames[0];
        int w = frame.PixelWidth, h = frame.PixelHeight;
        int rot = Rotation(frame.Metadata as BitmapMetadata);
        string dir = WorkDir();
        string ext = Path.GetExtension(file).ToLowerInvariant();
        bool jpg = ext is ".jpg" or ".jpeg";
        string stem = Path.GetFileNameWithoutExtension(file);
        if (rot == 0 && Math.Max(w, h) <= MaxSide && (jpg || ext == ".png")) return (file, "");

        BitmapSource src = frame;
        double f = Math.Min(1.0, MaxSide / (double)Math.Max(w, h));
        var tg = new TransformGroup();
        if (f < 1) tg.Children.Add(new ScaleTransform(f, f));
        if (rot != 0) tg.Children.Add(new RotateTransform(rot));
        if (tg.Children.Count > 0) src = new TransformedBitmap(src, tg);
        src = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);
        BitmapEncoder enc = jpg ? new JpegBitmapEncoder { QualityLevel = 95 } : new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        string path = Path.Combine(dir, $"{stem}-{DateTime.Now:HHmmss}{(jpg ? ".jpg" : ".png")}");
        using (var fs = File.Create(path)) enc.Save(fs);
        var notes = new List<string>();
        if (f < 1) notes.Add($"verkleinert von {w}×{h} auf {src.PixelWidth}×{src.PixelHeight}");
        if (rot != 0) notes.Add("Drehung aus dem Foto übernommen");
        return (path, string.Join(", ", notes));
    }

    /// <summary>Bild fürs Sprachmodell: gedreht, höchstens 1024 px lange Seite, JPEG ohne Metadaten (spart Übertragung und Kosten).</summary>
    public static byte[] ToJpeg(byte[] data)
    {
        var frame = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        return ToJpeg(frame, Rotation(frame.Metadata as BitmapMetadata));
    }

    public static byte[] ToJpeg(BitmapSource src, int rot, int max = 1024)
    {
        double f = Math.Min(1.0, max / (double)Math.Max(src.PixelWidth, src.PixelHeight));
        var tg = new TransformGroup();
        tg.Children.Add(new ScaleTransform(f, f)); tg.Children.Add(new RotateTransform(rot));
        var enc = new JpegBitmapEncoder { QualityLevel = 90 };
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(new TransformedBitmap(src, tg), PixelFormats.Bgr24, null, 0)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static int Rotation(BitmapMetadata? m)
    {
        try
        {
            object? o = m?.GetQuery("/app1/ifd/{ushort=274}");
            return Convert.ToInt32(o ?? 1) switch { 6 => 90, 3 => 180, 8 => 270, _ => 0 };
        }
        catch { return 0; }
    }
}
