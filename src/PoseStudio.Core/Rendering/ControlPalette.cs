using PoseStudio.Geometry;

namespace PoseStudio.Rendering;

/// <summary>Farben je Figur für die ControlNet-Bilder (kräftig, gut unterscheidbar – wie im Trainingsmaterial).</summary>
public static class ControlPalette
{
    public static readonly Color[] Figures =
    {
        Color.FromRgb(0x9E, 0xA6, 0xF2), Color.FromRgb(0xF2, 0xAE, 0x9C), Color.FromRgb(0xB3, 0xAA, 0x22), Color.FromRgb(0x1E, 0x8F, 0xC0),
        Color.FromRgb(0x8F, 0xD0, 0x7A), Color.FromRgb(0xE0, 0x7A, 0xB8), Color.FromRgb(0xF0, 0xC2, 0x4A), Color.FromRgb(0x7A, 0x5A, 0xD0),
    };
}
