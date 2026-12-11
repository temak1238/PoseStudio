using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using PoseStudio.Model;
using PoseStudio.Render;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.Mobile;

/// <summary>Reiter Szene: Licht, Hintergrund (Farbe, Bild, Boden, Schatten) und Kulisse.</summary>
public partial class MainActivity
{
    private const int PickImage = 42;
    private LinearLayout _sceneBox = null!;
    private Button _tabScene = null!;
    private LightSettings _light = new();
    private string _bgColor = "#EEEEEE";
    private bool _floor = true, _shadow = true;
    private SetSettings _set = new();
    private string? _bgImageUri;
    private ImageStretch _bgStretch = ImageStretch.UniformToFill;
    private bool _keepSize = true;

    private static readonly (SetType Type, string Name)[] SetTypes =
    {
        (SetType.None, "Keine (einfarbig / Bild)"), (SetType.Studio, "Fotostudio (Hohlkehle)"), (SetType.Meadow, "Draußen – Wiese"),
        (SetType.Beach, "Draußen – Strand"), (SetType.Desert, "Draußen – Wüste"), (SetType.Snow, "Draußen – Schnee"),
        (SetType.Room, "Innenraum"), (SetType.Street, "Straße"),
    };
    private static readonly (string Id, string Name)[] RoomFloors = { ("Wood", "Holzdielen"), ("Tiles", "Fliesen"), ("Concrete", "Beton"), ("Carpet", "Teppich") };
    private static readonly (ImageStretch Mode, string Name)[] Stretches =
        { (ImageStretch.UniformToFill, "Füllen (zuschneiden)"), (ImageStretch.Uniform, "Einpassen"), (ImageStretch.Fill, "Strecken") };
    private static readonly string[] BgPresets = { "#FFFFFF", "#EEEEEE", "#E6E6E6", "#9E9E9E", "#3A3A3A", "#000000", "#00B140", "#2B6CB0" };

    private void FillScene()
    {
        var root = _sceneBox;
        root.RemoveAllViews();
        // ---- Kamera
        var b = Section(root, "Kamera");
        var grid = new GridLayout(this) { ColumnCount = 4 };
        void Cam(string name, Action act)
        {
            var btn = MakeButton(name, (_, _) => act());
            btn.SetMinWidth(0); btn.SetMinimumWidth(0);
            grid.AddView(btn, new GridLayout.LayoutParams(GridLayout.InvokeSpec(GridLayout.Undefined, 1f), GridLayout.InvokeSpec(GridLayout.Undefined, 1f)) { Width = 0 });
        }
        Cam("Vorne", () => _view.CameraPreset(0, 5)); Cam("3/4", () => _view.CameraPreset(35, 5));
        Cam("Seite", () => _view.CameraPreset(90, 5)); Cam("Hinten", () => _view.CameraPreset(180, 5));
        Cam("Oben", () => _view.CameraPreset(double.NaN, 55)); Cam("Unten", () => _view.CameraPreset(double.NaN, -25));
        Cam("Ganz", () => _view.CameraFit(false)); Cam("Porträt", () => _view.CameraFit(true));
        b.AddView(grid);
        Slider(b, "Brennweite (mm)", 14, 200, () => _view.Camera.FocalLength, v => _view.SetFocalLength(v, _keepSize), live: true);
        Check(b, "Figur gleich groß halten (Abstand anpassen)", () => _keepSize, v => _keepSize = v);
        b.AddView(Note("Kurze Brennweite (24–35 mm) = starke Perspektive, lange (85–135 mm) = flach wie ein Porträtobjektiv."));
        // ---- Licht
        b = Section(root, "Licht");
        Slider(b, "Richtung (°)", -180, 180, () => _light.Azimuth, v => { _light.Azimuth = v; ApplyScene(); }, live: true);
        Slider(b, "Höhe (°)", 5, 90, () => _light.Elevation, v => { _light.Elevation = v; ApplyScene(); }, live: true);
        Slider(b, "Stärke (%)", 0, 150, () => _light.Intensity, v => { _light.Intensity = v; ApplyScene(); }, live: true);
        Slider(b, "Umgebungslicht (%)", 0, 100, () => _light.Ambient, v => { _light.Ambient = v; ApplyScene(); }, live: true);
        Check(b, "Licht folgt der Kamera", () => _light.FollowCamera, v => { _light.FollowCamera = v; ApplyScene(); });
        Check(b, "Schattenwurf", () => _light.CastShadow, v => { _light.CastShadow = v; ApplyScene(); FillScene(); });
        if (_light.CastShadow)
        {
            Slider(b, "Schattenstärke (%)", 0, 100, () => _light.ShadowStrength, v => { _light.ShadowStrength = v; ApplyScene(); }, live: true);
            Slider(b, "Weichheit (%)", 0, 100, () => _light.Softness, v => { _light.Softness = v; ApplyScene(); }, live: true);
        }
        if (_look > 0) Slider(b, "Konturbreite (‰)", 0, 8, () => _light.OutlineWidth, v => { _light.OutlineWidth = v; ApplyScene(); }, live: true, step: 0.5);

        // ---- Hintergrund
        b = Section(root, "Hintergrund");
        var line = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        foreach (var hex in BgPresets)
        {
            var sw = new View(this);
            sw.SetBackgroundColor(Color.ParseColor(hex));
            var lp = new LinearLayout.LayoutParams(Dp(26), Dp(26)) { RightMargin = Dp(4) };
            sw.Click += (_, _) => { _bgColor = hex; ApplyScene(); };
            line.AddView(sw, lp);
        }
        b.AddView(line);
        Check(b, "Boden (Raster)", () => _floor, v => { _floor = v; ApplyScene(); });
        Check(b, "Schatten am Boden", () => _shadow, v => { _shadow = v; ApplyScene(); });
        var imgRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        imgRow.AddView(MakeButton(_bgImageUri == null ? "Bild wählen …" : "Anderes Bild …", (_, _) =>
        {
            var intent = new Intent(Intent.ActionOpenDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType("image/*");
            StartActivityForResult(intent, PickImage);
        }));
        if (_bgImageUri != null) imgRow.AddView(MakeButton("Bild entfernen", (_, _) => { _bgImageUri = null; LoadBackgroundImage(); FillScene(); }));
        b.AddView(imgRow);
        if (_bgImageUri != null)
            b.AddView(MakeSpinner(Stretches.Select(s => s.Name).ToList(), Math.Max(0, Array.FindIndex(Stretches, s => s.Mode == _bgStretch)), i => { _bgStretch = Stretches[i].Mode; ApplyScene(); }));

        // ---- Kulisse
        b = Section(root, "Kulisse");
        b.AddView(MakeSpinner(SetTypes.Select(s => s.Name).ToList(), Math.Max(0, Array.FindIndex(SetTypes, s => s.Type == _set.Type)), i =>
        {
            _set.Type = SetTypes[i].Type; ApplyScene(); FillScene();
        }));
        if (_set.Type is SetType.Studio or SetType.Room)
        {
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            row.AddView(Label(_set.Type == SetType.Room ? "Wandfarbe  " : "Studiofarbe  "));
            row.AddView(ColorButton(() => _set.Color, c => { _set.Color = c; ApplyScene(); }));
            b.AddView(row);
            Slider(b, "Abstand Rückwand (m)", 1.2, 12, () => _set.WallDistance, v => { _set.WallDistance = v; ApplyScene(); }, step: 0.1);
        }
        if (_set.Type == SetType.Room)
        {
            Slider(b, "Raumbreite (m)", 3, 14, () => _set.RoomWidth, v => { _set.RoomWidth = v; ApplyScene(); }, step: 0.5);
            b.AddView(MakeSpinner(RoomFloors.Select(f => f.Name).ToList(), Math.Max(0, Array.FindIndex(RoomFloors, f => f.Id == _set.Floor)), i => { _set.Floor = RoomFloors[i].Id; ApplyScene(); }));
        }
    }

    /// <summary>Szenen-Einstellungen in die Ansicht übernehmen (GL-Thread) und merken.</summary>
    private void ApplyScene()
    {
        _light.Toon = _look > 0; _light.ToonStyle = Math.Max(0, _look - 1);
        var l = _light.Clone(); var set = _set.Clone(); set.Clamp();
        var bg = G.Color.Parse(_bgColor, G.Color.FromRgb(0xEE, 0xEE, 0xEE));
        bool floor = _floor, shadow = _shadow; var stretch = _bgStretch;
        bool marker = _tab == 3;
        _view.QueueEvent(() =>
        {
            var o = _view.Options;
            o.Light = l; o.Background = bg; o.Floor = floor; o.Shadow = shadow; o.Set = set; o.BackgroundStretch = stretch;
            _view.ShowLightMarker = marker;
            _view.RequestRender();
        });
        SaveState();
    }

    /// <summary>Hintergrundbild laden (auf höchstens 2048 px verkleinert) und an die Ansicht geben.</summary>
    private void LoadBackgroundImage()
    {
        GlImage? img = null;
        if (_bgImageUri != null)
            try
            {
                var uri = Android.Net.Uri.Parse(_bgImageUri)!;
                var opt = new BitmapFactory.Options { InJustDecodeBounds = true };
                using (var s0 = ContentResolver!.OpenInputStream(uri)) BitmapFactory.DecodeStream(s0, null, opt);
                int sample = 1;
                while (Math.Max(opt.OutWidth, opt.OutHeight) / sample > 2048) sample *= 2;
                using var s1 = ContentResolver!.OpenInputStream(uri);
                using var bmp = BitmapFactory.DecodeStream(s1, null, new BitmapFactory.Options { InSampleSize = sample, InPreferredConfig = Bitmap.Config.Argb8888 })
                                ?? throw new IOException("Bild nicht lesbar");
                var px = new byte[bmp.Width * bmp.Height * 4];
                var buf = Java.Nio.ByteBuffer.Wrap(px);
                bmp.CopyPixelsToBuffer(buf);
                img = new GlImage { Width = bmp.Width, Height = bmp.Height, Rgba = px };
            }
            catch (Exception ex)
            {
                Toast.MakeText(this, "Hintergrundbild nicht lesbar: " + ex.Message, ToastLength.Long)?.Show();
                _bgImageUri = null;
            }
        _view.QueueEvent(() => { _view.Options.BackgroundImage = img; _view.RequestRender(); });
        SaveState();
    }

    private void OnImagePicked(Android.Net.Uri uri)
    {
        try { ContentResolver?.TakePersistableUriPermission(uri, ActivityFlags.GrantReadUriPermission); } catch { }
        _bgImageUri = uri.ToString();
        LoadBackgroundImage();
        FillScene();
    }

    private void Check(LinearLayout box, string label, Func<bool> get, Action<bool> set)
    {
        var c = new CheckBox(this) { Text = label, Checked = get() };
        c.SetTextColor(Color.LightGray);
        c.CheckedChange += (_, e) => set(e.IsChecked);
        box.AddView(c);
    }
}
