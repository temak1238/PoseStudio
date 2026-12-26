using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PoseStudio.Detection;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.App;

/// <summary>Hält seine Kinder mittig im gewählten Bildformat (0 = ganze Fläche), damit die Ansicht den Bildausschnitt zeigt.</summary>
internal sealed class ViewFrame : Panel
{
    public double Aspect { get; set { field = value; InvalidateArrange(); } }

    protected override Size MeasureOverride(Size available) { foreach (var c in Children) c.Measure(available); return default; }

    protected override Size ArrangeOverride(Size size)
    {
        double w = size.Width, h = size.Height;
        if (Aspect > 0 && h > 0) { if (w / h > Aspect) w = h * Aspect; else h = w / Aspect; }
        foreach (var c in Children) c.Arrange(new Rect((size.Width - w) / 2, (size.Height - h) / 2, w, h));
        return size;
    }
}

/// <summary>Linien über der Ansicht, nie im Export: Ränder der Exportformate, Horizont, im Foto erkanntes Skelett.</summary>
internal sealed class ViewGuides : Control
{
    public Func<(IReadOnlyList<(string Name, double Aspect)> Formats, bool Bright, double? Horizon, DetectedPose? Pose, Size Photo)>? Source { get; set; }

    public ViewGuides() { IsHitTestVisible = false; ClipToBounds = true; }

    /// <summary>Lage eines Fotopunkts, wenn das Foto eingepasst und mittig liegt.</summary>
    public static Point Map(G.Point p, Size photo, Size view)
    {
        double s = Math.Min(view.Width / photo.Width, view.Height / photo.Height);
        return new Point((view.Width - photo.Width * s) / 2 + p.X * s, (view.Height - photo.Height * s) / 2 + p.Y * s);
    }

    public override void Render(DrawingContext c)
    {
        if (Source?.Invoke() is not { } d || Bounds.Width < 10 || Bounds.Height < 10) return;
        double w = Bounds.Width, h = Bounds.Height;
        void Label(string text, IBrush b, Point at) => c.DrawText(new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, b), at);
        if (d.Horizon is { } y && y is >= 0 and <= 1)
        {
            var blue = Brush.Parse("#2090E0"); c.DrawLine(new Pen(blue, 1.5, new DashStyle([7, 3, 1.5, 3], 0)), new Point(0, y * h), new Point(w, y * h)); Label("Horizont / Augenhöhe", blue, new Point(w - 130, y * h - 16));
        }
        var inside = d.Formats.Select(f => (f.Name, Width: h * f.Aspect)).Where(f => f.Width < w - 2).OrderBy(f => f.Width).ToList();
        if (inside.Count > 0)
        {
            var line = Brush.Parse(d.Bright ? "#D03030" : "#FFC040"); var pen = new Pen(line, 1.5, new DashStyle([4, 3], 0)); double narrow = (w - inside[0].Width) / 2; var shade = new SolidColorBrush(0x22000000);
            c.FillRectangle(shade, new Rect(0, 0, narrow, h)); c.FillRectangle(shade, new Rect(w - narrow, 0, narrow, h));
            for (int i = 0; i < inside.Count; i++) { double x = (w - inside[i].Width) / 2; c.DrawLine(pen, new Point(x, 0), new Point(x, h)); c.DrawLine(pen, new Point(w - x, 0), new Point(w - x, h)); Label(inside[i].Name, line, new Point(x + 4, h / 2 + i * 15)); }
        }
        if (d.Pose is not { } p || d.Photo.Width < 1) return;
        var bone = new Pen(Brush.Parse("#D000C860"), 2); var hand = new Pen(Brush.Parse("#D020A0FF"), 1.5);
        foreach (var (a, b) in PoseDetector.Bones) c.DrawLine(bone, Map(p.Image[a], d.Photo, Bounds.Size), Map(p.Image[b], d.Photo, Bounds.Size));
        if (p.Whole is { } whole)
            foreach (int first in new[] { WholeBodyPose.LeftHand, WholeBodyPose.RightHand })
            {
                if (whole.HandScore(first == WholeBodyPose.LeftHand) < 0.3) continue;
                for (int f = 0; f < 5; f++) for (int k = 0; k < 4; k++) c.DrawLine(hand, Map(whole.Image[k == 0 ? first : first + f * 4 + k], d.Photo, Bounds.Size), Map(whole.Image[first + 1 + f * 4 + k], d.Photo, Bounds.Size));
            }
        for (int i = 0; i < 33; i++) c.DrawEllipse(Brushes.OrangeRed, null, Map(p.Image[i], d.Photo, Bounds.Size), 3, 3);
    }
}
