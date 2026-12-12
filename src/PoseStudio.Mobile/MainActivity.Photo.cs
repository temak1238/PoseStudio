using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using PoseStudio.Detection;
using PoseStudio.Model;

namespace PoseStudio.Mobile;

/// <summary>Pose aus Foto: Bild aus der Galerie, Erkennung mit MediaPipe (ONNX Runtime, Modelle in der APK), auf die aktive Figur.</summary>
public partial class MainActivity
{
    private const int PickPhoto = 43, PickModels = 44;
    private PoseDetector? _detector;
    private Button? _modelBtn;

    private string ModelDir => System.IO.Path.Combine(FilesDir!.AbsolutePath, "models");

    /// <summary>RTMW3D + YOLOX (genauer, mit Fingern) im App-Speicher vorhanden?</summary>
    private bool HasWholeBodyModels =>
        File.Exists(System.IO.Path.Combine(ModelDir, PoseDetector.WholeModel)) && File.Exists(System.IO.Path.Combine(ModelDir, PoseDetector.YoloxModel));

    private string ModelButtonText => HasWholeBodyModels ? "Erkennung: RTMW3D aktiv (Modelle entfernen)" : "Bessere Erkennung einrichten …";

    /// <summary>Knopf zum Einrichten/Entfernen der großen Erkennungsmodelle (aus dem synchronisierten Models-Ordner).</summary>
    private View BuildModelButton()
    {
        _modelBtn = MakeButton(ModelButtonText, (_, _) =>
        {
            if (HasWholeBodyModels)
            {
                foreach (var f in new[] { PoseDetector.WholeModel, PoseDetector.YoloxModel }) File.Delete(System.IO.Path.Combine(ModelDir, f));
                _detector?.Dispose(); _detector = null;
                _modelBtn!.Text = ModelButtonText;
                Done("RTMW3D-Modelle entfernt – Erkennung wieder mit MediaPipe.");
                return;
            }
            var intent = new Intent(Intent.ActionOpenDocumentTree);
            StartActivityForResult(intent, PickModels);
            Toast.MakeText(this, $"Den Ordner „Models“ von Pose Studio wählen (mit {PoseDetector.WholeModel} und {PoseDetector.YoloxModel}).", ToastLength.Long)?.Show();
        });
        return _modelBtn;
    }

    /// <summary>Gewählten Ordner nach den Modellen durchsuchen (auch Unterordner „Models“) und in den App-Speicher kopieren.</summary>
    private void OnModelFolderPicked(Android.Net.Uri tree)
    {
        _status = "Erkennungsmodelle werden kopiert (ca. 470 MB) …"; _info.Text = _status;
        Task.Run(() =>
        {
            try
            {
                var cr = ContentResolver!;
                string rootId = Android.Provider.DocumentsContract.GetTreeDocumentId(tree)!;
                var found = new Dictionary<string, Android.Net.Uri>(StringComparer.OrdinalIgnoreCase);
                void Scan(string parentId, int depth)
                {
                    var kids = Android.Provider.DocumentsContract.BuildChildDocumentsUriUsingTree(tree, parentId)!;
                    using var cur = cr.Query(kids, new[] { Android.Provider.DocumentsContract.Document.ColumnDocumentId, Android.Provider.DocumentsContract.Document.ColumnDisplayName, Android.Provider.DocumentsContract.Document.ColumnMimeType }, null, null, null);
                    var dirs = new List<string>();
                    while (cur != null && cur.MoveToNext())
                    {
                        string id = cur.GetString(0)!, name = cur.GetString(1) ?? "";
                        if (cur.GetString(2) == Android.Provider.DocumentsContract.Document.MimeTypeDir) { if (name.Equals("Models", StringComparison.OrdinalIgnoreCase)) dirs.Add(id); }
                        else if (name.Equals(PoseDetector.WholeModel, StringComparison.OrdinalIgnoreCase) || name.Equals(PoseDetector.YoloxModel, StringComparison.OrdinalIgnoreCase))
                            found[name] = Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(tree, id)!;
                    }
                    if (depth < 2) foreach (var d in dirs) Scan(d, depth + 1);
                }
                Scan(rootId, 0);
                var missing = new[] { PoseDetector.WholeModel, PoseDetector.YoloxModel }.Where(n => !found.ContainsKey(n)).ToList();
                if (missing.Count > 0) { RunOnUiThread(() => Done("Im Ordner fehlt: " + string.Join(", ", missing))); return; }
                Directory.CreateDirectory(ModelDir);
                foreach (var (name, uri) in found)
                {
                    var target = System.IO.Path.Combine(ModelDir, name);
                    var tmp = target + ".tmp";
                    using (var src = cr.OpenInputStream(uri)!)
                    using (var dst = File.Create(tmp)) src.CopyTo(dst, 1 << 20);
                    File.Move(tmp, target, true);
                }
                _detector?.Dispose(); _detector = null;
                RunOnUiThread(() => { _modelBtn!.Text = ModelButtonText; Done("RTMW3D eingerichtet – „Pose aus Foto“ erkennt jetzt genauer und mit Fingern."); });
            }
            catch (Exception ex) { RunOnUiThread(() => Done("Modelle kopieren fehlgeschlagen: " + ex.Message)); }
        });
    }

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
        var dir = ModelDir;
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
                // Bild laden (höchstens ca. 1600 px, nach EXIF aufgerichtet) als BGRA
                var (px, w, h) = ImageLoader.LoadBgra(this, uri, 1600);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                _detector ??= new PoseDetector(ModelFolder());
                var pose = _detector.Detect(px, w, h);
                long ms = sw.ElapsedMilliseconds;
                if (pose == null) { RunOnUiThread(() => Done("Im Bild wurde keine Person erkannt – am besten eine gut sichtbare, ganze Person.")); return; }
                var wb = pose.Whole;
                bool rtm = wb != null;
                var vis = PoseDetector.Visible33(pose, w, h, rtm);
                _view.Change(m =>
                {
                    _view.PushUndo();
                    var root = m.RootPosition;
                    var kept = m.FitLandmarks(rtm ? PoseDetector.ToScene(wb!.ToMediaPipe33(), _view.Camera) : PoseDetector.ToScene(pose, _view.Camera), vis);
                    string extra = kept.Count > 0 ? $" Nicht im Bild, Haltung beibehalten: {string.Join(", ", kept)}." : "";
                    if (rtm)
                    {
                        // Finger wie am PC: Hände außerhalb des Fotos nicht übernehmen
                        var all = PoseDetector.ToScene(wb!.World, _view.Camera);
                        double Sc(int i) => wb.Image[i].X < 0 || wb.Image[i].Y < 0 || wb.Image[i].X > w || wb.Image[i].Y > h ? 0 : wb.Score[i];
                        int Fit(int s, int off) => m.FitHand(s, all.Skip(off).Take(21).ToArray(), Enumerable.Range(off, 21).Select(Sc).ToArray());
                        int nl = Fit(1, WholeBodyPose.LeftHand), nr = Fit(-1, WholeBodyPose.RightHand);
                        extra += $" Finger: links {nl}/5, rechts {nr}/5.";
                    }
                    m.RootPosition = root;
                    m.Update(); m.GroundToFloor();
                    RunOnUiThread(() => Done($"Pose erkannt ({(rtm ? "RTMW3D" : "MediaPipe")}, Sicherheit {pose.Confidence:P0}, {ms} ms) und übernommen.{extra} ↶ macht es rückgängig."));
                });
            }
            catch (Exception ex) { RunOnUiThread(() => Done("Posenerkennung fehlgeschlagen: " + ex.Message)); }
        });
    }
}
