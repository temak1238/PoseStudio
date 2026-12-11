using Android.Content;
using Android.Graphics;
using Android.Widget;
using PoseStudio.Detection;
using PoseStudio.Model;

namespace PoseStudio.Mobile;

/// <summary>Pose aus Foto: Bild aus der Galerie, Erkennung mit MediaPipe (ONNX Runtime, Modelle in der APK), auf die aktive Figur.</summary>
public partial class MainActivity
{
    private const int PickPhoto = 43;
    private PoseDetector? _detector;

    private void ChoosePhoto()
    {
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("image/*");
        StartActivityForResult(intent, PickPhoto);
    }

    /// <summary>Modelle aus den App-Assets in den App-Speicher kopieren (ONNX Runtime braucht Dateipfade).</summary>
    private string ModelFolder()
    {
        var dir = System.IO.Path.Combine(FilesDir!.AbsolutePath, "models");
        Directory.CreateDirectory(dir);
        foreach (var name in new[] { "person_detection_mediapipe_2023mar.onnx", "pose_estimation_mediapipe_2023mar.onnx" })
        {
            var target = System.IO.Path.Combine(dir, name);
            if (File.Exists(target) && new FileInfo(target).Length > 0) continue;
            using var src = Assets!.Open("models/" + name);
            using var dst = File.Create(target);
            src.CopyTo(dst);
        }
        return dir;
    }

    private void OnPhotoPicked(Android.Net.Uri uri)
    {
        _status = "Pose wird erkannt …"; _info.Text = _status;
        Task.Run(() =>
        {
            try
            {
                // Bild laden (höchstens ca. 1600 px), RGBA → BGRA
                var opt = new BitmapFactory.Options { InJustDecodeBounds = true };
                using (var s0 = ContentResolver!.OpenInputStream(uri)) BitmapFactory.DecodeStream(s0, null, opt);
                int sample = 1;
                while (Math.Max(opt.OutWidth, opt.OutHeight) / sample > 1600) sample *= 2;
                byte[] px; int w, h;
                using (var s1 = ContentResolver!.OpenInputStream(uri))
                using (var bmp = BitmapFactory.DecodeStream(s1, null, new BitmapFactory.Options { InSampleSize = sample, InPreferredConfig = Bitmap.Config.Argb8888 })
                                 ?? throw new IOException("Bild nicht lesbar"))
                {
                    w = bmp.Width; h = bmp.Height;
                    px = new byte[w * h * 4];
                    bmp.CopyPixelsToBuffer(Java.Nio.ByteBuffer.Wrap(px));
                }
                for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                _detector ??= new PoseDetector(ModelFolder());
                var pose = _detector.Detect(px, w, h);
                long ms = sw.ElapsedMilliseconds;
                if (pose == null) { RunOnUiThread(() => Done("Im Bild wurde keine Person erkannt – am besten eine gut sichtbare, ganze Person.")); return; }
                var vis = PoseDetector.Visible33(pose, w, h, false);
                _view.Change(m =>
                {
                    _view.PushUndo();
                    var root = m.RootPosition;
                    var kept = m.FitLandmarks(PoseDetector.ToScene(pose, _view.Camera), vis);
                    m.RootPosition = root;
                    m.Update(); m.GroundToFloor();
                    string extra = kept.Count > 0 ? $" Nicht im Bild, Haltung beibehalten: {string.Join(", ", kept)}." : "";
                    RunOnUiThread(() => Done($"Pose erkannt (Sicherheit {pose.Confidence:P0}, {ms} ms) und übernommen.{extra} ↶ macht es rückgängig."));
                });
            }
            catch (Exception ex) { RunOnUiThread(() => Done("Posenerkennung fehlgeschlagen: " + ex.Message)); }
        });
    }
}
