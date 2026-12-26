using Avalonia.Controls;
using Avalonia.Threading;
using PoseStudio.Model;
using G = PoseStudio.Geometry;

namespace PoseStudio.App;

/// <summary>Reiter „Figur“, „Kleidung“ und „Haare“.</summary>
internal sealed partial class PosePage
{
    private static readonly (FigureStyle Style, string Name)[] Styles =
    [
        (FigureStyle.AnimeFemale, "Anime – weiblich"), (FigureStyle.AnimeMale, "Anime – männlich"), (FigureStyle.RealFemale, "Realistisch – weiblich"), (FigureStyle.RealMale, "Realistisch – männlich"),
        (FigureStyle.Female, "Mensch – weiblich"), (FigureStyle.Male, "Mensch – männlich"), (FigureStyle.Mannequin, "Gliederpuppe"),
    ];
    private static readonly string[] SkinColors = ["#F2D4C2", "#E3BEA2", "#F8E2D4", "#C68E6A", "#8D5A3B", "#5A3A28", "#D9B88F", "#E4E3E9", "#BDBDBD", "#7A7A7A", "#5C8DD6"];
    private static readonly string[] ClothColors = ["#F4F1EA", "#FFFFFF", "#C8D4E8", "#9FB7D9", "#3E4C6E", "#1F2638", "#2B2B2E", "#7A7A7A", "#8A3346", "#C0392B", "#E67E22", "#F1C40F", "#4E7D45", "#2E8B7A", "#6C4AA0", "#D98BB0", "#4A3A32", "#7A4A25", "#A0784E", "#D9B88F"];
    private static readonly string[] HairColors = ["#151515", "#3A2A20", "#5A3A2A", "#7A4A25", "#A0784E", "#D9B866", "#EBDCB0", "#A33A1E", "#C0392B", "#D98BB0", "#6C4AA0", "#3E4C6E", "#5C8DD6", "#2E8B7A", "#BDBDBD", "#F4F1EA"];

    private FigureData Data => Scene.Active?.GetFigure() ?? new FigureData();
    private static ClothingSettings Cloth(FigureData f) => f.Clothing ??= new ClothingSettings();
    private static HairSettings Hair(FigureData f) => f.HairStyle ??= new HairSettings();

    // ================================================================= Figuren

    private void FillFigures(Group g)
    {
        if (Scene.Figures.Count == 0) return;
        var names = Scene.Figures.Select((f, i) => $"Figur {i + 1} – {Styles.First(s => s.Style == f.Style).Name}{(f.Prop.Active ? " + Objekt" : "")}").ToArray();
        var remove = Kit.Button("Entfernen", () => Scene.RemoveFigure()); remove.IsEnabled = Scene.Figures.Count > 1;
        g.Add(g.Bind.Chips("Figuren", names, 1, () => Scene.ActiveIndex, Scene.Activate), Kit.Tiles(3, Kit.Button("+ Neu", Scene.AddFigure), Kit.Button("Duplizieren", Scene.Duplicate), remove));
    }

    private void FillFigure(Group g)
    {
        if (Scene.Active is not { } m) return;
        var st = m.Style; var faces = FaceKinds.For(st);
        g.Add(Kit.Labeled("Figur", g.Bind.Combo("Figur", Styles.Select(s => s.Name), () => Array.FindIndex(Styles, s => s.Style == Scene.Active!.Style), i => Scene.EditFigure(null, f =>
        {
            var to = Styles[i].Style;
            // Übliche Körpergröße mitwechseln, solange sie niemand verändert hat
            if (to.IsFemale() && Math.Abs(f.Proportions.HeightCm - 180) < 0.5) f.Proportions.HeightCm = 168;
            else if (!to.IsFemale() && Math.Abs(f.Proportions.HeightCm - 168) < 0.5) f.Proportions.HeightCm = 180;
            f.Style = to; if (FaceKinds.For(to).All(x => x.Id != f.Face)) f.Face = FaceKinds.For(to)[0].Id;
        }))));
        if (st.IsReal() || st.IsAnime()) g.Add(Kit.Labeled("Gesicht", g.Bind.Combo("Gesicht", faces.Select(f => f.Name), () => Math.Max(0, Array.FindIndex(faces, f => f.Id == Scene.Active!.Face)), i => Scene.EditFigure(null, f => f.Face = faces[i].Id))));
        g.Add(g.Bind.Color("Körperfarbe", () => Scene.Active!.BodyColor, c => Scene.Edit(null, x => x.BodyColor = c, false), SkinColors));
        if (st != FigureStyle.Mannequin && m.Face != FaceKinds.None)
            g.Add(g.Bind.Color("Augenfarbe", () => G.Color.Parse(Scene.Active!.GetFigure().EyeColor ?? "", Mannequin.DefaultEyeColor), c => Scene.EditFigure(null, f => f.EyeColor = Scene.Hex(c)), FaceKinds.EyePresets));
        g.Add(Kit.Button("Standardfarben", () =>
        {
            Scene.EditFigure("farben", f => f.EyeColor = null);
            Scene.Edit("farben", x => x.BodyColor = Scene.StandardColor(x.Style, x.Face), false);
        }), g.Bind.Switch("Sitzblock unter sitzender Figur", () => Data.SeatBlock, v => Scene.EditFigure(null, f => f.SeatBlock = v)));
    }

    private void Prop(Group g, string label, double min, double max, Func<Proportions, double> get, Action<Proportions, double> set) =>
        g.Add(g.Bind.Slider(label, min, max, () => Scene.Active is { } m ? get(m.Proportions) : 100, v => Scene.EditFigure("körper/" + label, f => set(f.Proportions, v)), late: true));

    private void FillProportions(Group g)
    {
        Prop(g, "Körpergröße in cm", 50, 230, p => p.HeightCm, (p, v) => p.HeightCm = v); Prop(g, "Armlänge in %", 70, 130, p => p.Arm, (p, v) => p.Arm = v); Prop(g, "Beinlänge in %", 70, 130, p => p.Leg, (p, v) => p.Leg = v);
        Prop(g, "Oberkörper in %", 75, 125, p => p.Torso, (p, v) => p.Torso = v); Prop(g, "Schulterbreite in %", 75, 130, p => p.Shoulder, (p, v) => p.Shoulder = v); Prop(g, "Kopfgröße in %", 75, 140, p => p.Head, (p, v) => p.Head = v);
        Prop(g, "Körperbau in %", 70, 150, p => p.Build, (p, v) => p.Build = v);
        g.Add(Kit.Button("Proportionen zurücksetzen", () => Scene.EditFigure(null, f => { var p = f.Proportions; p.HeightCm = f.Style.IsFemale() ? 168 : 180; p.Arm = p.Leg = p.Torso = p.Shoulder = p.Head = p.Build = 100; })));
    }

    private void FillShape(Group g)
    {
        g.Add(g.Bind.When(Kit.Text("Wirkt nicht auf die Gliederpuppe.", "dim"), () => Scene.Active?.Style == FigureStyle.Mannequin));
        Prop(g, "Brust in %", 30, 220, p => p.Bust, (p, v) => p.Bust = v); Prop(g, "Taille in %", 70, 140, p => p.Waist, (p, v) => p.Waist = v); Prop(g, "Hüfte in %", 75, 150, p => p.Hips, (p, v) => p.Hips = v);
        Prop(g, "Gesäß in %", 60, 170, p => p.Glutes, (p, v) => p.Glutes = v); Prop(g, "Bauch in %", 70, 180, p => p.Belly, (p, v) => p.Belly = v); Prop(g, "Oberschenkel in %", 70, 160, p => p.Thighs, (p, v) => p.Thighs = v);
        Prop(g, "Waden in %", 70, 160, p => p.Calves, (p, v) => p.Calves = v); Prop(g, "Oberarme in %", 70, 170, p => p.UpperArms, (p, v) => p.UpperArms = v); Prop(g, "Halslänge in %", 60, 150, p => p.Neck, (p, v) => p.Neck = v);
        Prop(g, "Handgröße in %", 75, 130, p => p.Hands, (p, v) => p.Hands = v);
        g.Add(Kit.Button("Körperform zurücksetzen", () => Scene.EditFigure(null, f => { var p = f.Proportions; p.Bust = p.Waist = p.Hips = p.Glutes = p.Belly = p.Thighs = p.Calves = p.UpperArms = p.Neck = p.Hands = 100; })));
    }

    // ================================================================= Objekt in der Hand

    private static readonly (PropType Type, string Name)[] PropTypes = [(PropType.None, "Keins"), (PropType.Sword, "Schwert"), (PropType.Wand, "Zauberstab"), (PropType.Stick, "Stock"), (PropType.Staff, "Langer Stab"), (PropType.Spear, "Speer")];
    private static readonly (HoldMode Mode, string Name)[] Holds = [(HoldMode.Right, "Rechte Hand"), (HoldMode.Left, "Linke Hand"), (HoldMode.BothRightTop, "Beide Hände (rechte oben)"), (HoldMode.BothLeftTop, "Beide Hände (linke oben)")];

    private void EditProp(string? key, Action<PropSettings> change) => Scene.Edit(key, m => { var p = m.Prop; change(p); p.Clamp(); m.SetProp(p); });

    private void FillProp(Group g)
    {
        PropSettings P() => Scene.Active?.Prop ?? new PropSettings();
        g.Add(g.Bind.Combo("Objekt", PropTypes.Select(p => p.Name), () => Array.FindIndex(PropTypes, p => p.Type == P().Type), i => EditProp(null, p => { bool was = p.Active; p.Type = PropTypes[i].Type; if (p.Active && !was) p.ApplyDefaultPlacement(); })));
        g.Add(g.Bind.When(Kit.Text("Die Hände greifen von selbst. Am Objekt ziehen verschiebt es, mit Umschalt dreht es sich.", "dim"), () => !P().Active));
        var on = new StackPanel { Spacing = 14 }; g.Add(g.Bind.When(on, () => P().Active));
        on.Children.Add(Kit.Labeled("Halten mit", g.Bind.Combo("Halten mit", Holds.Select(h => h.Name), () => Array.FindIndex(Holds, h => h.Mode == P().Hold), i => EditProp(null, p => { p.Hold = Holds[i].Mode; p.ApplyDefaultPlacement(); }))));
        on.Children.Add(Kit.Button("Standardposition", () => EditProp(null, p => p.ApplyDefaultPlacement())));
        NumberSlider A(string label, double min, double max, Func<PropSettings, double> get, Action<PropSettings, double> set) { var n = g.Bind.Slider(label, min, max, () => get(P()), v => EditProp("objekt/" + label, p => set(p, v))); on.Children.Add(n); return n; }
        A("Vor/zurück in cm", -100, 120, p => p.Z, (p, v) => p.Z = v); A("Höhe in cm", -150, 120, p => p.Y, (p, v) => p.Y = v); A("Links/rechts in cm", -120, 120, p => p.X, (p, v) => p.X = v);
        A("Spitze vor/zurück in Grad", -180, 180, p => p.Pitch, (p, v) => p.Pitch = v); A("Spitze seitlich in Grad", -90, 90, p => p.Tilt, (p, v) => p.Tilt = v); A("Drehen in Grad", -180, 180, p => p.Yaw, (p, v) => p.Yaw = v);
        A("Um eigene Achse in Grad", -180, 180, p => p.Roll, (p, v) => p.Roll = v); g.Bind.When(A("Griffabstand in cm", 8, 80, p => p.GripSpacing, (p, v) => p.GripSpacing = v), () => P().TwoHanded);
    }

    // ================================================================= Kleidung

    private void FillClothes(Group g)
    {
        if (Scene.Active is not { } m) return;
        if (m.Style == FigureStyle.Mannequin) { g.Add(Kit.Text("Die Gliederpuppe trägt keine Kleidung. Wähle unter „Figur“ eine andere.", "dim")); return; }
        void Row(string label, IReadOnlyList<(string Id, string Name)> items, Func<ClothingSettings, string> get, Action<ClothingSettings, string> set, Func<ClothingSettings, string> color, Action<ClothingSettings, string> setColor)
        {
            g.Add(Kit.Labeled(label, g.Bind.Combo(label, items.Select(i => i.Name), () => Math.Max(0, items.ToList().FindIndex(i => i.Id == get(Scene.Active!.Clothing))), i => Scene.EditFigure(null, f => set(Cloth(f), items[i].Id)))),
                g.Bind.Color("Farbe " + label, () => G.Color.Parse(color(Scene.Active!.Clothing), G.Colors.Gray), c => Scene.EditFigure(null, f => setColor(Cloth(f), Scene.Hex(c))), ClothColors));
        }
        void Outfit(string top, string bottom, string shoes) => Scene.EditFigure(null, f => { var c = Cloth(f); c.Top = top; c.Bottom = bottom; c.Shoes = shoes; });
        if (m.Style.IsReal())
        {
            (string, string)[] Slot(string slot) => [("none", "Keins"), .. MhCloth.All.Where(c => c.Slot == slot).OrderBy(c => c.Name).Select(c => (c.Id, c.Name))];
            Row("Oberteil", Slot("top"), c => c.RealTop, (c, v) => c.RealTop = v, c => c.TopColor, (c, v) => c.TopColor = v); Row("Unterteil oder Kleid", Slot("bottom"), c => c.RealBottom, (c, v) => c.RealBottom = v, c => c.BottomColor, (c, v) => c.BottomColor = v);
            Row("Strümpfe", Slot("legs"), c => c.RealLegs, (c, v) => c.RealLegs = v, c => c.LegsColor, (c, v) => c.LegsColor = v); Row("Schuhe", Slot("shoes"), c => c.RealShoes, (c, v) => c.RealShoes = v, c => c.ShoeColor, (c, v) => c.ShoeColor = v);
            Row("Kopfbedeckung", Slot("hat"), c => c.RealHat, (c, v) => c.RealHat = v, c => c.HatColor, (c, v) => c.HatColor = v);
            g.Add(Kit.Button("Alles ausziehen", () => Scene.EditFigure(null, f => { var c = Cloth(f); c.RealTop = c.RealBottom = c.RealLegs = c.RealShoes = c.RealHat = "none"; })), Kit.Text("Kleidung aus den MakeHuman-Asset-Packs (CC0), passt sich Körper und Pose an.", "dim"));
            return;
        }
        g.Add(Kit.Tiles(2, Kit.Button("Kleid", () => Outfit("none", "kleid", "schuhe")), Kit.Button("Schuluniform", () => Outfit("tshirt", "minirock", "socken")), Kit.Button("Freizeit", () => Outfit("langarm", "hose", "schuhe")), Kit.Button("Ohne", () => Outfit("none", "none", "none"))));
        Row("Oberteil", TopDef.All.Select(t => (t.Id, t.Name)).ToArray(), c => c.Top, (c, v) => c.Top = v, c => c.TopColor, (c, v) => c.TopColor = v);
        Row("Unterteil oder Kleid", BottomDef.All.Select(t => (t.Id, t.Name)).ToArray(), c => c.Bottom, (c, v) => c.Bottom = v, c => c.BottomColor, (c, v) => c.BottomColor = v);
        Row("Schuhe", ShoeDef.All.Select(t => (t.Id, t.Name)).ToArray(), c => c.Shoes, (c, v) => c.Shoes = v, c => c.ShoeColor, (c, v) => c.ShoeColor = v);
        g.Add(g.Bind.Slider("Weite von Rock und Kleid in %", 40, 220, () => Scene.Active!.Clothing.Fullness, v => Scene.EditFigure("weite", f => Cloth(f).Fullness = v), late: true));
    }

    // ================================================================= Haare

    /// <summary>Eigene Strähnen-Frisur: Pony, Länge, Fülle und Wellen sind einstellbar.</summary>
    private bool Strands => Scene.Active is { } m && (m.Style.IsReal() ? m.HairStyle.MhHair == "none" && m.HairStyle.Style != "auto" : m.Style != FigureStyle.Mannequin || m.HairStyle.Style != "auto");

    private NumberSlider HairSlider(Group g, string label, double min, double max, Func<HairSettings, double> get, Action<HairSettings, double> set) =>
        g.Bind.Slider(label, min, max, () => Scene.Active is { } m ? get(m.HairStyle) : min, v => Scene.EditFigure("haar/" + label, f => set(Hair(f), v)), late: true);

    private void FillHair(Group g)
    {
        if (Scene.Active is not { } m) return;
        var options = HairOption.For(m.Style); var bangs = BangsDef.All.ToArray();
        void Use(HairOption o) => Scene.EditFigure(null, f => { f.Hair = true; Hair(f).MhHair = o.MhHair; Hair(f).Style = o.Style; });
        g.Add(g.Bind.Combo("Frisur", options.Select(o => o.Name), () => HairOption.IndexOf(options, Scene.Active!.HairStyle, Scene.Active!.Style), i => Use(options[i])),
            Kit.Button("Mit Bildern wählen …", () => _host.Run(async () =>
            {
                var look = Scene.ToData(Scene.Active!); var now = options[HairOption.IndexOf(options, Scene.Active!.HairStyle, Scene.Active!.Style)];
                if (await _host.ShowAsync("Frisur wählen", new TilePicker(_host, options.Select(o => new Tile(o.Name, o.Category, o, stop => _thumbs.HairAsync(look, o, stop))), 130, 130, now), true, ("Abbrechen", null)) is HairOption pick) Use(pick);
            })),
            g.Bind.Switch("Haare zeigen", () => Data.Hair, v => Scene.EditFigure(null, f => f.Hair = v)),
            g.Bind.Color("Haarfarbe", () => Scene.Active!.HairColor, c => Scene.Edit(null, x => x.HairColor = c, false), HairColors));
        var own = new StackPanel { Spacing = 14, Children = {
            Kit.Labeled("Pony", g.Bind.Combo("Pony", bangs.Select(b => b.Name), () => Math.Max(0, Array.FindIndex(bangs, b => b.Id == Scene.Active!.HairStyle.Bangs)), i => Scene.EditFigure(null, f => Hair(f).Bangs = bangs[i].Id))),
            HairSlider(g, "Länge in %", 40, 180, h => h.Length, (h, v) => h.Length = v), HairSlider(g, "Fülle in %", 50, 200, h => h.Volume, (h, v) => h.Volume = v), HairSlider(g, "Wellen in %", 0, 100, h => h.Wave, (h, v) => h.Wave = v),
            HairSlider(g, "Unordnung in %", 0, 100, h => h.Messiness, (h, v) => h.Messiness = v), Kit.Button("Strähnen neu würfeln", () => Scene.EditFigure(null, f => Hair(f).Seed = Hair(f).Seed % 9999 + 1)) } };
        g.Add(g.Bind.When(own, () => Strands), g.Bind.When(Kit.Text("Feste Frisur aus dem MakeHuman-Pack (CC0). Einstellbar und beweglich sind die Strähnen-Frisuren weiter unten in der Liste.", "dim"), () => Scene.Active!.Style.IsReal() && !Strands));
    }

    private void FillWind(Group g)
    {
        void Preset(double wind, double direction, double lift) => Scene.EditFigure(null, f => { var h = Hair(f); h.Wind = wind; h.WindDirection = direction; h.Lift = lift; });
        g.Add(Kit.Tiles(3, Kit.Button("Still", () => Preset(0, 0, 0)), Kit.Button("Brise", () => Preset(25, 30, 0)), Kit.Button("Wind", () => Preset(65, 70, 0)), Kit.Button("Sturm", () => Preset(100, 20, 10)), Kit.Button("Sprung", () => Preset(15, 0, 75))),
            HairSlider(g, "Wind in %", 0, 100, h => h.Wind, (h, v) => h.Wind = v), HairSlider(g, "Wehrichtung in Grad", -180, 180, h => h.WindDirection, (h, v) => h.WindDirection = v), HairSlider(g, "Schwung in %", 0, 100, h => h.Lift, (h, v) => h.Lift = v),
            Kit.Text("Gilt auch für Röcke und Kleider. 0° weht nach hinten, 90° zur linken Seite der Figur, 180° nach vorne.", "dim"));
    }
}
