namespace PoseStudio.App;

/// <summary>Hält die 3D-Ansicht beim Bewegen flüssig: Kommt das Gerät nicht nach, wird mit weniger Bildpunkten gezeichnet. In Ruhe immer volle Schärfe.</summary>
public sealed class FrameGovernor
{
    private const double Slow = 24;   // ms je Bild, darüber wirkt eine Bewegung ruckelig
    private double _sum; private int _count; private bool _wasSlow;

    /// <summary>Anteil der Bildpunkte je Richtung während einer Bewegung.</summary>
    public double Quality { get; private set; } = 1;

    /// <param name="gap">Abstand zum vorigen Bild in ms.</param>
    /// <param name="cpu">Davon Rechenzeit des Prozessors (Figur bewegen, Zeichenbefehle); die sinkt mit weniger Bildpunkten nicht.</param>
    public void Frame(double gap, double cpu)
    {
        if (gap > 400) { _sum = 0; _count = 0; return; }   // Pause, keine Bewegung
        _sum += gap - Math.Max(0, cpu - Slow / 2); _count++;
        if (_count < 5) return;
        double avg = _sum / _count; _sum = 0; _count = 0;
        bool slow = avg > Slow && gap > cpu * 1.3;
        // Ein einzelner Ruckler (erste Bilder, anderes Programm) reicht nicht, erst wenn es anhält
        if (slow && _wasSlow) Quality = Math.Max(0.5, Quality - (avg > 2 * Slow ? 0.25 : 0.125));
        _wasSlow = slow;
    }

    /// <summary>Andere Kulisse, Darstellung oder Größe: neu einschätzen.</summary>
    public void Reset() { Quality = 1; _sum = 0; _count = 0; _wasSlow = false; }
}
