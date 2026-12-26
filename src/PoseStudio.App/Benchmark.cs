using System.Diagnostics;
using Avalonia;

namespace PoseStudio.App;

/// <summary>Messlauf der 3D-Ansicht: 5 s Kamera drehen, 5 s Hand im Kreis ziehen. Pose und Kamera sind danach wie vorher.</summary>
internal static class Benchmark
{
    public static Task<string> RunAsync(Scene state, SceneView scene, string title)
    {
        if (state.Active is not { } fig) return Task.FromResult("Die Figur ist noch nicht bereit.");
        state.Select(null);
        if (scene.BeforeFrame != null) return Task.FromResult("Es läuft schon eine Messung.");
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = Stopwatch.StartNew();
        var pose = fig.GetPose(); double yaw = scene.Camera.Yaw, last = 0;
        var turn = new List<double>(); var drag = new List<double>(); var steps = new List<double>(); var draws = new List<double>();
        bool dragging = false; Point at = default; double angle = 0, qTurn = 1;
        void Took(double ms) => draws.Add(ms);
        scene.Drawn += Took;
        scene.Governor.Reset();
        scene.BeforeFrame = () =>
        {
            double t = clock.Elapsed.TotalMilliseconds, gap = t - last; last = t;
            if (t < 5000) { if (t > 500) turn.Add(gap); scene.Camera.Yaw = yaw + t * 0.036; return true; }
            if (!dragging) { dragging = true; qTurn = scene.Governor.Quality; scene.Camera.Yaw = yaw; at = scene.Project("wrist_l"); scene.Down(at.X, at.Y); return true; }
            if (t < 10000)
            {
                if (t > 5500) { drag.Add(gap); steps.Add(scene.LastStepMs); }
                double r = scene.Pixels.Height * 0.06, a = angle; angle += gap * 0.004;
                double dx = r * (Math.Cos(angle) - Math.Cos(a)), dy = r * (Math.Sin(angle) - Math.Sin(a));
                at = new Point(at.X + dx, at.Y + dy); scene.Move(dx, dy, at.X, at.Y);
                return true;
            }
            scene.BeforeFrame = null; scene.Drawn -= Took; scene.Release(); fig.SetPose(pose); fig.GroundToFloor(); state.Select(null);
            static string Line(string n, List<double> g) => g.Count == 0 ? $"{n}: keine Bilder" : $"{n}: {1000 / g.Average():0} Bilder/s, langsamste {g.OrderDescending().Take(Math.Max(1, g.Count / 50)).Average():0} ms";
            done.TrySetResult($"{title}, {scene.Pixels.Width} × {scene.Pixels.Height}\n{Line("Drehen", turn)}, Schärfe {qTurn * 100:0} %\n{Line("Hand ziehen", drag)}, Schärfe {scene.Governor.Quality * 100:0} %\n"
                + $"Zieh-Schritt {steps.DefaultIfEmpty().Average():0.0} ms, Zeichnen {draws.DefaultIfEmpty().Average():0.0} ms\n{scene.Chip}" + (scene.Error is { } e ? "\nFEHLER " + e : ""));
            return true;
        };
        scene.Redraw();
        return done.Task;
    }
}
