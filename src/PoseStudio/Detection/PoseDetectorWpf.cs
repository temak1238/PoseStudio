using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PoseStudio.Detection;

/// <summary>Posenerkennung mit WPF-Bildern (die Erkennung selbst liegt im Kern und arbeitet auf BGRA-Bytes).</summary>
public static class PoseDetectorWpf
{
    private static (byte[] Bgra, int W, int H) Pixels(BitmapSource src)
    {
        var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var px = new byte[w * h * 4];
        conv.CopyPixels(px, w * 4, 0);
        return (px, w, h);
    }

    public static DetectedPose? Detect(this PoseDetector d, BitmapSource image)
    {
        var (px, w, h) = Pixels(image);
        return d.Detect(px, w, h);
    }

    public static List<WholeBodyPose> DetectAll(this PoseDetector d, BitmapSource image)
    {
        var (px, w, h) = Pixels(image);
        return d.DetectAll(px, w, h);
    }
}
