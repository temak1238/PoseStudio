using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.Tests;

/// <summary>Kulissen über ANGLE (nur Windows).</summary>
/// <remarks>Alle Klassen mit eigenem Grafikkontext teilen sich die Gruppe „Grafik“ und laufen nacheinander, siehe <see cref="EglOffscreen"/>.</remarks>
[Collection("Grafik")]
public class RenderTests
{
    private const int W = 320, H = 480;

    /// <summary>Bei einer unmerklich kleinen Drehung darf sich fast nichts ändern. Früher lagen die Flecken unter den Bäumen auf gleicher Höhe übereinander
    /// und wechselten sich beim Drehen ab.</summary>
    [Fact]
    public void Kulissen_flackern_nicht_beim_Drehen()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var egl = EglOffscreen.Create();
        using var r = new SceneRenderer(egl.Gl);
        foreach (var type in Enum.GetValues<SetType>())
        {
            var o = new GlSceneOptions { Floor = false, Set = new SetSettings { Type = type }, Light = new LightSettings { Azimuth = 50, Elevation = 45 } };
            byte[] Shot(double yaw) => r.RenderImage([], new OrbitCamera { Yaw = yaw, Pitch = 8, Distance = 6, Target = new G.Point3D(0, 1, 0) }, o, W, H);
            foreach (double yaw in new[] { 25.0, 205 })
            {
                var a = Shot(yaw); var b = Shot(yaw + 0.002);
                int n = 0; for (int i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) > 10 || Math.Abs(a[i + 1] - b[i + 1]) > 10) n++;
                Assert.True(n < W * H / 100, $"{type} bei {yaw}°: {n} Bildpunkte springen");
            }
        }
    }

    [Fact]
    public void Schließen_eines_Kontexts_lässt_andere_leben()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var first = EglOffscreen.Create(); var second = EglOffscreen.Create(); second.Dispose();
        first.MakeCurrent(); first.Gl.ClearColor(1, 0, 0, 1); first.Gl.Clear(Silk.NET.OpenGLES.ClearBufferMask.ColorBufferBit);
        Assert.Equal(Silk.NET.OpenGLES.GLEnum.NoError, first.Gl.GetError());
    }
}
