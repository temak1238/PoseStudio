using Android.App;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Widget;

namespace PoseStudio.Mobile;

public partial class MainActivity
{
    /// <summary>Farbwähler: Vorschau, Palette, Farbton/Sättigung/Helligkeit und Hex-Eingabe.</summary>
    private void PickColor(string? current, Action<string> picked, string[]? presets = null)
    {
        var hsv = new float[3];
        Color start;
        try { start = Color.ParseColor(string.IsNullOrWhiteSpace(current) ? "#808080" : current); } catch { start = Color.Gray; }
        Color.ColorToHSV(start, hsv);

        var root = new LinearLayout(this) { Orientation = Orientation.Vertical }.Gap(this, 10);
        root.SetPadding(Dp(20), Dp(16), Dp(20), Dp(8));

        var top = new LinearLayout(this) { Orientation = Orientation.Horizontal }.Gap(this, 12);
        top.SetGravity(GravityFlags.CenterVertical);
        var preview = new View(this);
        top.AddView(preview, new LinearLayout.LayoutParams(Dp(64), Dp(44)));
        var hex = new EditText(this) { InputType = InputTypes.ClassText | InputTypes.TextFlagNoSuggestions };
        hex.SetSingleLine(true);
        hex.SetTextColor(Ds.Text);
        hex.Background = Ds.Round(this, Ds.Field, 10);
        hex.SetPadding(Dp(12), 0, Dp(12), 0);
        top.AddView(hex, new LinearLayout.LayoutParams(0, Dp(44), 1));
        root.AddView(top);

        bool updating = false;
        SeekBar? sh = null, ss = null, sv = null;
        string Hex() => "#" + (Color.HSVToColor(hsv).ToArgb() & 0xFFFFFF).ToString("X6");
        void Show(bool fromText = false)
        {
            updating = true;
            preview.Background = Ds.Round(this, Color.HSVToColor(hsv), 10, Ds.Stroke);
            if (!fromText) hex.Text = Hex();
            if (sh != null) sh.Progress = (int)Math.Round(hsv[0]);
            if (ss != null) ss.Progress = (int)Math.Round(hsv[1] * 100);
            if (sv != null) sv.Progress = (int)Math.Round(hsv[2] * 100);
            updating = false;
        }

        SeekBar Bar(string label, int max, Action<int> set)
        {
            root.AddView(Ds.Caption(this, label));
            var s = new SeekBar(this) { Max = max }.Slider();
            s.ProgressChanged += (_, e) => { if (!updating && e.FromUser) { set(e.Progress); Show(); } };
            root.AddView(s);
            return s;
        }
        sh = Bar("Farbton", 360, v => hsv[0] = v);
        ss = Bar("Sättigung", 100, v => hsv[1] = v / 100f);
        sv = Bar("Helligkeit", 100, v => hsv[2] = v / 100f);

        hex.TextChanged += (_, _) =>
        {
            if (updating) return;
            var t = hex.Text?.Trim() ?? "";
            if (!t.StartsWith('#')) t = "#" + t;
            if (t.Length != 7) return;
            try { Color.ColorToHSV(Color.ParseColor(t), hsv); Show(fromText: true); } catch { }
        };

        root.AddView(Ds.Caption(this, "Palette"));
        var grid = new GridLayout(this) { ColumnCount = 8 };
        foreach (var p in presets ?? ColorPresets)
        {
            var sw = new View(this) { Background = Ds.Round(this, Color.ParseColor(p), 8, Ds.Stroke) };
            var lp = new GridLayout.LayoutParams(GridLayout.InvokeSpec(GridLayout.Undefined), GridLayout.InvokeSpec(GridLayout.Undefined, 1f)) { Width = 0, Height = Dp(36) };
            lp.SetMargins(Dp(3), Dp(3), Dp(3), Dp(3));
            sw.Click += (_, _) => { Color.ColorToHSV(Color.ParseColor(p), hsv); Show(); };
            grid.AddView(sw, lp);
        }
        root.AddView(grid);
        Show();

        var scroll = new ScrollView(this);
        scroll.AddView(root);
        new AlertDialog.Builder(this).SetTitle("Farbe")!.SetView(scroll)!
            .SetPositiveButton("Übernehmen", (_, _) => picked(Hex()))!
            .SetNegativeButton("Abbrechen", (_, _) => { })!.Show();
    }

    /// <summary>Kleine Farbfelder plus „Eigene …“ zum Farbwähler.</summary>
    private View SwatchRow(string[] presets, Func<string?> get, Action<string> set)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal }.Gap(this, 6);
        row.SetGravity(GravityFlags.CenterVertical);
        foreach (var hex in presets)
        {
            var sw = new View(this) { Background = Ds.Round(this, Color.ParseColor(hex), 8, Ds.Stroke) };
            sw.Click += (_, _) => set(hex);
            row.AddView(sw, new LinearLayout.LayoutParams(0, Dp(32), 1));
        }
        var own = Ds.Chip(this, "Eigene …", null, false, () => PickColor(get(), set, presets.Concat(ColorPresets).Distinct().ToArray()));
        row.AddView(own, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(36)));
        var hs = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false, FillViewport = true };
        hs.AddView(row);
        return hs;
    }
}
