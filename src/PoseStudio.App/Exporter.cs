using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Bilder der Szene in den gewählten Formaten und die Vorlage für die heutige Swarm-App.</summary>
internal static class Exporter
{
    /// <summary>Ein Bild, das noch kodiert werden muss.</summary>
    public sealed record Raw(string Name, byte[] Data, int Width, int Height, bool Png, bool Gray = false)
    {
        public byte[] Encode(int quality) => Gray ? Images.EncodeGray(Data, Width, Height) : Images.Encode(Data, Width, Height, Png, quality);
    }

    public static (int W, int H, string Tag) Size(AspectFormat f, ExportSettings e) { var (w, h) = f.PixelSize(e.LongSide, e.Width, e.Height); return (w, h, f.IsCustom || f.Fixed ? $"{w}x{h}" : f.Key); }

    public static string Stamp() => DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);

    /// <summary>Hervorhebung ausblenden, solange gezeichnet wird: Sie soll nie im Bild stehen.</summary>
    private static T Clean<T>(Scene s, Func<T> work)
    {
        var a = s.Active; var sel = a?.Selected; bool prop = a?.PropSelected == true;
        a?.Select(null); a?.SelectProp(false);
        try { return work(); } finally { a?.Select(sel); a?.SelectProp(prop); }
    }

    public static List<Raw> Render(SceneRenderer r, Scene s, ExportSettings e, AspectFormat f, string stamp) => Clean(s, () =>
    {
        var (w, h, tag) = Size(f, e); string name = $"{Folders.SafeName(e.Name)}_{stamp}_{tag}"; var list = new List<Raw>();
        if (e.Image)
        {
            var o = s.Options(true); o.FloorBase = o.Background;
            if (e.Png && e.Transparent) { o.Transparent = true; o.Set = new SetSettings(); o.BackgroundImage = null; }
            list.Add(new Raw(name + (e.Png ? ".png" : ".jpg"), r.RenderImage(s.Figures, s.Camera, o, w, h), w, h, e.Png));
        }
        if (e.Pose3D) list.Add(new Raw(name + "_cn3dpose.png", r.RenderControl(s.Figures, s.Camera, false, w, h), w, h, true));
        if (e.Regions) list.Add(new Raw(name + "_cnregions.png", r.RenderControl(s.Figures, s.Camera, true, w, h), w, h, true));
        return list;
    });

    /// <summary>Alle Bilder einer Swarm-Vorlage (gleiche Dateien wie „An Tablet“ im Windows-Programm).</summary>
    public static (List<Raw> Images, byte[] Info) RenderTemplate(SceneRenderer r, Scene s, double aspect) => Clean(s, () =>
    {
        var (w, h) = new SwarmSettings { SideLength = 1280 }.SizeFor(aspect); var list = new List<Raw>();
        for (int look = 0; look < TabletTemplate.InitFiles.Length; look++) list.Add(new Raw(TabletTemplate.InitFiles[look], r.RenderImage(s.Figures, s.Camera, s.Options(true, look), w, h), w, h, false));
        list.Add(new Raw(TabletTemplate.PoseFile, r.RenderControl(s.Figures, s.Camera, false, w, h), w, h, true));
        list.Add(new Raw(TabletTemplate.RegionsFile, r.RenderControl(s.Figures, s.Camera, true, w, h), w, h, true));
        list.Add(new Raw(TabletTemplate.MaskFile, r.RenderMask(s.Figures, s.Camera, s.Light, w, h), w, h, true, true));
        double elevation = Math.Asin(Math.Clamp(s.Camera.LookDirection.Y, -1, 1)) * 180 / Math.PI;
        var info = new TabletTemplate.Info { Horizon = NoiseMixer.HorizonRow(h, elevation, s.Camera.VerticalFov) / h, Views = ViewTags.Of(s.Figures, s.Camera) };
        return (list, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(info)));
    });

    // ================================================================= Dialog

    /// <summary>Alle Einstellungen des Exports; geändert wird direkt in <paramref name="e"/>.</summary>
    public static Control Panel(Settings settings, ExportSettings e, Folders folders, IHost host)
    {
        CheckBox Check(string text, Func<bool> get, Action<bool> set) { var c = new CheckBox { Content = text, IsChecked = get(), MinHeight = 40 }; c.IsCheckedChanged += (_, _) => set(c.IsChecked == true); return c; }
        Control Formats(bool fixedSize)
        {
            var p = new WrapPanel { ItemWidth = 190 };
            foreach (var f in AspectFormat.All.Where(f => f.Fixed == fixedSize)) p.Children.Add(Check(f.Name, () => e.Formats.Contains(f.Key), on => { e.Formats.Remove(f.Key); if (on) e.Formats.Add(f.Key); }));
            return p;
        }
        NumberSlider Number(string label, int min, int max, int value, Action<int> set, int slider) { var n = new NumberSlider(label, min, max, value, slider); n.ValueChanged += set; return n; }
        var name = new TextBox { Text = e.Name, MinHeight = 44, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center }; name.TextChanged += (_, _) => e.Name = name.Text ?? "";
        var quality = Number("JPG-Qualität", 50, 100, e.Quality, v => e.Quality = v, 100); quality.IsVisible = !e.Png;
        var clear = Check("Durchsichtiger Hintergrund (ohne Kulisse und Hintergrundbild)", () => e.Transparent, v => e.Transparent = v); clear.IsVisible = e.Png;
        var type = new Chips("Dateiformat", ["JPG", "PNG"], 2, e.Png ? 1 : 0); type.Picked += i => { e.Png = i == 1; quality.IsVisible = !e.Png; clear.IsVisible = e.Png; };
        var folder = Kit.Text(folders.Label, "dim");
        var choose = Kit.Button("Ordner wählen …", () => host.Run(async () => { if (await folders.ChooseAsync()) folder.Text = folders.Label; }));
        const string area = "Export";
        return new ScrollViewer { Content = new StackPanel { Margin = new Avalonia.Thickness(0, 0, 14, 0), Children = {
            new Section(settings, area, "Datei", Kit.Labeled("Dateiname", name), type, quality, clear, new StackPanel { Spacing = 6, Children = { Kit.Text("Ordner"), folder, choose } }),
            new Section(settings, area, "Seitenverhältnisse", Formats(false), Number("Lange Seite in Pixeln", 64, 8192, e.LongSide, v => e.LongSide = v, 4096),
                Number("Benutzerdefiniert: Breite", 16, 8192, e.Width, v => e.Width = v, 4096), Number("Benutzerdefiniert: Höhe", 16, 8192, e.Height, v => e.Height = v, 4096)),
            new Section(settings, area, "KI-Auflösungen (SDXL, feste Pixel)", Formats(true)),
            new Section(settings, area, "Bilder", Check("Normales Bild", () => e.Image, v => e.Image = v), Check("ControlNet 3D-Pose (anima_3dpose)", () => e.Pose3D, v => e.Pose3D = v), Check("Regionen-Karte (anima_regional)", () => e.Regions, v => e.Regions = v)),
            new Section(settings, area, "Boden", Check("Boden mit Raster", () => e.Floor, v => e.Floor = v), Check("Schatten am Boden", () => e.Shadow, v => e.Shadow = v), Kit.Text("Gilt nur ohne Kulisse.", "dim")) } } };
    }
}
