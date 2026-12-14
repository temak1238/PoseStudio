namespace PoseStudio.Swarm;

/// <summary>Bild in den Bearbeiter einfügen (z. B. ein PNG mit transparentem Hintergrund): aufs Bild setzen und eine weiche Maske
/// bauen, damit das Modell es einpasst. „Übergang“ zeichnet nur den Rand (Licht, Kanten, Schatten), „Ganzes Objekt“ zeichnet das
/// Eingefügte im Stil des Bildes nach. Pixel als ARGB (0xAARRGGBB) wie bei <see cref="Outpaint"/>.</summary>
public static class PasteImage
{
    public enum Mode { Edge, Whole }

    /// <summary>Was das eingefügte Bild an Transparenz mitbringt.</summary>
    public readonly record struct Info(bool HasAlpha, double OpaqueShare, bool OpaqueBorder)
    {
        /// <summary>Echter freigestellter Hintergrund: transparente Pixel vorhanden und der Rand ist nicht durchgehend deckend.</summary>
        public bool Cutout => HasAlpha && !OpaqueBorder && OpaqueShare < 0.97;

        public string Describe() => Cutout
            ? "Transparenter Hintergrund erkannt – eingepasst wird entlang der Umrisse des Motivs."
            : HasAlpha
                ? "Das PNG hat zwar einen Alphakanal, aber keinen freigestellten Hintergrund – eingepasst wird das ganze Rechteck. Mit dem Radierer lässt sich die Maske danach zuschneiden."
                : "Kein transparenter Hintergrund (JPG oder deckendes PNG) – eingepasst wird das ganze Rechteck. Mit dem Radierer lässt sich die Maske danach zuschneiden.";
    }

    public static Info Analyze(int[] argb, int w, int h)
    {
        int opaque = 0, transparent = 0, borderOpaque = 0, border = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int a = (int)((uint)argb[y * w + x] >> 24);
                if (a >= 250) opaque++; else if (a <= 5) transparent++;
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1) { border++; if (a >= 250) borderOpaque++; }
            }
        double total = Math.Max(1, (double)w * h);
        return new Info(transparent > total * 0.01 || opaque < total * 0.99, opaque / total, border > 0 && borderOpaque > border * 0.98);
    }

    /// <summary>Durchsichtigen Rand abschneiden (2 px Luft bleiben), damit Rahmen und Größe zum Motiv passen.</summary>
    public static (int[] Px, int W, int H) Trim(int[] px, int w, int h)
    {
        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if ((uint)px[y * w + x] >> 24 > 8) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
        if (x1 < 0) return (px, w, h);
        x0 = Math.Max(0, x0 - 2); y0 = Math.Max(0, y0 - 2); x1 = Math.Min(w - 1, x1 + 2); y1 = Math.Min(h - 1, y1 + 2);
        int nw = x1 - x0 + 1, nh = y1 - y0 + 1;
        if (nw == w && nh == h) return (px, w, h);
        var dst = new int[nw * nh];
        for (int y = 0; y < nh; y++) Array.Copy(px, (y0 + y) * w + x0, dst, y * nw, nw);
        return (dst, nw, nh);
    }

    /// <summary>Platzierung: Größe des eingefügten Bildes bei Faktor 1 (passend in ~45 % der kürzeren Bildseite).</summary>
    public static double FitScale(int baseW, int baseH, int overW, int overH) =>
        Math.Min(baseW * 0.45 / overW, baseH * 0.45 / overH) is var f && f > 0 ? f : 1;

    /// <summary>Eingefügtes Bild (schon skaliert, <paramref name="ow"/>×<paramref name="oh"/>) an (x, y) über das Bild legen.</summary>
    public static int[] Composite(int[] baseArgb, int bw, int bh, int[] over, int ow, int oh, int x, int y)
    {
        var dst = (int[])baseArgb.Clone();
        for (int oy = 0; oy < oh; oy++)
        {
            int ty = y + oy;
            if (ty < 0 || ty >= bh) continue;
            for (int ox = 0; ox < ow; ox++)
            {
                int tx = x + ox;
                if (tx < 0 || tx >= bw) continue;
                int c = over[oy * ow + ox];
                int a = (int)((uint)c >> 24);
                if (a == 0) continue;
                int i = ty * bw + tx;
                if (a == 255) { dst[i] = c | unchecked((int)0xFF000000); continue; }
                int b = dst[i];
                int r = (((c >> 16) & 255) * a + ((b >> 16) & 255) * (255 - a)) / 255;
                int g = (((c >> 8) & 255) * a + ((b >> 8) & 255) * (255 - a)) / 255;
                int bl = ((c & 255) * a + (b & 255) * (255 - a)) / 255;
                dst[i] = unchecked((int)0xFF000000) | r << 16 | g << 8 | bl;
            }
        }
        return dst;
    }

    /// <summary>Breite des weichen Übergangs in Pixeln (je nach Größe des Eingefügten).</summary>
    public static int Band(int ow, int oh) => Math.Clamp((int)Math.Round(Math.Min(ow, oh) * 0.06), 6, 64);

    /// <summary>Maske in Bildgröße (255 = neu zeichnen). Ohne Transparenz zählt das ganze Rechteck als Umriss.</summary>
    public static byte[] Mask(int[] over, int ow, int oh, int x, int y, int bw, int bh, Mode mode, bool useAlpha)
    {
        int band = Band(ow, oh);
        var cover = new float[bw * bh];
        for (int oy = 0; oy < oh; oy++)
        {
            int ty = y + oy;
            if (ty < 0 || ty >= bh) continue;
            for (int ox = 0; ox < ow; ox++)
            {
                int tx = x + ox;
                if (tx < 0 || tx >= bw) continue;
                bool on = !useAlpha || (uint)over[oy * ow + ox] >> 24 > 127;
                if (on) cover[ty * bw + tx] = 1;
            }
        }
        var soft = (float[])cover.Clone();
        BoxBlur(soft, bw, bh, band);
        BoxBlur(soft, bw, bh, band);
        var m = new byte[bw * bh];
        for (int i = 0; i < m.Length; i++)
        {
            float v = soft[i];
            float val = mode == Mode.Whole
                ? Math.Min(1f, Math.Max(v * 2f, cover[i]))            // Objekt ganz + weicher Saum außen
                : Math.Min(1f, (1f - Math.Abs(2f * v - 1f)) * 1.6f);  // Spitze genau auf der Kante, nach innen und außen auslaufend
            m[i] = (byte)Math.Round(Math.Clamp(val, 0, 1) * 255);
        }
        return m;
    }

    private static void BoxBlur(float[] a, int w, int h, int r)
    {
        var tmp = new float[Math.Max(w, h)];
        int n = 2 * r + 1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            float s = 0;
            for (int i = -r; i <= r; i++) s += a[row + Math.Clamp(i, 0, w - 1)];
            for (int x = 0; x < w; x++)
            {
                tmp[x] = s / n;
                s += a[row + Math.Min(x + r + 1, w - 1)] - a[row + Math.Max(x - r, 0)];
            }
            Array.Copy(tmp, 0, a, row, w);
        }
        for (int x = 0; x < w; x++)
        {
            float s = 0;
            for (int i = -r; i <= r; i++) s += a[Math.Clamp(i, 0, h - 1) * w + x];
            for (int y = 0; y < h; y++)
            {
                tmp[y] = s / n;
                s += a[Math.Min(y + r + 1, h - 1) * w + x] - a[Math.Max(y - r, 0) * w + x];
            }
            for (int y = 0; y < h; y++) a[y * w + x] = tmp[y];
        }
    }
}
