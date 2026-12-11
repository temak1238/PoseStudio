namespace PoseStudio.Model;

/// <summary>Eine wählbare Frisur: eigene Strähnen-Frisur (Style) oder MakeHuman-Frisur (MhHair) bzw. bewegliche Zöpfe
/// der realistischen Figur (MhHair "none" + Style). Gemeinsame Liste für Windows-Programm und Tablet.</summary>
public sealed record HairOption(string Name, string Category, string MhHair, string Style)
{
    public const string Standard = "Standard (nach Figur)";

    /// <summary>Frisuren für einen Figurenstil. Realistisch: MakeHuman-Frisuren und bewegliche Zöpfe; sonst eigene Frisuren.</summary>
    public static List<HairOption> For(FigureStyle style)
    {
        var list = new List<HairOption> { new(Standard, "Standard", "auto", "auto") };
        if (style.IsReal())
        {
            foreach (var c in MhCloth.All.Where(c => c.Slot == "hair").OrderBy(c => c.Name))
                list.Add(new HairOption(c.Name, "MakeHuman", c.Id, "auto"));
            foreach (var id in Mannequin.TiedStyles)
                if (HairStyleDef.Find(id) is { } d)
                    list.Add(new HairOption(d.Name + " (beweglich)", "Zöpfe (beweglich)", "none", id));
        }
        else
            foreach (var d in HairStyleDef.All)
                list.Add(new HairOption(d.Name, "Strähnen", "auto", d.Id));
        return list;
    }

    /// <summary>Index der aktuellen Frisur in der Liste.</summary>
    public static int IndexOf(IReadOnlyList<HairOption> list, HairSettings h, FigureStyle style)
    {
        var l = list.ToList();
        int i = style.IsReal()
            ? h.MhHair == "none" ? l.FindIndex(c => c.MhHair == "none" && c.Style == h.Style) : l.FindIndex(c => c.MhHair == h.MhHair)
            : l.FindIndex(c => c.Style == h.Style);
        return Math.Max(0, i);
    }
}
