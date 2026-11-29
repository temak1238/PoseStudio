using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>Init Image aus einem eigenen Bild statt aus der Quelle (Vorlage bzw. eigenes Steuerbild). ControlNet bleibt bei der Quelle;
/// das Format kommt von der Quelle, das Init-Bild wird angepasst (InitFit: kleine Abweichung strecken, große mittig zuschneiden).</summary>
public sealed partial class MainPage
{
    private readonly Picker _initSrc = new() { ItemsSource = new[] { "Aus der Quelle", "Eigenes Bild" }, SelectedIndex = 0 };
    private readonly Image _initImg = new() { HeightRequest = 140, Aspect = Aspect.AspectFit, BackgroundColor = Ui.PanelLight };
    private readonly Label _initImgText = new() { TextColor = Ui.Muted, FontSize = 12 };
    private VerticalStackLayout? _initFileBox, _initSrcView;

    private View InitSourceView()
    {
        _initFileBox = new VerticalStackLayout { Spacing = 6, IsVisible = false, Children = { _initImg, _initImgText, Btn("Init-Bild wählen …", PickInitImageAsync) } };
        _initSrc.SelectedIndexChanged += async (_, _) =>
        {
            if (_suppress) return;
            S.InitFromFile = _initSrc.SelectedIndex == 1;
            if (S.InitFromFile && !File.Exists(S.InitFile)) await PickInitImageAsync();
            ShowInitFile(); UpdateNoiseHint(); SaveSoon();
        };
        return _initSrcView = new VerticalStackLayout { Spacing = 6, Children = { Row("Init-Bild", _initSrc), _initFileBox } };
    }

    private void ShowInitFile()
    {
        bool own = S.InitFromFile;
        bool old = _suppress; _suppress = true; _initSrc.SelectedIndex = own ? 1 : 0; _suppress = old;
        if (_initFileBox != null) _initFileBox.IsVisible = own;
        if (!own) return;
        bool ok = File.Exists(S.InitFile);
        _initImg.Source = ok ? Preview(S.InitFile) : null;
        string fit = "";
        if (ok)
            try
            {
                var (iw, ih) = AndroidStore.ImageSize(File.ReadAllBytes(S.InitFile));
                var (w, h) = new SwarmSettings { SideLength = Math.Clamp((int)Ui.PD(_side.SelectedItem as string, S.SideLength), 256, 4096) }.SizeFor(CurrentAspect());
                if (iw > 0 && ih > 0) fit = InitFit.Describe(iw, ih, w, h) + " ";
            }
            catch { }
        _initImgText.Text = ok ? fit + "Die Pose kommt über ControlNet aus der Quelle – ControlNet sollte dafür an sein."
                               : "Noch kein Bild gewählt.";
    }

    private async Task PickInitImageAsync()
    {
        if (await PickImageFileAsync("Init-Bild wählen") is not { } file) { if (!File.Exists(S.InitFile)) S.InitFromFile = false; ShowInitFile(); return; }
        byte[] data = await ReadAllAsync(file);
        if (await StoreImageAsync("init_bild", data, file.FileName) is not { } path) { if (!File.Exists(S.InitFile)) S.InitFromFile = false; ShowInitFile(); return; }
        S.InitFile = path; S.InitFromFile = true;
        _initImg.Source = null;
        ShowInitFile(); UpdateNoiseHint(); SaveSoon();
    }

    /// <summary>Eigenes Init-Bild (nur bei Posen-Vorlagen) auf w×h gebracht, oder null, wenn es nicht verwendet wird.</summary>
    private async Task<byte[]?> OwnInitAsync(SwarmSettings s, int w, int h)
    {
        if (!s.UseInitImage || !s.InitFromFile) return null;
        if (!File.Exists(s.InitFile)) throw new InvalidOperationException("Kein eigenes Bild für das Init Image gewählt.");
        byte[] data = await File.ReadAllBytesAsync(s.InitFile);
        var ns = s.InitFileNoiseSettings();
        return await Task.Run(() =>
        {
            byte[] img = AndroidStore.FitTo(data, w, h);
            return ns.Active ? AndroidStore.AddNoise(img, null, SwarmSettings.NoHorizon, ns) : img;   // gleichmäßig übers ganze Bild
        });
    }
}
