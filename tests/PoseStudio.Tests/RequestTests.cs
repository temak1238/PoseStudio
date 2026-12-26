using PoseStudio.App;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using PoseStudio.Swarm;

namespace PoseStudio.Tests;

/// <summary>Auftrag an SwarmUI mit Bildern aus der Szene.</summary>
[Collection("Grafik")]
public class RequestTests
{
    [Fact]
    public void Auftrag_aus_der_Szene_enthält_Bild_Steuerbild_Figuren_und_Trigger()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var egl = EglOffscreen.Create(); using var r = new SceneRenderer(egl.Gl);
        var scene = new Scene(new Settings()); var p = Presets.All[0].ToPose(); p.Figure = new FigureData { Style = FigureStyle.Mannequin }; scene.Start([(Scene.Build(p), null)], 0); scene.AddFigure(); scene.Camera.Yaw = 0; scene.FitAll(1);
        var s = new SwarmSettings { Prompt = "2girls", SideLength = 512, UseControlNet = true, ControlModel = "anima_3dpose", InitNoise = 0.5, Loras = { new SwarmLora { Name = "x", Trigger = true } } };
        s.TagChoice("x", true)!.Tags.Add("trigger_wort"); s.FigurePromptAt(0).Text = "red hair"; s.FigurePromptAt(1).Text = "blue hair";
        var images = GenRequest.Render(r, scene, s, 512, 512); Assert.Equal(2, images.Regions!.Count); Assert.NotNull(images.Mask);
        var (q, what) = GenRequest.Build(s, GenSource.Scene, 512, 512, images, null, "anima");
        string prompt = q["prompt"]!.ToString(); foreach (var word in new[] { "2girls", "trigger_wort", "red hair", "blue hair" }) Assert.Contains(word, prompt);
        Assert.StartsWith("data:image/jpeg;base64,", q["initimage"]!.ToString()); Assert.StartsWith("data:image/png;base64,", q["controlnetimageinput"]!.ToString()); Assert.Equal("None", q["controlnetpreprocessor"]!.ToString()); Assert.Contains("Prompt je Figur (2)", what);
        s.ControlFromImage = true; s.TemplateControlKind = 2; (q, what) = GenRequest.Build(s, GenSource.Scene, 512, 512, GenRequest.Render(r, scene, s, 512, 512), null, "anima"); Assert.Equal("DepthAnythingV2Preprocessor", q["controlnetpreprocessor"]!.ToString()); Assert.Contains("Tiefe", what);
        (q, _) = GenRequest.Build(s.CloneProfile(), GenSource.PromptOnly, 512, 768, null, null, ""); Assert.False(q.ContainsKey("initimage") || q.ContainsKey("controlnetimageinput")); Assert.Equal("768", q["height"]!.ToString());
        Assert.Throws<InvalidOperationException>(() => GenRequest.Build(s.CloneProfile(), GenSource.Image, 512, 512, null, null, ""));
        s = new SwarmSettings { UseControlNet = true }; Assert.Throws<InvalidOperationException>(() => GenRequest.Build(s, GenSource.Scene, 512, 512, GenRequest.Render(r, scene, s, 512, 512), null, ""));
    }
}
