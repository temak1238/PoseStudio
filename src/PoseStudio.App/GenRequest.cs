using System.Globalization;
using System.Text.Json.Nodes;
using PoseStudio.Render;
using PoseStudio.Rendering;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Woher Bildausschnitt und Pose kommen.</summary>
public enum GenSource { Scene, Image, PromptOnly }

/// <summary>Baut aus Einstellungen und Szene den Auftrag für SwarmUI.</summary>
public static class GenRequest
{
    /// <summary>Bilder der Szene für einen Auftrag; null = nicht gebraucht.</summary>
    public sealed record SceneImages(int W, int H, byte[]? Init, byte[]? Mask, double Horizon, byte[]? Control, IReadOnlyList<FigureRegions.Region>? Regions, IReadOnlyList<string>? Views);

    public static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Url(byte[] data) => $"data:image/{(data is [0x89, ..] ? "png" : data.Length > 11 && data[8] == 'W' ? "webp" : "jpeg")};base64,{Convert.ToBase64String(data)}";
    public static (string Name, string Preprocessor, string[] ModelHints) Kind(int i) => SwarmSettings.ImageControlKinds[Math.Clamp(i, 0, SwarmSettings.ImageControlKinds.Length - 1)];

    /// <summary>Alles aus der Szene in einem Zug zeichnen (nichts darf sich dazwischen bewegen). Läuft mit dem Renderer der Ansicht.</summary>
    public static SceneImages Render(SceneRenderer r, Scene scene, SwarmSettings s, int w, int h) => Exporter.Clean(scene, () =>
    {
        bool own = s.UseInitImage && !s.InitFromFile; byte[]? init = null, mask = null, control = null;
        if (own)
        {
            init = r.RenderImage(scene.Figures, scene.Camera, scene.Options(true, s.Look), w, h);
            if (s.InitNoiseSettings().Active) mask = r.RenderMask(scene.Figures, scene.Camera, scene.Light, w, h);
        }
        if (s.UseControlNet && !(s.ControlFromImage && s.ControlFile != null))
            // Linien und Skizze liest der Preprocessor am besten aus der Strichzeichnung, Tiefe und Pose aus dem normalen Bild
            control = s.ControlFromImage ? r.RenderImage(scene.Figures, scene.Camera, scene.Options(true, s.TemplateControlKind <= 1 ? 3 : 0), w, h) : r.RenderControl(scene.Figures, scene.Camera, s.ControlRegions, w, h);
        IReadOnlyList<FigureRegions.Region>? regions = null;
        if (s.Regional && scene.Figures.Count >= 2) regions = Regions(r, scene, w, h);
        double elevation = Math.Asin(Math.Clamp(scene.Camera.LookDirection.Y, -1, 1)) * 180 / Math.PI;
        return new SceneImages(w, h, init, mask, NoiseMixer.HorizonRow(h, elevation, scene.Camera.VerticalFov), control, regions, ViewTags.Of(scene.Figures, scene.Camera));
    });

    /// <summary>Wo stehen die Figuren im Bild? Aus der Regionen-Karte gelesen.</summary>
    public static List<FigureRegions.Region> Regions(SceneRenderer r, Scene scene, int w, int h)
    {
        int rw = Math.Max(64, w / 2), rh = Math.Max(64, h / 2); var px = r.RenderControl(scene.Figures, scene.Camera, true, rw, rh); var argb = new int[rw * rh];
        for (int i = 0; i < argb.Length; i++) argb[i] = unchecked((int)0xFF000000) | px[i * 4] << 16 | px[i * 4 + 1] << 8 | px[i * 4 + 2];
        return FigureRegions.Detect(argb, rw, rh, Math.Min(scene.Figures.Count, FigureRegions.Palette.Length));
    }

    /// <summary>Eigenes Bild auf das Ausgabeformat bringen, auf Wunsch mit gleichmäßigem Rauschen.</summary>
    public static byte[] Fit(byte[] file, int w, int h, NoiseSettings noise)
    {
        var p = Images.Decode(file, 8192, false); var (x, y, cw, ch) = InitFit.Crop(p.Width, p.Height, w, h);
        var px = Images.Resize(p, x, y, cw, ch, w, h);
        if (noise.Active) NoiseMixer.Apply(px, w, h, null, SwarmSettings.NoHorizon, noise);
        return Images.Encode(px, w, h, false, 93);
    }

    /// <param name="s">Arbeitskopie der Einstellungen (wird verändert).</param>
    /// <param name="scene">Bilder der Szene bei <see cref="GenSource.Scene"/>.</param>
    /// <param name="image">Eigenes Bild bei <see cref="GenSource.Image"/>.</param>
    public static (JsonObject Params, string What) Build(SwarmSettings s, GenSource source, int w, int h, SceneImages? scene, byte[]? image, string family)
    {
        string init = "", what = $"{w}×{h}"; string? control = null;
        byte[] Read(string file, string name) => File.Exists(file) ? File.ReadAllBytes(file) : throw new InvalidOperationException($"{name} fehlt. Bitte im Reiter „Vorlage“ ein Bild wählen.");
        switch (source)
        {
            case GenSource.Scene when scene != null:
                if (s.UseInitImage && s.InitFromFile) { init = Url(Fit(Read(s.InitFile, "Das eigene Init-Bild"), w, h, s.InitFileNoiseSettings())); what += ", eigenes Init-Bild" + (s.InitFileNoise > 0 ? $", Rauschen {F(s.InitFileNoise)}" : ""); }
                else if (s.UseInitImage)
                {
                    var px = scene.Init!;
                    if (scene.Mask != null) { NoiseMixer.Apply(px, w, h, scene.Mask, scene.Horizon, s.InitNoiseSettings()); what += $", Rauschen {F(s.InitNoise)}/{F(s.FloorNoise)}"; }
                    init = Url(Images.Encode(px, w, h, false, 93));
                }
                if (s.UseControlNet)
                {
                    control = scene.Control != null ? Url(Images.Encode(scene.Control, w, h, true)) : Url(Read(s.ControlFile!, "Das Steuerbild"));
                    s.ControlPreprocessor = s.ControlFromImage ? Kind(s.TemplateControlKind).Preprocessor : null;
                }
                break;
            case GenSource.Image:
                if (image == null) throw new InvalidOperationException("Noch kein eigenes Bild gewählt. Das geht im Reiter „Vorlage“.");
                if (s.UseInitImage) { init = Url(Fit(image, w, h, s.InitFileNoiseSettings())); what = "eigenes Bild, " + what + (s.InitFileNoise > 0 ? $", Rauschen {F(s.InitFileNoise)}" : ""); }
                s.UseControlNet = s.ImageUseControlNet && s.ImageControlModel != "";
                if (s.UseControlNet) { control = Url(image); s.ControlModel = s.ImageControlModel; s.ControlPreprocessor = Kind(s.ImageControlKind).Preprocessor; s.TemplateControlKind = s.ImageControlKind; }
                break;
            default: s.UseInitImage = s.UseControlNet = false; break;
        }
        if (s.UseControlNet && string.IsNullOrWhiteSpace(s.ControlModel)) throw new InvalidOperationException("ControlNet ist an, aber kein ControlNet-Modell gewählt (Reiter „Vorlage“).");
        if (s.UseInitImage) what += $", Creativity {F(s.Creativity)}";
        if (s.UseControlNet) what += $", {(s.ControlPreprocessor != null ? Kind(s.TemplateControlKind).Name.Split(' ')[0] : "ControlNet")} {F(s.ControlStrength)}";
        var regions = source == GenSource.Scene ? scene?.Regions : null;
        if (s.UsesRegional(regions)) what += s.SameCharacter ? $", Character Sheet ({regions!.Count})" : $", Prompt je Figur ({regions!.Count})";
        return (s.BuildParams(init, w, h, control, regions, family, scene?.Views), what);
    }

    /// <summary>Hinweis, wenn die Pose gar nicht in den Auftrag eingeht.</summary>
    public static bool PoseUnused(SwarmSettings s, GenSource source) => source == GenSource.Scene && !s.UseInitImage && !s.UseControlNet;
}
