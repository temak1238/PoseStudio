using Avalonia.Platform.Storage;
using PoseStudio.Detection;
using PoseStudio.Model;
using PoseStudio.Rendering;

namespace PoseStudio.App;

/// <summary>Pose aus einem Foto: MediaPipe ist eingebaut, das genauere RTMW3D (mit Fingern) lässt sich aus dem Ordner „Models“ des Windows-Programms einrichten.</summary>
internal sealed class PhotoPose(string dataFolder) : IDisposable
{
    private static readonly string[] Exact = [PoseDetector.WholeModel, PoseDetector.YoloxModel];
    private readonly SemaphoreSlim _one = new(1);
    private PoseDetector? _detector;

    private string Dir => Path.Combine(dataFolder, "Modelle");
    public bool HasExact => Exact.All(n => File.Exists(Path.Combine(Dir, n)));

    private void Reset() { _detector?.Dispose(); _detector = null; }
    public void Dispose() => Reset();

    public async Task<DetectedPose?> DetectAsync(byte[] photo)
    {
        await _one.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                Directory.CreateDirectory(Dir);
                foreach (var n in new[] { PoseDetector.DetModel, PoseDetector.PoseModel })
                {
                    string file = Path.Combine(Dir, n); if (File.Exists(file)) continue;
                    using (var from = typeof(PhotoPose).Assembly.GetManifestResourceStream(n) ?? throw new FileNotFoundException("Erkennungsmodell fehlt: " + n)) using (var to = File.Create(file + ".neu")) from.CopyTo(to);
                    File.Move(file + ".neu", file, true);
                }
                var px = Images.Decode(photo, 1600, true);
                _detector ??= new PoseDetector(Dir);
                return _detector.Detect(px.Data, px.Width, px.Height);
            });
        }
        finally { _one.Release(); }
    }

    /// <summary>Erkannte Haltung auf die Figur übertragen; der Standort bleibt. Liefert einen Satz zum Ergebnis.</summary>
    public static string Apply(Mannequin m, DetectedPose pose, OrbitCamera cam, int width, int height, bool exact, bool fingers)
    {
        var root = m.RootPosition; var whole = pose.Whole; bool body = exact && whole != null;
        var kept = m.FitLandmarks(body ? PoseDetector.ToScene(whole!.ToMediaPipe33(), cam) : PoseDetector.ToScene(pose, cam), PoseDetector.Visible33(pose, width, height, body));
        string text = $"Pose übernommen ({(body ? "RTMW3D" : "MediaPipe")}, Sicherheit {pose.Confidence:P0}).";
        if (kept.Count > 0) text += $" Nicht im Bild, Haltung beibehalten: {string.Join(", ", kept)}.";
        if (fingers && whole != null)
        {
            var all = PoseDetector.ToScene(whole.World, cam);
            // Hand außerhalb des Fotos: nicht übernehmen
            double Score(int i) => whole.Image[i].X < 0 || whole.Image[i].Y < 0 || whole.Image[i].X > width || whole.Image[i].Y > height ? 0 : whole.Score[i];
            int Fit(int side, int first) => m.FitHand(side, all.Skip(first).Take(21).ToArray(), Enumerable.Range(first, 21).Select(Score).ToArray());
            text += $" Finger: links {Fit(1, WholeBodyPose.LeftHand)}/5, rechts {Fit(-1, WholeBodyPose.RightHand)}/5.";
        }
        m.RootPosition = root;
        return text;
    }

    /// <summary>Große Modelle aus einem gewählten Ordner (oder seinem Unterordner „Models“) übernehmen.</summary>
    public async Task InstallAsync(IStorageFolder folder)
    {
        var found = new Dictionary<string, IStorageFile>(StringComparer.OrdinalIgnoreCase);
        async Task Scan(IStorageFolder f, int depth)
        {
            await foreach (var i in f.GetItemsAsync())
                if (i is IStorageFile file) { if (Exact.Contains(file.Name, StringComparer.OrdinalIgnoreCase)) found[file.Name] = file; }
                else if (i is IStorageFolder sub && depth < 2 && sub.Name.Equals("Models", StringComparison.OrdinalIgnoreCase)) await Scan(sub, depth + 1);
        }
        await Scan(folder, 0);
        if (Exact.Where(n => !found.ContainsKey(n)).ToArray() is { Length: > 0 } missing) throw new FileNotFoundException("Im gewählten Ordner fehlt: " + string.Join(", ", missing));
        Directory.CreateDirectory(Dir);
        foreach (var n in Exact)
        {
            string file = Path.Combine(Dir, n);
            await using (var from = await found[n].OpenReadAsync()) await using (var to = File.Create(file + ".neu")) await from.CopyToAsync(to, 1 << 20);
            File.Move(file + ".neu", file, true);
        }
        Reset();
    }

    public void RemoveExact() { Reset(); foreach (var n in Exact) File.Delete(Path.Combine(Dir, n)); }
}
