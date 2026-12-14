using System.Globalization;
using System.Text;

namespace PoseStudio.Swarm;

/// <summary>Regional Prompt: Bereiche der Figuren aus der Regionen-Karte (flache Farbe je Figur, <c>ControlPalette</c>) und daraus
/// der Prompt je Figur. Anima versteht SwarmUIs &lt;region&gt; nicht (Prompt zerfällt), dafür Ortssätze („On the left: …“);
/// SDXL bekommt &lt;region:…&gt;. Nachbessern je Figur über das YOLO-Personenmodell (&lt;segment:yolo-person…-1&gt;, SwarmUI zählt
/// Treffer von links); &lt;object:…&gt; zerlegt unter Anima das Bild und dient nur als Ersatz ohne Personenmodell bei SDXL.</summary>
public static class FigureRegions
{
    /// <summary>Bereich einer Figur im Bild (Bruchteile 0–1) und Index der Figur in der Szene.</summary>
    public sealed record Region(int Figure, double X, double Y, double W, double H, double Area)
    {
        public double CenterX => X + W / 2;
    }

    /// <summary>Farben der Figuren in der Regionen-Karte, Reihenfolge = Figurenindex (Modulo).</summary>
    public static readonly (byte R, byte G, byte B)[] Palette =
    {
        (0x9E, 0xA6, 0xF2), (0xF2, 0xAE, 0x9C), (0xB3, 0xAA, 0x22), (0x1E, 0x8F, 0xC0),
        (0x8F, 0xD0, 0x7A), (0xE0, 0x7A, 0xB8), (0xF0, 0xC2, 0x4A), (0x7A, 0x5A, 0xD0),
    };

    /// <summary>Bereiche aus der Regionen-Karte (ARGB je Pixel). Figuren, die kaum sichtbar sind (&lt; 0,3 % der Fläche), fehlen.</summary>
    public static List<Region> Detect(int[] argb, int width, int height, int figureCount)
    {
        int n = Math.Min(figureCount, Palette.Length);
        var x0 = Enumerable.Repeat(int.MaxValue, n).ToArray(); var y0 = Enumerable.Repeat(int.MaxValue, n).ToArray();
        var x1 = new int[n]; var y1 = new int[n]; var count = new int[n];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int c = argb[y * width + x];
                int r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
                if (r + g + b < 60) continue;   // Hintergrund
                for (int i = 0; i < n; i++)
                {
                    var p = Palette[i];
                    if (Math.Abs(r - p.R) > 10 || Math.Abs(g - p.G) > 10 || Math.Abs(b - p.B) > 10) continue;
                    count[i]++;
                    if (x < x0[i]) x0[i] = x; if (x > x1[i]) x1[i] = x;
                    if (y < y0[i]) y0[i] = y; if (y > y1[i]) y1[i] = y;
                    break;
                }
            }
        var list = new List<Region>();
        double total = (double)width * height;
        for (int i = 0; i < n; i++)
            if (count[i] >= total * 0.003)
                list.Add(new Region(i, x0[i] / (double)width, y0[i] / (double)height, (x1[i] - x0[i] + 1) / (double)width, (y1[i] - y0[i] + 1) / (double)height, count[i] / total));
        return list.OrderBy(r => r.CenterX).ToList();
    }

    /// <summary>Ortsangabe je Bereich (Reihenfolge wie <paramref name="regions"/>, also von links nach rechts).</summary>
    public static string[] Locations(IReadOnlyList<Region> regions)
    {
        int n = regions.Count;
        string[] names = n switch
        {
            1 => new[] { "In the picture" },
            2 => new[] { "On the left", "On the right" },
            3 => new[] { "On the left", "In the middle", "On the right" },
            _ => Enumerable.Range(0, n).Select(i => i == 0 ? "On the far left" : i == n - 1 ? "On the far right" : $"{Ordinal(i + 1)} from the left").ToArray(),
        };
        // Figur deutlich weiter hinten (viel kleiner als die größte): „in the background“ ergänzen
        double maxH = regions.Count > 0 ? regions.Max(r => r.H) : 1;
        for (int i = 0; i < n; i++)
            if (regions[i].H < maxH * 0.6) names[i] += ", in the background";
        return names;
    }

    private static string Ordinal(int i) => i switch { 2 => "Second", 3 => "Third", 4 => "Fourth", 5 => "Fifth", 6 => "Sixth", 7 => "Seventh", _ => $"No. {i}" };

    /// <summary>Deutsche Lage für die Oberfläche („links“, „Mitte“ …).</summary>
    public static string GermanLocation(IReadOnlyList<Region> regions, int figure)
    {
        int i = regions.ToList().FindIndex(r => r.Figure == figure);
        if (i < 0) return "nicht im Bild";
        int n = regions.Count;
        return n == 1 ? "im Bild" : i == 0 ? "links" : i == n - 1 ? "rechts" : n == 3 ? "Mitte" : $"{i + 1}. von links";
    }

    /// <summary>Text, Charakter und Nachbessern einer Figur.</summary>
    public sealed class FigurePrompt
    {
        /// <summary>Charakter dieser Figur (z. B. aus AnimaDex); steht vor <see cref="Text"/>.</summary>
        public string Character { get; set; } = "";
        /// <summary>Name + Serie (AnimaDex-Trigger) – für die Gesichts-Refiner dieser Figur.</summary>
        public string CharacterTrigger { get; set; } = "";
        public string Text { get; set; } = "";
        /// <summary>Character Sheet: Zusatz nur für diese Figur (Pose, Ausdruck …), Charakter steht im Haupt-Prompt.</summary>
        public string SheetText { get; set; } = "";
        /// <summary>Abschnitt in der Oberfläche aufgeklappt.</summary>
        public bool Open { get; set; } = true;
        public FigurePrompt Clone() => (FigurePrompt)MemberwiseClone();
        public bool IsEmpty => Character.Trim() == "" && Text.Trim() == "";
        /// <summary>Charakter und Text zusammen.</summary>
        public string Full => string.Join(", ", new[] { Character, Text }.Select(x => x.Trim().Trim(',').Trim()).Where(x => x != ""));
        /// <summary>Nachbessern dieser Figur über &lt;object&gt; (0 = aus), Creativity 0–1.</summary>
        public double Refine { get; set; }
        /// <summary>Eigener Prompt fürs Nachbessern (leer = <see cref="Text"/>), z. B. mit &lt;lora:…&gt; des Charakters.</summary>
        public string RefineText { get; set; } = "";
    }

    /// <summary>Wie die Bereiche in den Prompt kommen.</summary>
    public enum Mode { Sentences, Regions }

    /// <summary>Anima (und andere Modelle mit Sprach-Textencoder) → Ortssätze, sonst &lt;region&gt;.</summary>
    public static Mode ModeFor(string family) =>
        family.Contains("anima", StringComparison.OrdinalIgnoreCase) || family.Contains("flux", StringComparison.OrdinalIgnoreCase)
        || family.Contains("qwen", StringComparison.OrdinalIgnoreCase) || family.Contains("hidream", StringComparison.OrdinalIgnoreCase)
            ? Mode.Sentences : Mode.Regions;

    /// <summary>Gesamtprompt: Haupt-Prompt plus je Figur (nach Lage geordnet). Leere Figuren-Texte fallen weg. Refiner-Blöcke
    /// (&lt;segment:…&gt;) des Haupt-Prompts bleiben am Ende stehen.</summary>
    /// <param name="personYolo">YOLO-Modell für Personen (z. B. „person_yolov8s-seg.pt“) fürs Nachbessern je Figur; null = keins vorhanden.</param>
    public static string Compose(string mainPrompt, IReadOnlyList<Region> regions, Func<int, FigurePrompt?> promptOf, Mode mode, double regionStrength = 0.8, string? personYolo = null)
    {
        var (head, tail) = SplitSegments(mainPrompt);
        var sb = new StringBuilder(head.TrimEnd().TrimEnd(','));
        var loc = Locations(regions);
        var inv = CultureInfo.InvariantCulture;
        string F(double v) => Math.Round(Math.Clamp(v, 0, 1), 3).ToString("0.###", inv);
        for (int i = 0; i < regions.Count; i++)
        {
            var r = regions[i];
            var fp = promptOf(r.Figure);
            string text = Clean(fp?.Text ?? "");
            if (text == "") continue;
            if (mode == Mode.Sentences) sb.Append(sb.Length > 0 ? ". " : "").Append(loc[i]).Append(": ").Append(text.TrimEnd('.'));
            else
            {
                var (x, y, w, h) = Pad(r, 0.04);
                sb.Append($" <region:{F(x)},{F(y)},{F(w)},{F(h)},{F(regionStrength)}> ").Append(text);
            }
        }
        if (mode == Mode.Sentences && sb.Length > 0 && regions.Any(r => Clean(promptOf(r.Figure)?.Text ?? "") != "")) sb.Append('.');
        // Nachbessern je Figur
        for (int i = 0; i < regions.Count; i++)
        {
            var r = regions[i];
            var fp = promptOf(r.Figure);
            if (fp == null || fp.Refine <= 0) continue;
            string text = Clean(fp.RefineText != "" ? fp.RefineText : fp.Text);
            if (text == "") continue;
            if (!string.IsNullOrWhiteSpace(personYolo))
                sb.Append($" <segment:yolo-{personYolo.Trim()}-{i + 1},{F(fp.Refine)},0.25> ").Append(text);
            else if (mode == Mode.Regions)
            {
                var (x, y, w, h) = Pad(r, 0.06);
                sb.Append($" <object:{F(x)},{F(y)},{F(w)},{F(h)},{F(regionStrength)},{F(fp.Refine)}> ").Append(text);
            }
        }
        if (tail != "") sb.Append(' ').Append(tail);
        return sb.ToString().Trim();
    }

    /// <summary>Ansicht (Danbooru-Tag) auf Deutsch für die Oberfläche.</summary>
    public static string GermanView(string view) => view switch
    {
        "facing viewer" => "von vorne", "from side" => "seitlich", "from behind" => "von hinten", _ => view,
    };

    /// <summary>Negativ-Begriffe fürs Character Sheet: Beschriftungen und Notizen, die Modelle bei mehreren Ansichten gern dazumalen.</summary>
    public const string SheetNegative = "text, english text, letters, character name, notes, annotations, color palette, speech bubble, watermark";

    private static readonly string[] Numbers = { "", "one", "two", "three", "four", "five", "six", "seven", "eight" };

    /// <summary>Character Sheet: derselbe Charakter in allen Figuren. Haupt-Prompt (mit Charakter) bleibt, dazu „multiple views“
    /// (Danbooru: ein Charakter, mehrere Ansichten – kein „3girls“; „character sheet“ nur auf Wunsch, Anima malt damit Schrift und Skizzen dazu). Bei Ortssätzen ein Satz, dass es dieselbe Figur
    /// ist, und je Figur ihre Ansicht/Zusatz („On the left: from side, arms crossed“); bei &lt;region&gt; je Figur ein Bereich.</summary>
    /// <param name="detailOf">Ansicht und Zusatz je Figur (null/leer = nichts).</param>
    public static string ComposeSheet(string mainPrompt, IReadOnlyList<Region> regions, Func<int, string?> detailOf, Mode mode, double regionStrength = 0.8,
                                      bool sameSentence = true, bool perFigure = true, bool sheetTag = false)
    {
        var (head, tail) = SplitSegments(mainPrompt);
        var sb = new StringBuilder(head.TrimEnd().TrimEnd(','));
        foreach (var tag in sheetTag ? new[] { "multiple views", "character sheet" } : new[] { "multiple views" })
            if (!System.Text.RegularExpressions.Regex.IsMatch(head, @"\b" + tag + @"\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                sb.Append(sb.Length > 0 ? ", " : "").Append(tag);
        int n = regions.Count;
        if (mode == Mode.Sentences && sameSentence && n >= 2)
            sb.Append($". The same character is shown {(n < Numbers.Length ? Numbers[n] : n.ToString())} times, in different poses");
        var loc = Locations(regions);
        var inv = CultureInfo.InvariantCulture;
        string F(double v) => Math.Round(Math.Clamp(v, 0, 1), 3).ToString("0.###", inv);
        bool any = false;
        if (perFigure)
            for (int i = 0; i < n; i++)
            {
                string d = Clean(detailOf(regions[i].Figure) ?? "");
                if (d == "") continue;
                any = true;
                if (mode == Mode.Sentences) sb.Append(". ").Append(loc[i]).Append(": ").Append(d.TrimEnd('.'));
                else
                {
                    var (x, y, w, h) = Pad(regions[i], 0.04);
                    sb.Append($" <region:{F(x)},{F(y)},{F(w)},{F(h)},{F(regionStrength)}> ").Append(d);
                }
            }
        if (mode == Mode.Sentences && (any || sameSentence && n >= 2)) sb.Append('.');
        if (tail != "") sb.Append(' ').Append(tail);
        return sb.ToString().Trim();
    }

    /// <summary>Bereich mit Rand (Bruchteil der Bildseite), auf das Bild begrenzt.</summary>
    public static (double X, double Y, double W, double H) Pad(Region r, double pad)
    {
        double x0 = Math.Max(0, r.X - pad), y0 = Math.Max(0, r.Y - pad);
        double x1 = Math.Min(1, r.X + r.W + pad), y1 = Math.Min(1, r.Y + r.H + pad);
        return (x0, y0, x1 - x0, y1 - y0);
    }

    private static string Clean(string s) => System.Text.RegularExpressions.Regex.Replace(s.Replace("\r", " ").Replace("\n", " "), @"\s+", " ").Trim().Trim(',').Trim();

    /// <summary>Haupt-Prompt in Text und Refiner-Blöcke (&lt;segment:…&gt; bis zum Ende) trennen.</summary>
    public static (string Head, string Tail) SplitSegments(string prompt)
    {
        int i = prompt.IndexOf("<segment:", StringComparison.OrdinalIgnoreCase);
        return i < 0 ? (prompt, "") : (prompt[..i], prompt[i..].Trim());
    }
}
