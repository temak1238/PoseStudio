namespace PoseStudio.Swarm;

/// <summary>Bild erweitern (Outpaint): Leinwand auf ein anderes Seitenverhältnis vergrößern, das Original hineinsetzen, den neuen
/// Rand mit gestreckten, weichgezeichneten Randfarben vorfüllen und als Maske markieren. Gezeichnet wird danach wie beim Inpaint.
/// Pixel als ARGB-Ganzzahlen (0xAARRGGBB): passt zu Android <c>Bitmap.GetPixels</c> und zu WPF Bgra32.</summary>
public static class Outpaint
{
    /// <summary>Zielformat; <see cref="Ratio"/> = Breite / Höhe, 0 = Form des Bildes behalten (nur ringsum erweitern).</summary>
    public sealed record Format(string Label, double Ratio);

    public static readonly Format[] Formats =
    {
        new("16:9", 16.0 / 9), new("3:2", 3.0 / 2), new("4:3", 4.0 / 3), new("1:1", 1),
        new("3:4", 3.0 / 4), new("2:3", 2.0 / 3), new("9:16", 9.0 / 16), new("wie Bild", 0),
    };

    /// <summary>Zusätzlich ringsum erweitern („weiter weg“).</summary>
    public static readonly (string Label, double Value)[] Extras = { ("—", 0), ("+25 %", 0.25), ("+50 %", 0.5) };

    /// <summary>Größte Seite der erweiterten Leinwand; darüber wird alles verkleinert.</summary>
    public const int MaxSide = 3072;

    /// <summary>Ergebnis der Planung: Leinwandgröße und wo das (ggf. verkleinerte) Original liegt.</summary>
    public readonly record struct Plan(int CanvasW, int CanvasH, int X, int Y, int ImgW, int ImgH, bool Horizontal)
    {
        public bool Changed => CanvasW > ImgW || CanvasH > ImgH;
        public double Scale(int originalW) => ImgW / (double)originalW;
    }

    /// <summary>Leinwand planen. <paramref name="anchor"/>: 0 = Original links bzw. oben, 0,5 = Mitte, 1 = rechts bzw. unten –
    /// gilt für die Richtung, in die das Format erweitert; die andere Richtung bleibt mittig.</summary>
    public static Plan Compute(int w, int h, double ratio, double anchor, double extra, int maxSide = MaxSide)
    {
        var dir = Direction(w, h, ratio);
        return ComputeAt(w, h, ratio, dir == true ? anchor : 0.5, dir == false ? anchor : 0.5, extra, maxSide);
    }

    /// <summary>Wie <see cref="Compute"/>, aber mit freier Lage: <paramref name="fx"/>/<paramref name="fy"/> = Anteil des freien Platzes
    /// links bzw. oben (0 = Bild ganz links/oben, 0,5 = mittig, 1 = ganz rechts/unten). Gilt in jeder Richtung, in der Platz ist.</summary>
    public static Plan ComputeAt(int w, int h, double ratio, double fx, double fy, double extra, int maxSide = MaxSide)
    {
        if (w <= 0 || h <= 0) throw new ArgumentException("Bildgröße fehlt.");
        double r0 = w / (double)h;
        if (ratio <= 0) ratio = r0;
        bool horizontal = ratio > r0 * 1.001;
        bool vertical = ratio < r0 / 1.001;
        double cw = horizontal ? h * ratio : w, ch = vertical ? w / ratio : h;
        cw *= 1 + Math.Max(0, extra); ch *= 1 + Math.Max(0, extra);
        double s = Math.Min(1, maxSide / Math.Max(cw, ch));
        int iw = Math.Max(1, (int)Math.Round(w * s)), ih = Math.Max(1, (int)Math.Round(h * s));
        int CW = Math.Max(iw, Ceil8(cw * s)), CH = Math.Max(ih, Ceil8(ch * s));
        int x = (int)Math.Round((CW - iw) * Math.Clamp(fx, 0, 1));
        int y = (int)Math.Round((CH - ih) * Math.Clamp(fy, 0, 1));
        return new Plan(CW, CH, x, y, iw, ih, !vertical);
    }

    /// <summary>Lage nach dem Ziehen einrasten lassen: nahe am Rand oder an der Mitte (±3 %) genau dorthin.</summary>
    public static double Snap(double f)
    {
        f = Math.Clamp(f, 0, 1);
        return f < 0.03 ? 0 : f > 0.97 ? 1 : Math.Abs(f - 0.5) < 0.03 ? 0.5 : f;
    }

    private static int Ceil8(double v) => (int)Math.Ceiling(v / 8 - 1e-9) * 8;

    /// <summary>Überlappung der Maske ins Original: in diesem Streifen läuft die Maske als Verlauf aus (SwarmUI „Differential
    /// Diffusion“ blendet Grauwerte weich ein), damit keine Kante zwischen altem und neuem Bild bleibt.</summary>
    public static int Overlap(Plan p) => Math.Max(32, (int)Math.Round(Math.Min(p.ImgW, p.ImgH) * 0.08));

    /// <summary>Teil des Originals, der unverändert bleibt (alles außerhalb ist Maske). An Seiten ohne neuen Rand ragt nichts hinein.</summary>
    public static (int X, int Y, int W, int H) Keep(Plan p)
    {
        int ov = Overlap(p);
        int l = p.X > 0 ? ov : 0, t = p.Y > 0 ? ov : 0;
        int r = p.X + p.ImgW < p.CanvasW ? ov : 0, b = p.Y + p.ImgH < p.CanvasH ? ov : 0;
        int kw = Math.Max(1, p.ImgW - l - r), kh = Math.Max(1, p.ImgH - t - b);
        return (p.X + l, p.Y + t, kw, kh);
    }

    /// <summary>Maske der ganzen Leinwand (Graustufen, 255 = neu zeichnen): neuer Rand weiß, im Überlappungsstreifen ein Verlauf
    /// nach Schwarz, der Rest des Originals schwarz.</summary>
    public static byte[] MaskGray(Plan p)
    {
        int W = p.CanvasW, H = p.CanvasH, ov = Overlap(p);
        bool l = p.X > 0, t = p.Y > 0, r = p.X + p.ImgW < W, b = p.Y + p.ImgH < H;
        var m = new byte[W * H];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int ix = x - p.X, iy = y - p.Y;
                if (ix < 0 || iy < 0 || ix >= p.ImgW || iy >= p.ImgH) { m[y * W + x] = 255; continue; }
                int d = int.MaxValue;
                if (l) d = Math.Min(d, ix);
                if (r) d = Math.Min(d, p.ImgW - 1 - ix);
                if (t) d = Math.Min(d, iy);
                if (b) d = Math.Min(d, p.ImgH - 1 - iy);
                if (d < ov) m[y * W + x] = (byte)Math.Round(255.0 * (ov - d) / ov);
            }
        return m;
    }

    /// <summary>Leinwand zusammensetzen. <paramref name="src"/> ist das Original bereits in <see cref="Plan.ImgW"/>×<see cref="Plan.ImgH"/>.
    /// Der neue Rand bekommt die nächstgelegene Randfarbe des Bildes, stark weichgezeichnet – das Modell hat so eine farblich passende
    /// Vorlage, die es bei Stärke 1 frei übermalt.</summary>
    public static int[] Compose(int[] src, Plan p)
    {
        int W = p.CanvasW, H = p.CanvasH, iw = p.ImgW, ih = p.ImgH;
        if (src.Length < iw * ih) throw new ArgumentException("Bildpunkte passen nicht zur Planung.");
        var dst = new int[W * H];
        for (int y = 0; y < H; y++)
        {
            int sy = Math.Clamp(y - p.Y, 0, ih - 1);
            for (int x = 0; x < W; x++)
            {
                int sx = Math.Clamp(x - p.X, 0, iw - 1);
                dst[y * W + x] = src[sy * iw + sx] | unchecked((int)0xFF000000);
            }
        }
        if (!p.Changed) return dst;
        int radius = Math.Max(8, Math.Min(W, H) / 24);
        var blurred = (int[])dst.Clone();
        for (int pass = 0; pass < 2; pass++) { BoxBlurH(blurred, W, H, radius); BoxBlurV(blurred, W, H, radius); }
        for (int y = 0; y < H; y++)
        {
            bool rowIn = y >= p.Y && y < p.Y + ih;
            for (int x = 0; x < W; x++)
                if (!(rowIn && x >= p.X && x < p.X + iw)) dst[y * W + x] = blurred[y * W + x];
        }
        return dst;
    }

    private static void BoxBlurH(int[] px, int w, int h, int r)
    {
        var row = new int[w];
        for (int y = 0; y < h; y++)
        {
            Array.Copy(px, y * w, row, 0, w);
            long sr = 0, sg = 0, sb = 0;
            for (int i = -r; i <= r; i++) { int c = row[Math.Clamp(i, 0, w - 1)]; sr += (c >> 16) & 255; sg += (c >> 8) & 255; sb += c & 255; }
            int n = 2 * r + 1;
            for (int x = 0; x < w; x++)
            {
                px[y * w + x] = unchecked((int)0xFF000000) | (int)(sr / n) << 16 | (int)(sg / n) << 8 | (int)(sb / n);
                int a = row[Math.Clamp(x + r + 1, 0, w - 1)], d = row[Math.Clamp(x - r, 0, w - 1)];
                sr += ((a >> 16) & 255) - ((d >> 16) & 255); sg += ((a >> 8) & 255) - ((d >> 8) & 255); sb += (a & 255) - (d & 255);
            }
        }
    }

    private static void BoxBlurV(int[] px, int w, int h, int r)
    {
        var col = new int[h];
        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++) col[y] = px[y * w + x];
            long sr = 0, sg = 0, sb = 0;
            for (int i = -r; i <= r; i++) { int c = col[Math.Clamp(i, 0, h - 1)]; sr += (c >> 16) & 255; sg += (c >> 8) & 255; sb += c & 255; }
            int n = 2 * r + 1;
            for (int y = 0; y < h; y++)
            {
                px[y * w + x] = unchecked((int)0xFF000000) | (int)(sr / n) << 16 | (int)(sg / n) << 8 | (int)(sb / n);
                int a = col[Math.Clamp(y + r + 1, 0, h - 1)], d = col[Math.Clamp(y - r, 0, h - 1)];
                sr += ((a >> 16) & 255) - ((d >> 16) & 255); sg += ((a >> 8) & 255) - ((d >> 8) & 255); sb += (a & 255) - (d & 255);
            }
        }
    }

    /// <summary>Beschriftung der Lage-Knöpfe je nach Richtung.</summary>
    public static string[] AnchorLabels(bool horizontal) => horizontal
        ? new[] { "Bild links", "Mitte", "Bild rechts" }
        : new[] { "Bild oben", "Mitte", "Bild unten" };

    /// <summary>Erweitert das Format in Breite (true), Höhe (false) oder gar nicht (null)?</summary>
    public static bool? Direction(int w, int h, double ratio)
    {
        if (ratio <= 0) return null;
        double r0 = w / (double)h;
        return ratio > r0 * 1.001 ? true : ratio < r0 / 1.001 ? false : null;
    }
}
