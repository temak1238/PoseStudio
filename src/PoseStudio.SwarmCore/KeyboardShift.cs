namespace PoseStudio.Swarm;

/// <summary>Tablet: wie weit die Seite hoch muss, damit das Textfeld über Tastatur und Tag-Vorschlägen steht. Android schiebt nur die
/// Schreibzeile über die Tastatur und weiß nichts von der Vorschlagsleiste darüber. Alle Werte in Bildschirm-Pixeln, von oben gemessen.</summary>
public static class KeyboardShift
{
    /// <param name="boxTop">Oberkante des Feldes (ohne unsere Verschiebung).</param>
    /// <param name="boxBottom">Unterkante des Feldes (ohne unsere Verschiebung).</param>
    /// <param name="caretTop">Oberkante der Schreibzeile (ohne unsere Verschiebung).</param>
    /// <param name="caretBottom">Unterkante der Schreibzeile (ohne unsere Verschiebung).</param>
    /// <param name="top">Ab hier ist Platz (unter der Statusleiste).</param>
    /// <param name="bottom">Bis hier ist Platz (Oberkante der Vorschlagsleiste).</param>
    /// <param name="margin">Abstand zur Leiste.</param>
    /// <returns>Verschiebung nach oben, 0 = passt schon.</returns>
    public static float Compute(float boxTop, float boxBottom, float caretTop, float caretBottom, float top, float bottom, float margin)
    {
        float free = bottom - margin;
        if (free <= top) return 0;
        // passt das ganze Feld in den freien Bereich, ganz zeigen; ein großes Feld nur bis zur Schreibzeile
        float need = boxBottom - boxTop <= free - top ? boxBottom - free : caretBottom - free;
        // die Schreibzeile darf dabei oben nicht verschwinden
        return Math.Clamp(need, 0, Math.Max(0, caretTop - top));
    }
}
