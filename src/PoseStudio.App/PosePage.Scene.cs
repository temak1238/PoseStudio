using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.App;

/// <summary>Reiter „Szene“ und „Kamera“.</summary>
internal sealed partial class PosePage
{
    private static readonly string[] BackColors = ["#FFFFFF", "#EEEEEE", "#E6E6E6", "#9E9E9E", "#3A3A3A", "#000000", "#00B140", "#2B6CB0"];
    private static readonly string[] RoomColors = ["#D9D5CE", "#FFFFFF", "#BDBDBD", "#5A5F68", "#2B2B2E", "#C8D4E8", "#CFE0CF", "#E8D3C8", "#E9DDB8"];
    private static readonly (string Id, string Name)[] RoomFloors = [("Wood", "Holzdielen"), ("Tiles", "Fliesen"), ("Concrete", "Beton"), ("Carpet", "Teppich")];
    private static readonly (ImageStretch Mode, string Name)[] Stretches = [(ImageStretch.UniformToFill, "Füllen (zuschneiden)"), (ImageStretch.Uniform, "Einpassen"), (ImageStretch.Fill, "Strecken"), (ImageStretch.None, "Originalgröße")];

    private void Apply(Action change) { change(); Scene.Raise(); }

    public void UseSet(SetType type) => Apply(() =>
    {
        _s.Set.Type = type; View.Governor.Reset();
        // Eine Studiolampe kann nicht unter dem Boden stehen
        if (!DayLight.Natural(type) && _s.Light.Elevation < DayLight.LampMin) _s.Light.Elevation = 45;
    });

    private void FillSet(Group g)
    {
        SetSettings S() => _s.Set; bool Room() => S().Type == SetType.Room; bool Walls() => S().Type is SetType.Room or SetType.Studio;
        g.Add(g.Bind.Combo("Kulisse", SetSettings.Types.Select(t => t.Name), () => Array.FindIndex(SetSettings.Types, t => t.Type == S().Type), i => UseSet(SetSettings.Types[i].Type)),
            g.Bind.When(g.Bind.Color("Wandfarbe", () => G.Color.Parse(S().Color, G.Colors.White), c => Apply(() => S().Color = Scene.Hex(c)), RoomColors), Walls),
            g.Bind.When(g.Bind.Slider("Abstand der Rückwand in cm", 120, 1200, () => S().WallDistance * 100, v => Apply(() => S().WallDistance = v / 100), late: true), Walls),
            g.Bind.When(g.Bind.Slider("Raumbreite in cm", 300, 1400, () => S().RoomWidth * 100, v => Apply(() => S().RoomWidth = v / 100), late: true), Room),
            g.Bind.When(Kit.Labeled("Bodenbelag", g.Bind.Combo("Bodenbelag", RoomFloors.Select(f => f.Name), () => Math.Max(0, Array.FindIndex(RoomFloors, f => f.Id == S().Floor)), i => Apply(() => S().Floor = RoomFloors[i].Id))), Room),
            g.Bind.When(g.Bind.Switch("Eingerichtet (Möbel, Vorhänge, Teppich)", () => S().Furnished, v => Apply(() => S().Furnished = v)), Room));
    }

    private void FillLook(Group g) => g.Add(g.Bind.Chips("Darstellung", Looks, 2, () => LookIndex, i => LookIndex = i),
        g.Bind.When(g.Bind.Slider("Konturstärke", 0, 80, () => _s.Light.OutlineWidth * 10, v => Apply(() => _s.Light.OutlineWidth = v / 10)), () => _s.Light.Toon));

    private void FillLight(Group g)
    {
        LightSettings L() => _s.Light; bool Sun() => DayLight.Natural(_s.Set.Type);
        void From(double azimuth, double elevation) => Apply(() => { L().Azimuth = Scene.Angle(azimuth + (L().FollowCamera ? 0 : Scene.Camera.Yaw)); L().Elevation = elevation; });
        g.Add(g.Bind.When(g.Bind.Chips("Tageszeit", DayLight.Times.Select(t => t.Name).ToArray(), 3, () => DayLight.TimeIndex(L().Elevation), i => Apply(() => DayLight.SetTime(L(), i, _s.Set.Type))), Sun),
            Kit.Tiles(2, Kit.Button("Von vorne", () => From(20, 45)), Kit.Button("Seitenlicht", () => From(90, 30)), Kit.Button("Gegenlicht", () => From(180, 35)), Kit.Button("Von oben", () => From(30, 80))),
            g.Bind.Slider("Richtung in Grad", -180, 180, () => Scene.Angle(L().Azimuth), v => Apply(() => L().Azimuth = v)),
            g.Bind.Slider("Höhe in Grad (draußen unter 0 = Nacht)", DayLight.MinElevation, 90, () => L().Elevation, v => Apply(() => L().Elevation = Math.Max(v, DayLight.MinFor(_s.Set.Type)))),
            g.Bind.Slider("Helligkeit in %", 0, 200, () => L().Intensity, v => Apply(() => L().Intensity = v)), g.Bind.Slider("Umgebungslicht in %", 0, 100, () => L().Ambient, v => Apply(() => L().Ambient = v)),
            g.Bind.Switch("Licht dreht mit der Kamera mit", () => L().FollowCamera, v => Apply(() => { L().Azimuth = Scene.Angle(L().Azimuth + (v ? -1 : 1) * Scene.Camera.Yaw); L().FollowCamera = v; })),
            g.Bind.Switch("Lichtquelle in der Ansicht zeigen", () => L().ShowSource, v => Apply(() => L().ShowSource = v)), Kit.Text("Mit Tastatur: Alt halten und in der Ansicht ziehen bewegt das Licht.", "dim"));
    }

    private void FillShadow(Group g)
    {
        LightSettings L() => _s.Light; bool On() => L().CastShadow;
        g.Add(g.Bind.Switch("Schattenwurf (sonst nur weicher Bodenschatten)", On, v => Apply(() => L().CastShadow = v)), g.Bind.When(g.Bind.Slider("Stärke in %", 0, 100, () => L().ShadowStrength, v => Apply(() => L().ShadowStrength = v)), On),
            g.Bind.When(g.Bind.Slider("Weichheit in %", 0, 100, () => L().Softness, v => Apply(() => L().Softness = v)), On));
    }

    private void FillBackground(Group g)
    {
        g.Add(g.Bind.When(Kit.Text("Farbe, Raster und Bodenschatten gelten ohne Kulisse.", "dim"), () => _s.Set.Type != SetType.None),
            g.Bind.Color("Hintergrundfarbe", () => G.Color.Parse(_s.Background, G.Colors.White), c => Apply(() => _s.Background = Scene.Hex(c)), BackColors),
            g.Bind.Switch("Boden mit Raster", () => _s.Floor, v => Apply(() => _s.Floor = v)), g.Bind.Switch("Schatten am Boden", () => _s.Shadow, v => Apply(() => _s.Shadow = v)),
            Kit.Button(_s.BackgroundImage == null ? "Hintergrundbild wählen …" : "Anderes Hintergrundbild …", () => _host.Run(async () =>
            {
                if (await _host.PickFileAsync("Hintergrundbild", FilePickerFileTypes.ImageAll) is not { } f) return;
                await Task.Run(() => Images.Decode(f.Data, 64, false)); _s.BackgroundImage = Images.Import(DataFolder, f.Data); await LoadBackgroundAsync(); _back.Rebuild();
            })));
        if (_s.BackgroundImage != null)
            g.Add(Kit.Labeled("Einpassung", g.Bind.Combo("Einpassung", Stretches.Select(s => s.Name), () => Array.FindIndex(Stretches, s => s.Mode == _s.Stretch), i => Apply(() => _s.Stretch = Stretches[i].Mode))),
                Kit.Button("Hintergrundbild entfernen", () => _host.Run(async () => { _s.BackgroundImage = null; await LoadBackgroundAsync(); _back.Rebuild(); })));
    }

    private async Task LoadBackgroundAsync()
    {
        GlImage? image = null;
        if (_s.BackgroundImage is { } file)
            try { image = await Task.Run(() => { var p = Images.Decode(File.ReadAllBytes(file), 2048, false); return new GlImage { Width = p.Width, Height = p.Height, Rgba = p.Data }; }); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { _s.BackgroundImage = null; _host.Say("Das Hintergrundbild fehlt oder ist beschädigt."); }
        Scene.BackgroundImage = image; Scene.Raise();
    }

    // ================================================================= Kamera

    private void FillViews(Group g)
    {
        void Pitch(double p) => Apply(() => Scene.Camera.Pitch = p);
        g.Add(Kit.Tiles(2, Kit.Button("Vorne", () => Look(0)), Kit.Button("3/4", () => Look(35)), Kit.Button("Seite", () => Look(90)), Kit.Button("Hinten", () => Look(180)), Kit.Button("Von oben", () => Pitch(55)), Kit.Button("Von unten", () => Pitch(-25)),
            Kit.Button("Ganze Figur", () => Scene.FitAll(View.Aspect)), Kit.Button("Porträt", Scene.FitPortrait)));
    }

    private void FillCamera(Group g)
    {
        OrbitCamera C() => Scene.Camera;
        g.Add(g.Bind.Slider("Abstand in cm", OrbitCamera.MinDistance * 100, OrbitCamera.MaxDistance * 100, () => C().Distance * 100, v => Apply(() => Scene.SetDistance(v / 100)), 1000),
            g.Bind.Slider("Brennweite in mm", 14, 200, () => C().FocalLength, v => Scene.SetFocal(v, _s.KeepSize)), g.Bind.Switch("Figur dabei gleich groß halten", () => _s.KeepSize, v => _s.KeepSize = v),
            Kit.Text("Kurz (24–35 mm) wirkt räumlich, lang (85–135 mm) flach wie ein Porträt.", "dim"),
            g.Bind.Slider("Blickhöhe in cm", -50, 250, () => C().Target.Y * 100, v => Apply(() => C().Target = new G.Point3D(C().Target.X, v / 100, C().Target.Z))),
            g.Bind.Slider("Drehung in Grad", -180, 180, () => Scene.Angle(C().Yaw), v => Apply(() => C().Yaw = v)), g.Bind.Slider("Neigung in Grad", -85, 85, () => C().Pitch, v => Apply(() => C().Pitch = v)));
    }

    private void FillFormat(Group g) => g.Add(Kit.Labeled("Format der Ansicht", g.Bind.Combo("Format der Ansicht", FormatNames, () => FormatIndex, i => FormatIndex = i)),
        g.Bind.Switch("Ränder der Exportformate zeigen", () => _s.Guides, v => Apply(() => _s.Guides = v)), g.Bind.Switch("Horizont (Augenhöhe der Kamera) zeigen", () => _s.Set.HorizonLine, v => Apply(() => _s.Set.HorizonLine = v)));
}
