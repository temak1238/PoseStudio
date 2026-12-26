using System.Runtime.InteropServices;
using PoseStudio.Swarm;
using SkiaSharp;

namespace PoseStudio.App;

public enum EditTool { Mask, Color, Erase, Hand }

/// <summary>Ein Pinselstrich in Bildpunkten des bearbeiteten Bildes.</summary>
public sealed record PaintStroke(EditTool Tool, uint Color, float Width, List<SKPoint> Points);

/// <summary>Malebenen des Bearbeiters: Bild, Striche (Maske, Farbe, Radierer) und die weiche Maske vom Erweitern oder Einfügen.
/// Zum Ansehen in begrenzter Auflösung; für den Auftrag werden Maske und Skizze aus den Strichen in voller Größe neu gezeichnet.</summary>
public sealed class EditLayers : IDisposable
{
    public const uint MaskColor = 0xFFFF4D6D;
    private const int ViewSide = 1400;
    private readonly List<PaintStroke> _strokes = new(), _redo = new();
    private SKBitmap _mask = new(1, 1), _paint = new(1, 1);
    private byte[]? _soft;

    public byte[] File { get; private set; } = [];
    public int Width { get; private set; }
    public int Height { get; private set; }
    /// <summary>Auflösung der Ansichtsebenen je Bildpunkt.</summary>
    public float ViewScale { get; private set; } = 1;
    public SKBitmap Mask => _mask;
    public SKBitmap Paint => _paint;
    /// <summary>Weiche Maske als Farbebene in Ansichtsauflösung, null = keine.</summary>
    public SKBitmap? Soft { get; private set; }
    public bool CanUndo => _strokes.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool HasSoft => _soft != null;
    /// <summary>Die weiche Maske stammt vom Einfügen eines Bildes, sonst vom Erweitern.</summary>
    public bool SoftFromPaste { get; private set; }
    public bool Empty => _strokes.Count == 0 && _soft == null;
    /// <summary>Bereich, der neu entsteht (Bildpunkte), null = nichts markiert.</summary>
    public (int X, int Y, int W, int H)? Box { get; private set; }
    public event Action? Changed;

    /// <summary>Bild setzen. Bei gleichem Format bleiben die Striche stehen und wachsen mit, z. B. beim Weiterarbeiten auf einem Ergebnis.</summary>
    public void Load(byte[] file)
    {
        var (w, h) = Images.SizeOf(file); File = file;
        if (w == Width && h == Height) { Changed?.Invoke(); return; }
        float k = Width > 0 ? w / (float)Width : 0; bool grown = k > 0 && Math.Abs(h - Height * k) <= 2;
        if (grown) foreach (var list in new[] { _strokes, _redo }) for (int i = 0; i < list.Count; i++) list[i] = list[i] with { Width = list[i].Width * k, Points = list[i].Points.Select(p => new SKPoint(p.X * k, p.Y * k)).ToList() };
        else { _strokes.Clear(); _redo.Clear(); }
        Width = w; Height = h; ViewScale = Math.Min(1f, ViewSide / (float)Math.Max(w, h)); DropSoft();
        _mask.Dispose(); _paint.Dispose(); _mask = Layer(ViewScale); _paint = Layer(ViewScale); Replay();
    }

    private SKBitmap Layer(float scale) { var b = new SKBitmap(new SKImageInfo(Math.Max(1, (int)Math.Round(Width * scale)), Math.Max(1, (int)Math.Round(Height * scale)), SKColorType.Bgra8888, SKAlphaType.Premul)); b.Erase(SKColors.Transparent); return b; }

    // ================================================================= Striche

    private PaintStroke? _now;

    public void Begin(EditTool tool, uint color, float width, SKPoint at) { _redo.Clear(); _now = new PaintStroke(tool, tool == EditTool.Color ? color : MaskColor, width, [at]); Segment(_now, 0); }

    public void Extend(SKPoint to) { if (_now is not { } s || SKPoint.Distance(s.Points[^1], to) < 0.5f) return; s.Points.Add(to); Segment(s, s.Points.Count - 1); }

    public void Commit() { if (_now is not { } s) return; _strokes.Add(s); _now = null; Measure(); }
    /// <summary>Angefangenen Strich verwerfen (zweiter Finger kam dazu).</summary>
    public void Discard() { if (_now == null) return; _now = null; Replay(); }

    public void Undo() { if (_strokes.Count == 0) return; _redo.Add(_strokes[^1]); _strokes.RemoveAt(_strokes.Count - 1); Replay(); }
    public void Redo() { if (_redo.Count == 0) return; _strokes.Add(_redo[^1]); _redo.RemoveAt(_redo.Count - 1); Replay(); }
    public void Clear() { DropSoft(); _strokes.Clear(); _redo.Clear(); Replay(); }

    private void Segment(PaintStroke s, int i)
    {
        if (s.Tool is EditTool.Mask or EditTool.Erase) Draw(_mask, s, i, ViewScale, s.Color);
        if (s.Tool is EditTool.Color or EditTool.Erase) Draw(_paint, s, i, ViewScale, s.Color);
    }

    private static void Draw(SKBitmap on, PaintStroke s, int i, float k, uint color)
    {
        using var c = new SKCanvas(on); using var p = new SKPaint { IsAntialias = true, Color = new SKColor(color), StrokeWidth = Math.Max(1, s.Width * k), StrokeCap = SKStrokeCap.Round, Style = SKPaintStyle.Stroke, BlendMode = s.Tool == EditTool.Erase ? SKBlendMode.Clear : SKBlendMode.SrcOver };
        var a = s.Points[Math.Max(0, i - 1)]; var b = s.Points[i];
        if (a == b) { p.Style = SKPaintStyle.Fill; c.DrawCircle(b.X * k, b.Y * k, p.StrokeWidth / 2, p); } else c.DrawLine(a.X * k, a.Y * k, b.X * k, b.Y * k, p);
    }

    private void Replay() { _mask.Erase(SKColors.Transparent); _paint.Erase(SKColors.Transparent); foreach (var s in _strokes) for (int i = 0; i < s.Points.Count; i++) Segment(s, i); Measure(); }

    private static byte[] Alpha(SKBitmap b) { var px = new byte[b.ByteCount]; Marshal.Copy(b.GetPixels(), px, 0, px.Length); var a = new byte[b.Width * b.Height]; for (int i = 0; i < a.Length; i++) a[i] = px[i * 4 + 3]; return a; }

    private void Measure()
    {
        var a = Alpha(_mask); var b = Alpha(_paint); int w = _mask.Width, h = _mask.Height;
        for (int i = 0; i < a.Length; i++) a[i] = Math.Max(a[i], b[i]);
        if (_soft != null) for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) a[y * w + x] = Math.Max(a[y * w + x], SoftAt(x, y));
        Box = null;
        if (Inpaint.MaskBox(a, w, h) is { } m)
        {
            int x0 = (int)(m.X / ViewScale), y0 = (int)(m.Y / ViewScale), x1 = Math.Min(Width, (int)Math.Ceiling((m.X + m.W) / ViewScale)), y1 = Math.Min(Height, (int)Math.Ceiling((m.Y + m.H) / ViewScale));
            Box = (x0, y0, x1 - x0, y1 - y0);
        }
        Changed?.Invoke();
    }

    // ================================================================= Weiche Maske

    private byte SoftAt(int x, int y) => _soft![Math.Min(Height - 1, (int)(y / ViewScale)) * Width + Math.Min(Width - 1, (int)(x / ViewScale))];
    private void DropSoft() { _soft = null; Soft?.Dispose(); Soft = null; SoftFromPaste = false; }

    /// <summary>Weiche Maske in Bildgröße (255 = neu zeichnen).</summary>
    public void SetSoft(byte[] gray, bool fromPaste)
    {
        if (gray.Length != Width * Height) throw new InvalidOperationException("Die Maske passt nicht zum Bild.");
        DropSoft(); _soft = gray; SoftFromPaste = fromPaste; Soft = Layer(ViewScale); int w = Soft.Width, h = Soft.Height; var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) { int g = SoftAt(x, y), i = (y * w + x) * 4; px[i] = (byte)(0x6D * g / 255); px[i + 1] = (byte)(0x4D * g / 255); px[i + 2] = (byte)g; px[i + 3] = (byte)g; }
        Marshal.Copy(px, 0, Soft.GetPixels(), px.Length); Measure();
    }

    // ================================================================= Auftrag

    /// <summary>Bild (mit Farbskizze) und Maske in voller Größe. Darf im Hintergrund laufen, solange niemand malt.</summary>
    public (byte[] Image, string Mime, byte[] Mask, (int X, int Y, int W, int H) Box) Export()
    {
        using var all = Layer(1); foreach (var s in _strokes) for (int i = 0; i < s.Points.Count; i++) Draw(all, s, i, 1, 0xFFFFFFFF);
        var gray = Alpha(all);
        // Gemaltes hart, der Verlauf der weichen Maske bleibt
        for (int i = 0; i < gray.Length; i++) gray[i] = gray[i] > 8 ? (byte)255 : _soft?[i] ?? 0;
        var box = Inpaint.MaskBox(gray, Width, Height) ?? throw new InvalidOperationException("Erst einen Bereich übermalen oder das Bild erweitern.");
        var mask = Images.EncodeGray(gray, Width, Height);
        if (_strokes.All(s => s.Tool != EditTool.Color)) return (File, File is [0xFF, 0xD8, ..] ? "image/jpeg" : "image/png", mask, box);
        using var paint = Layer(1); foreach (var s in _strokes.Where(s => s.Tool != EditTool.Mask)) for (int i = 0; i < s.Points.Count; i++) Draw(paint, s, i, 1, s.Color);
        var p = Images.Decode(File, Math.Max(Width, Height), true); using var pic = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul)); Marshal.Copy(p.Data, 0, pic.GetPixels(), p.Data.Length);
        using (var c = new SKCanvas(pic)) c.DrawBitmap(paint, 0, 0);
        using var d = pic.Encode(SKEncodedImageFormat.Png, 100); return (d.ToArray(), "image/png", mask, box);
    }

    // ================================================================= Erweitern und Einfügen

    private static int[] Ints(byte[] bgra) { var px = new int[bgra.Length / 4]; Buffer.BlockCopy(bgra, 0, px, 0, bgra.Length); return px; }

    private static byte[] Png(int[] argb, int w, int h)
    {
        using var b = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul)); Marshal.Copy(argb, 0, b.GetPixels(), argb.Length);
        using var d = b.Encode(SKEncodedImageFormat.Png, 100); return d.ToArray();
    }

    private static int[] Scaled(int[] argb, int w, int h, int tw, int th)
    {
        if (w == tw && h == th) return argb;
        using var from = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul)); Marshal.Copy(argb, 0, from.GetPixels(), argb.Length);
        using var to = from.Resize(new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) ?? throw new InvalidOperationException("Das Bild ließ sich nicht skalieren.");
        var px = new int[tw * th]; Marshal.Copy(to.GetPixels(), px, 0, px.Length); return px;
    }

    /// <summary>Leinwand erweitern; das Ergebnis ist ein PNG in der geplanten Größe.</summary>
    public static byte[] Extended(byte[] file, Outpaint.Plan plan)
    {
        var p = Images.Decode(file, 16384, true); return Png(Outpaint.Compose(Scaled(Ints(p.Data), p.Width, p.Height, plan.ImgW, plan.ImgH), plan), plan.CanvasW, plan.CanvasH);
    }

    public sealed record Cutting(int[] Px, int W, int H, PasteImage.Info Info);

    /// <summary>Bild zum Einfügen lesen; freigestellte Bilder ohne durchsichtigen Rand.</summary>
    public static Cutting ReadCutting(byte[] file)
    {
        var p = Images.Decode(file, 3072, true); var px = Ints(p.Data); int w = p.Width, h = p.Height;
        for (int i = 0; i < px.Length; i++)   // vormultipliziert → normal
        {
            int c = px[i], a = (int)((uint)c >> 24); if (a is 0 or 255) continue;
            px[i] = a << 24 | Math.Min(255, ((c >> 16) & 255) * 255 / a) << 16 | Math.Min(255, ((c >> 8) & 255) * 255 / a) << 8 | Math.Min(255, (c & 255) * 255 / a);
        }
        var info = PasteImage.Analyze(px, w, h); if (info.Cutout) (px, w, h) = PasteImage.Trim(px, w, h);
        return new Cutting(px, w, h, info);
    }

    public static byte[] Preview(Cutting c) => Png(c.Px, c.W, c.H);

    /// <summary>Eingefügtes Bild fest ins Bild setzen; liefert das neue Bild und die weiche Maske.</summary>
    public static (byte[] File, byte[] Mask) Pasted(byte[] file, Cutting c, int w, int h, int x, int y, PasteImage.Mode mode)
    {
        var p = Images.Decode(file, 16384, true); var over = Scaled(c.Px, c.W, c.H, w, h);
        var mask = PasteImage.Mask(over, w, h, x, y, p.Width, p.Height, mode, c.Info.Cutout);
        if (Inpaint.MaskBox(mask, p.Width, p.Height) == null) throw new InvalidOperationException("Das eingefügte Bild liegt außerhalb des Bildes.");
        return (Png(PasteImage.Composite(Ints(p.Data), p.Width, p.Height, over, w, h, x, y), p.Width, p.Height), mask);
    }

    /// <summary>Fremdes Bild vorbereiten: aufrichten und auf 2048 Punkte begrenzen. Der Server rechnet ohnehin nur den Ausschnitt um die Maske.</summary>
    public static (byte[] File, string Note) Prepare(byte[] file)
    {
        const int max = 2048; var (w, h) = Images.SizeOf(file); using var data = SKData.CreateCopy(file); using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("Das Bildformat wird nicht unterstützt.");
        bool turned = codec.EncodedOrigin != SKEncodedOrigin.TopLeft, jpg = codec.EncodedFormat == SKEncodedImageFormat.Jpeg;
        if (!turned && Math.Max(w, h) <= max && (jpg || codec.EncodedFormat == SKEncodedImageFormat.Png)) return (file, "");
        var p = Images.Decode(file, max, false); var notes = new List<string>(); if (Math.Max(w, h) > max) notes.Add($"Verkleinert von {w} × {h} auf {p.Width} × {p.Height}."); if (turned) notes.Add("Drehung aus dem Foto übernommen.");
        return (Images.Encode(p.Data, p.Width, p.Height, !jpg, 95), string.Join(" ", notes));
    }

    public void Dispose() { _mask.Dispose(); _paint.Dispose(); Soft?.Dispose(); }
}
