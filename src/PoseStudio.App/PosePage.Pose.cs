using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PoseStudio.Model;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.App;

/// <summary>Reiter „Pose“: Vorlagen, Gelenke, Hände, Pose aus Foto, Standort und Bedienung.</summary>
internal sealed partial class PosePage
{
    private int _handSide = -1;   // -1 rechts, 1 links (wie im Kern)
    private string? _shownJoint;

    private void FillTemplates(Group g) => g.Add(
        Kit.Tiles(2, Kit.Button("Vorlage wählen …", () => _host.Run(ChooseTemplateAsync)), Kit.Button("Als Vorlage …", () => _host.Run(SaveTemplateAsync)), Kit.Button("Spiegeln", Scene.Mirror), Kit.Button("Grundstellung", Scene.ResetPose)));

    private async Task ChooseTemplateAsync()
    {
        if (Scene.Active is not { } m) return;
        var look = Scene.ToData(m); var own = await Templates.LoadAsync();
        var tiles = own.Concat(Templates.BuiltIn()).Select(t => new Tile(t.Name, t.Category, t, stop => t.Image is { } image ? image() : _thumbs.PoseAsync(look, t.Pose, stop)) { Delete = t.Delete });
        if (await _host.ShowAsync("Vorlage wählen", new TilePicker(_host, tiles, 112, 142), true, ("Abbrechen", null)) is Template pick) { Scene.ApplyPose(pick.Pose); _s.SceneName = pick.Name; _host.Say($"Vorlage „{pick.Name}“ angewendet."); }
    }

    private async Task SaveTemplateAsync()
    {
        if (Scene.Active is not { } m || await _host.AskAsync("Als Vorlage speichern", "Name der Vorlage", "Meine Pose", "Speichern") is not { } name) return;
        name = Folders.SafeName(name);
        if ((await Templates.LoadAsync()).Any(t => t.Delete != null && t.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) && !await _host.ConfirmAsync("Vorlage ersetzen", $"Es gibt schon eine Vorlage „{name}“.", "Ersetzen")) return;
        var pose = m.GetPose(); pose.Figure = m.GetFigure(); pose.RootPosition = new double[3];
        await Templates.SaveAsync(name, pose, await View.RenderAsync(r => Thumbs.ForSaving(r, m)));
        _host.Say($"Vorlage „{name}“ gespeichert. Sie steht unter „{Templates.Own}“.");
    }

    // ================================================================= Körperteil

    private void ShowSelection()
    {
        var j = Scene.Active?.Selected;
        if (j?.Id is "wrist_l" or "wrist_r" || j is { IsFinger: true }) { int side = j.Id.EndsWith("_l") ? 1 : -1; if (side != _handSide) { _handSide = side; _hands.Rebuild(); } }
        // Beim Ziehen meldet sich die Auswahl oft; neu aufbauen nur bei einem anderen Körperteil
        string id = Scene.ActiveIndex + "/" + j?.Id;
        if (id != _shownJoint) { _shownJoint = id; _joint.Rebuild(); }
    }

    private void FillJoint(Group g)
    {
        if (Scene.Active is not { } m) return;
        var joints = m.Joints.Where(j => !j.IsFinger || ReferenceEquals(j, m.Selected)).ToArray();
        g.Add(g.Bind.Combo("Körperteil", new[] { "– Körperteil antippen oder hier wählen –" }.Concat(joints.Select(j => j.DisplayName)), () => 1 + Array.FindIndex(joints, j => ReferenceEquals(j, Scene.Active?.Selected)),
            i => Scene.Select(i == 0 ? null : joints[i - 1])));
        if (m.Selected is not { } s) { g.Add(Kit.Text("In der Ansicht ziehen bewegt das Körperteil: Hand und Fuß folgen dem Zeiger, das Becken verschiebt die Figur.", "dim")); return; }
        string id = s.Id;
        // Nach einem Stilwechsel sind die Gelenke neue Objekte, darum immer über die Kennung
        void Axis(AxisDef? a, int axis, Func<Joint, double> get) { if (a != null) g.Add(g.Bind.Slider(a.Label, a.Min, a.Max, () => Scene.Active is { } x && x.Joints.FirstOrDefault(j => j.Id == id) is { } j ? get(j) : 0, v => Scene.SetAxis(id, axis, v))); }
        Axis(s.Bend, 0, j => j.BendValue); Axis(s.Side, 1, j => j.SideValue); Axis(s.Twist, 2, j => j.TwistValue);
        if (m.IsLimbJoint(s))
        {
            double last = 0;
            g.Add(g.Bind.Slider("Schwenken (Ellbogen/Knie, Hand und Fuß bleiben)", -90, 90, () => last, v => { double d = v - last; last = v; Scene.Swivel(id, d); }));
        }
        g.Add(Kit.Button("Körperteil zurücksetzen", () => Scene.Edit(null, x => x.ResetJoint(x[id]))));
    }

    // ================================================================= Hände

    private void FillHands(Group g)
    {
        int s = _handSide; string key = "finger/" + s;
        g.Add(g.Bind.Chips("Hand", ["Rechte Hand", "Linke Hand"], 2, () => _handSide > 0 ? 1 : 0, i => { _handSide = i == 1 ? 1 : -1; Dispatcher.UIThread.Post(_hands.Rebuild); }));
        var gestures = HandGesture.All;
        var pick = g.Bind.Combo("Handhaltung", gestures.Select(x => x.Name), () => -1, i => Scene.Edit(null, m => m.ApplyGesture(s, gestures[i])));
        pick.PlaceholderText = "Handhaltung wählen …"; g.Add(pick);
        void Finger(string name, double min, double max, Func<Mannequin, double> get, Action<Mannequin, double> set) => g.Add(g.Bind.Slider(name, min, max, () => Scene.Active is { } m ? get(m) : 0, v => Scene.Edit(key + name, m => set(m, v))));
        string[] names = ["Daumen", "Zeigefinger", "Mittelfinger", "Ringfinger", "Kleiner Finger"];
        for (int f = 0; f < 5; f++) { int k = f; Finger(names[f] + " beugen", -20, 100, m => m.GetFingerCurl(s, k), (m, v) => m.SetFingerCurl(s, k, v)); if (f == 0) Finger("Daumen abspreizen", -40, 100, m => m.GetThumbSpread(s), (m, v) => m.SetThumbSpread(s, v)); }
        Finger("Finger spreizen", -60, 100, m => m.GetFingerSpread(s), (m, v) => m.SetFingerSpread(s, v));
        g.Add(Kit.Text("Einzelne Fingerglieder: Finger in der Ansicht antippen. Hält eine Hand ein Objekt, formt der Griff die Finger.", "dim"));
    }

    // ================================================================= Pose aus Foto

    private void FillPhoto(Group g)
    {
        bool has = Scene.PhotoOf(Scene.Active) != null;
        g.Add(Kit.Text(has ? "Stelle die Kamera grob wie im Foto ein, dann „Pose übernehmen“. Das Foto wird nie exportiert." : "Jede Figur kann ihr eigenes Foto haben. Es liegt durchsichtig über der Ansicht und wird nie exportiert.", "dim"),
            Kit.Button(has ? "Anderes Foto …" : "Foto wählen …", () => _host.Run(PickPhotoAsync)));
        if (has)
        {
            var fit = Kit.Button("Kamera anpassen", CameraToPhoto); fit.IsEnabled = Scene.DetectedOf(Scene.Active) != null;
            g.Add(Kit.Tiles(2, Kit.Button("Pose übernehmen", () => _host.Run(PhotoPoseAsync), "go"), fit), g.Bind.Slider("Deckkraft in %", 0, 100, () => _s.PhotoOpacity, v => { _s.PhotoOpacity = (int)v; ShowPhoto(); }),
                Kit.Button("Foto entfernen", () => { Scene.SetPhoto(Scene.Active!, null); Scene.Raise(); _photoGroup.Rebuild(); ShowPhoto(); }));
        }
        if (_photoPose.HasExact) g.Add(g.Bind.Switch("Genauer erkennen (RTMW3D)", () => _s.PhotoExact, v => _s.PhotoExact = v), g.Bind.Switch("Finger übernehmen", () => _s.PhotoFingers, v => _s.PhotoFingers = v),
            Kit.Button("RTMW3D entfernen", () => _host.Run(async () => { if (!await _host.ConfirmAsync("RTMW3D entfernen", "Die genaueren Erkennungsmodelle (470 MB) werden aus dieser App gelöscht. Die Originale im Ordner „Models“ bleiben.", "Entfernen")) return; _photoPose.RemoveExact(); _photoGroup.Rebuild(); })));
        else g.Add(Kit.Button("RTMW3D einrichten …", () => _host.Run(InstallExactAsync)), Kit.Text("Optional: erkennt genauer und mit Fingern. Wähle dafür den Ordner „Models“ des Windows-Programms.", "dim"));
    }

    private async Task PickPhotoAsync()
    {
        if (await _host.PickFileAsync("Foto mit der gewünschten Pose", FilePickerFileTypes.ImageAll) is not { } f || Scene.Active is not { } m) return;
        await Task.Run(() => Images.Decode(f.Data, 64, true));   // unlesbare Bilder gleich melden
        Scene.SetPhoto(m, Images.Import(DataFolder, f.Data)); Scene.Raise(); _photoGroup.Rebuild(); ShowPhoto();
    }

    private string DataFolder => _s.DataFolder ?? Path.Combine(Path.GetTempPath(), "PoseStudio-Neu");
    private string? _photoShown;

    /// <summary>Foto der aktiven Figur über die Ansicht legen.</summary>
    private void ShowPhoto()
    {
        string? file = Scene.PhotoOf(Scene.Active);
        _photo.Opacity = _s.PhotoOpacity / 100.0;
        if (file != _photoShown)
        {
            _photoShown = file;
            try { _photo.Source = file == null ? null : new Bitmap(new MemoryStream(PhotoPixels(file))); }
            catch (Exception ex) { _photo.Source = null; _host.Say("Das Foto lässt sich nicht anzeigen: " + ex.Message); }
        }
        _guides.InvalidateVisual();
    }

    /// <summary>Aufgerichtet und in derselben Größe wie bei der Erkennung, damit das Skelett passt.</summary>
    private static byte[] PhotoPixels(string file) { var p = Images.Decode(File.ReadAllBytes(file), 1600, false); return Images.Encode(p.Data, p.Width, p.Height, false, 92); }

    private async Task PhotoPoseAsync()
    {
        if (Scene.Active is not { } m || Scene.PhotoOf(m) is not { } file) return;
        _host.Say("Pose wird erkannt …", 120);
        var data = await File.ReadAllBytesAsync(file);
        var pose = await _photoPose.DetectAsync(data);
        if (pose == null) { _host.Say(""); await _host.MessageAsync("Pose aus Foto", "Im Bild wurde keine Person erkannt. Am besten klappt es mit einer gut sichtbaren, ganzen Person."); return; }
        if (!Scene.Figures.Contains(m)) return;   // Figur inzwischen entfernt
        Scene.Activate(Scene.Figures.IndexOf(m));
        Scene.SetDetected(m, pose);
        var size = (_photo.Source as Bitmap)?.PixelSize ?? default; string text = "";
        Scene.Edit(null, x => text = PhotoPose.Apply(x, pose, Scene.Camera, size.Width, size.Height, _s.PhotoExact, _s.PhotoFingers));
        _photoGroup.Rebuild();
        _host.Say(text + " Rückgängig stellt die vorige Pose wieder her.", 9);
    }

    private void CameraToPhoto()
    {
        if (Scene.Active is not { } m || Scene.DetectedOf(m) is not { } pose || _photo.Source is not Bitmap b) return;
        double w = View.Bounds.Width, h = View.Bounds.Height;
        var error = CameraFit.Fit(Scene.Camera, w, h, CameraFit.Pairs(m, pose, b.PixelSize.Width, b.PixelSize.Height, w, h));
        Scene.Raise();
        _host.Say(error == null ? "Zu wenige sichtbare Gelenke im Foto, um die Kamera anzupassen." : $"Kamera angepasst (mittlere Abweichung {error:0} Punkte).");
    }

    private async Task InstallExactAsync()
    {
        if (_host.Storage is not { CanPickFolder: true } s) return;
        var f = await s.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"Ordner mit {Detection.PoseDetector.WholeModel}" });
        if (f.Count == 0) return;
        _host.Say("Erkennungsmodelle werden kopiert (470 MB) …", 600);
        try { await _photoPose.InstallAsync(f[0]); } finally { _host.Say(""); }
        _photoGroup.Rebuild();
        _host.Say("RTMW3D ist eingerichtet. „Pose übernehmen“ erkennt jetzt genauer und mit Fingern.");
    }

    // ================================================================= Standort und Bedienung

    private void FillPlace(Group g)
    {
        void Axis(string name, double min, double max, Func<G.Vector3D, double> get, Func<G.Vector3D, double, G.Vector3D> set) =>
            g.Add(g.Bind.Slider(name, min, max, () => Scene.Active is { } m ? get(m.RootPosition) * 100 : 0, v => Scene.Edit("ort/" + name, m => m.RootPosition = set(m.RootPosition, v / 100))));
        Axis("Links/rechts in cm", -200, 200, p => p.X, (p, v) => new(v, p.Y, p.Z)); Axis("Vor/zurück in cm", -200, 200, p => p.Z, (p, v) => new(p.X, p.Y, v));
        g.Add(g.Bind.Switch("Automatisch auf den Boden stellen", () => _s.AutoGround, v => { _s.AutoGround = v; if (v) Scene.Edit(null, _ => { }); else Scene.Raise(); }));
        var n = g.Panel.Children.Count; Axis("Höhe in cm", -150, 150, p => p.Y, (p, v) => new(p.X, v, p.Z)); g.Bind.When(g.Panel.Children[n], () => !_s.AutoGround);
    }

    private void FillHandling(Group g)
    {
        var again = Kit.Button("Jetzt neu berechnen", Scene.Recompute);
        g.Add(g.Bind.Switch("Kollision: Arme und Beine gleiten am Körper entlang", () => _s.Collision, v => { _s.Collision = v; Scene.Drag.Collision = v; }),
            g.Bind.Switch("Andere Figur durch Antippen wählen", () => _s.PickFigures, v => _s.PickFigures = v),
            Kit.Labeled("Haare und Stoff", g.Bind.Combo("Haare und Stoff", ["Immer live (langsamer)", "Beim Ziehen einfrieren", "Eingefroren"], () => _s.Dynamics, i => { _s.Dynamics = i; Scene.ApplyDynamics(); if (i != 2) Scene.Recompute(); else Scene.Raise(); })), g.Bind.When(again, () => _s.Dynamics == 2));
    }
}
