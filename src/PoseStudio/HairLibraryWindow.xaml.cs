using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using PoseStudio.Model;
using PoseStudio.Rendering;

namespace PoseStudio;

/// <summary>Eine wählbare Frisur: eigene Strähnen-Frisur (Style) oder MakeHuman-Frisur (MhHair) bzw. bewegliche Zöpfe
/// der realistischen Figur (MhHair "none" + Style).</summary>
public sealed class HairChoice : INotifyPropertyChanged
{
    private ImageSource? _image;
    public required string Name { get; init; }
    public required string Category { get; init; }
    public required string MhHair { get; init; }
    public required string Style { get; init; }
    public ImageSource? Image { get => _image; set { _image = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image))); } }
    public event PropertyChangedEventHandler? PropertyChanged;

    public const string Standard = HairOption.Standard;

    /// <summary>Frisuren für einen Figurenstil (Liste aus dem Kern).</summary>
    public static List<HairChoice> For(FigureStyle style) =>
        HairOption.For(style).Select(o => new HairChoice { Name = o.Name, Category = o.Category, MhHair = o.MhHair, Style = o.Style }).ToList();

    /// <summary>Index der aktuellen Frisur in der Liste.</summary>
    public static int IndexOf(List<HairChoice> list, HairSettings h, FigureStyle style) =>
        HairOption.IndexOf(list.Select(c => new HairOption(c.Name, c.Category, c.MhHair, c.Style)).ToList(), h, style);

    /// <summary>Vorschaubild: Kopf und Schultern der aktiven Figur mit dieser Frisur (schräg von vorne).</summary>
    public static BitmapSource RenderThumb(HairChoice c, FigureData figure, Color body, Color hair)
    {
        var m = new Mannequin();
        m.SetFace(figure.Face); m.SetEyeColor(figure.EyeColor);
        m.SetFigure(figure.Style, true, figure.Proportions);
        var hs = figure.HairStyle?.Clone() ?? new HairSettings();
        hs.MhHair = c.MhHair; hs.Style = c.Style; hs.Wind = 0; hs.Lift = 0;
        m.SetHair(hs);
        m.BodyColor = body.ToCore(); m.HairColor = hair.ToCore();
        m.SetPose(new PoseData()); m.GroundToFloor();
        var t = m.NoseWorld;
        var target = new PoseStudio.Geometry.Point3D(t.X, t.Y - 0.03, t.Z - 0.1);
        var cam = new OrbitCamera { Yaw = 30, Pitch = 4, FocalLength = 50, Target = target, Distance = 0.95 };
        var o = new SceneOptions { Background = Color.FromRgb(0xEC, 0xEC, 0xEC), Floor = false, Shadow = false, Light = new LightSettings { CastShadow = false, ShowSource = false } };
        return SceneFactory.Render(m, cam, o, 150, 150);
    }

    /// <summary>Aus dem Cache (Version, Stil, Gesicht, Frisur, Farben) oder neu erzeugen.</summary>
    public static ImageSource CachedThumb(HairChoice c, FigureData figure, Color body, Color hair, string version)
    {
        Directory.CreateDirectory(AppPaths.CacheDir);
        string safe = string.Concat((c.MhHair + "_" + c.Style).Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
        var path = Path.Combine(AppPaths.CacheDir, $"frisur3_{version}_{figure.Style}_{figure.Face}{figure.EyeColor?.TrimStart('#')}_{safe}_{body.R:X2}{body.G:X2}{body.B:X2}_{hair.R:X2}{hair.G:X2}{hair.B:X2}.png");
        if (File.Exists(path))
            try
            {
                var bi = new BitmapImage(); bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(path); bi.EndInit(); bi.Freeze();
                return bi;
            }
            catch { }
        var bmp = RenderThumb(c, figure, body, hair);
        try { SceneFactory.SavePng(bmp, path); } catch { /* Cache ist optional */ }
        return bmp;
    }
}

/// <summary>Frisuren-Auswahl mit Vorschaubildern (wie die Posen-Bibliothek).</summary>
public partial class HairLibraryWindow : Window
{
    private readonly Func<FigureData> _figure;
    private readonly Func<Color> _body, _hair;
    private readonly Action<HairChoice> _apply;
    private readonly string _version;
    private List<HairChoice> _all = new();
    private readonly Queue<HairChoice> _queue = new();
    private bool _running;

    public HairLibraryWindow(Func<FigureData> figure, Func<Color> body, Func<Color> hair, Action<HairChoice> apply, string version)
    {
        InitializeComponent();
        _figure = figure; _body = body; _hair = hair; _apply = apply; _version = version;
        Reload();
    }

    /// <summary>Liste passend zum aktuellen Figurenstil neu aufbauen (auch nach Stil- oder Farbwechsel).</summary>
    public void Reload()
    {
        var fd = _figure();
        _all = HairChoice.For(fd.Style);
        var cats = new List<string> { "Alle" };
        cats.AddRange(_all.Select(e => e.Category).Distinct());
        var sel = CategoryCombo.SelectedItem as string;
        CategoryCombo.ItemsSource = cats;
        CategoryCombo.SelectedItem = sel != null && cats.Contains(sel) ? sel : "Alle";
        ApplyFilter();
        var cur = _all[HairChoice.IndexOf(_all, fd.HairStyle ?? new HairSettings(), fd.Style)];
        Tiles.SelectedItem = cur;
        _queue.Clear();
        foreach (var e in _all) _queue.Enqueue(e);
        if (!_running) Next();
    }

    private void Next()
    {
        if (_queue.Count == 0) { _running = false; return; }
        _running = true;
        Dispatcher.BeginInvoke(() =>
        {
            var e = _queue.Dequeue();
            try { e.Image = HairChoice.CachedThumb(e, _figure(), _body(), _hair(), _version); } catch { /* ohne Bild weiter */ }
            Next();
        }, DispatcherPriority.Background);
    }

    private void ApplyFilter()
    {
        var cat = CategoryCombo.SelectedItem as string ?? "Alle";
        var q = SearchBox.Text?.Trim() ?? "";
        Tiles.ItemsSource = _all.Where(e => (cat == "Alle" || e.Category == cat) &&
                                            (q.Length == 0 || e.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase))).ToList();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyFilter();

    private void Tiles_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyButton.IsEnabled = Tiles.SelectedItem is HairChoice;

    private void Tiles_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not HairChoice c) return;
        _apply(c);
        Close();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Tiles.SelectedItem is HairChoice c) _apply(c);
    }
}
