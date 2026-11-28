namespace PoseStudio.Swarm;

/// <summary>Eigenes Init-Bild ins Ausgabeformat bringen: das Format bleibt immer das von Pose Studio (Szene/Vorlage).
/// Kleine Abweichungen werden nur skaliert (leichte Streckung fällt beim Init Image nicht auf), größere mittig zugeschnitten.</summary>
public static class InitFit
{
    /// <summary>Bis zu dieser relativen Abweichung des Seitenverhältnisses wird gestreckt statt beschnitten.</summary>
    public const double StretchTolerance = 0.10;

    /// <summary>Ausschnitt des Bildes (iw×ih), der auf w×h skaliert wird.</summary>
    public static (int X, int Y, int W, int H) Crop(int iw, int ih, int w, int h)
    {
        double ia = (double)iw / ih, ta = (double)w / h;
        if (Math.Abs(ia / ta - 1) <= StretchTolerance) return (0, 0, iw, ih);
        int cw = iw, ch = ih;
        if (ia > ta) cw = Math.Max(1, (int)Math.Round(ih * ta)); else ch = Math.Max(1, (int)Math.Round(iw / ta));
        return ((iw - cw) / 2, (ih - ch) / 2, cw, ch);
    }

    /// <summary>Hinweis zur Vorschau: wie gut das Bild ins Ausgabeformat passt.</summary>
    public static string Describe(int iw, int ih, int w, int h)
    {
        var (_, _, cw, ch) = Crop(iw, ih, w, h);
        double lost = 1 - (double)cw * ch / ((double)iw * ih);
        string fmt = $"Ausgabe {w}×{h}";
        if (lost <= 0) return Math.Abs((double)iw / ih / ((double)w / h) - 1) < 0.005 ? $"{fmt} – passt genau." : $"{fmt} – passt fast, wird leicht angepasst.";
        string side = (double)iw / ih > (double)w / h ? "links und rechts" : "oben und unten";
        return $"{fmt} – anderes Format, {lost * 100:0} % werden {side} abgeschnitten.";
    }
}
