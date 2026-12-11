using Android.Widget;
using PoseStudio.Model;

namespace PoseStudio.Mobile;

/// <summary>Eigene Posen-Vorlagen: speichern (Name + Vorschaubild) und beim Blättern mit ◀ ▶ vor den eingebauten anbieten.</summary>
public partial class MainActivity
{
    private const string UserCategory = "Eigene";

    /// <summary>Vorlagenliste neu aufbauen: eigene (aus dem Speicherordner) + eingebaute; aktuelle Vorlage bleibt gewählt.</summary>
    private void LoadUserTemplates()
    {
        var folder = TemplateStore.Folder(this);
        if (folder == null) return;
        string? current = _poses.Count > 0 ? _poses[Math.Clamp(_pose, 0, _poses.Count - 1)].Name : null;
        Task.Run(() =>
        {
            List<(string Name, PoseData Pose)> user;
            try { user = TemplateStore.LoadUserPoses(this, folder); } catch { return; }
            var list = user.Select(u => new PosePreset(UserCategory, u.Name, new Dictionary<string, (double, double, double)>()) { Data = u.Pose })
                           .Concat(Presets.All).ToList();
            RunOnUiThread(() =>
            {
                _poses = list;
                int i = current == null ? -1 : list.FindIndex(p => p.Name == current);
                _pose = i >= 0 ? i : Math.Clamp(_pose, 0, list.Count - 1);
                UpdateLabels();
            });
        });
    }

    private void SaveUserTemplate()
    {
        var folder = TemplateStore.Folder(this);
        if (folder == null) { _saveAfterPick = false; ChooseFolder(); Toast.MakeText(this, "Erst den Ordner wählen, dann erneut speichern.", ToastLength.Long)?.Show(); return; }
        var input = new EditText(this) { Hint = "Name der Vorlage" };
        input.SetSingleLine(true);
        var pad = new LinearLayout(this); pad.SetPadding(Dp(20), Dp(8), Dp(20), 0); pad.AddView(input, new LinearLayout.LayoutParams(Android.Views.ViewGroup.LayoutParams.MatchParent, Android.Views.ViewGroup.LayoutParams.WrapContent));
        new Android.App.AlertDialog.Builder(this)
            .SetTitle("Pose als eigene Vorlage speichern")!
            .SetView(pad)!
            .SetPositiveButton("Speichern", (_, _) =>
            {
                string name = input.Text?.Trim() ?? "";
                if (name.Length == 0) return;
                const int W = 150, H = 190;   // wie die Vorschaubilder der Bibliothek am PC
                _view.RenderThumb(W, H, (pose, px) =>
                {
                    if (pose == null || px == null) { RunOnUiThread(() => Done("Vorlage konnte nicht erzeugt werden.")); return; }
                    Task.Run(() =>
                    {
                        try
                        {
                            TemplateStore.SaveUserPose(this, folder, name, pose, px, W, H);
                            RunOnUiThread(() => { Done($"Eigene Vorlage „{name}“ gespeichert."); LoadUserTemplates(); });
                        }
                        catch (Exception ex) { RunOnUiThread(() => Done("Speichern fehlgeschlagen: " + ex.Message)); }
                    });
                });
            })!
            .SetNegativeButton("Abbrechen", (_, _) => { })!
            .Show();
    }
}
