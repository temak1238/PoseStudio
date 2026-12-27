using Avalonia;
using Avalonia.Controls;

namespace PoseStudio.App;

/// <summary>Bilder in Reihen wie in einer Galerie: Jedes behält sein Seitenverhältnis, und jede volle Reihe reicht genau über die ganze Breite.</summary>
public sealed class GalleryPanel : Panel
{
    /// <summary>Breite durch Höhe des Bildes.</summary>
    public static readonly AttachedProperty<double> AspectProperty = AvaloniaProperty.RegisterAttached<GalleryPanel, Control, double>("Aspect", 0.75);
    public static double GetAspect(Control c) => c.GetValue(AspectProperty);
    public static void SetAspect(Control c, double value) => c.SetValue(AspectProperty, value);

    static GalleryPanel() => AffectsParentMeasure<GalleryPanel>(AspectProperty);

    /// <summary>Angestrebte Höhe einer Reihe.</summary>
    public double RowHeight { get; init; } = 220;
    public double Gap { get; init; } = 10;

    private readonly List<(Control Child, Rect Place)> _places = new();

    // Sehr schmale oder breite Bilder werden beschnitten, damit sie die Reihe nicht sprengen
    private static double Of(Control c) => Math.Clamp(GetAspect(c), 0.4, 2.6);

    private double Lay(double width)
    {
        _places.Clear(); width = Math.Floor(width); double y = 0; var row = new List<Control>();
        double HeightFor(int n, double sum) => (width - Gap * (n - 1)) / sum;
        void Place(double h)
        {
            // Ganze Punkte, sonst rundet Avalonia einzelne Kacheln über den Rand
            double x = 0, to = Math.Round(h); foreach (var c in row) { double w = Of(c) * h, left = Math.Round(x); _places.Add((c, new Rect(left, y, Math.Round(x + w) - left, to))); x += w + Gap; }
            y += to + Gap; row.Clear();
        }
        foreach (var c in Children.Where(c => c.IsVisible))
        {
            double sum = row.Sum(Of), with = HeightFor(row.Count + 1, sum + Of(c));
            // Reihe wäre mit diesem Bild zu niedrig: ohne es abschließen, wenn das näher an der Wunschhöhe liegt
            if (row.Count > 0 && with < RowHeight && HeightFor(row.Count, sum) - RowHeight < RowHeight - with) Place(HeightFor(row.Count, sum));
            row.Add(c); double now = HeightFor(row.Count, row.Sum(Of)); if (now <= RowHeight) Place(now);
        }
        // Die letzte, angefangene Reihe nicht aufblasen
        if (row.Count > 0) Place(Math.Min(RowHeight, HeightFor(row.Count, row.Sum(Of))));
        return Math.Max(0, y - Gap);
    }

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsFinite(available.Width) ? available.Width : 1000, height = Lay(width);
        foreach (var (c, r) in _places) c.Measure(r.Size);
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        Lay(final.Width); foreach (var (c, r) in _places) c.Arrange(r);
        return final;
    }
}