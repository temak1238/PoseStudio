using Android.Graphics;
using Android.Views;
using Android.Widget;
using PoseStudio.Model;
using G = PoseStudio.Geometry;

namespace PoseStudio.Mobile;

/// <summary>Seitenleiste: Reiter Kleidung und Haare (Listen aus dem Kern, je nach Figurenstil).</summary>
public partial class MainActivity
{
    private ClothingSettings _clothes = new();
    private HairSettings _hair = new();
    private string _hairColor = "#5A3A2A";
    private LinearLayout _clothBox = null!, _hairBox = null!, _clothSec = null!;
    private int _tab;

    private static readonly string[] ColorPresets =
    {
        "#F4F1EA", "#FFFFFF", "#C8D4E8", "#9FB7D9", "#3E4C6E", "#1F2638", "#2B2B2E", "#7A7A7A",
        "#8A3346", "#C0392B", "#E67E22", "#F1C40F", "#4E7D45", "#2E8B7A", "#6C4AA0", "#D98BB0",
        "#4A3A32", "#7A4A25", "#A0784E", "#D9B88F", "#151515", "#3A2A20", "#D9B866", "#A33A1E",
    };

    private void ShowTab(int tab)
    {
        if (_tab != tab) _contentScroll?.ScrollTo(0, 0);
        _tab = tab;
        _panelInner.Visibility = tab == 0 ? ViewStates.Visible : ViewStates.Gone;
        _clothBox.Visibility = tab == 1 ? ViewStates.Visible : ViewStates.Gone;
        _hairBox.Visibility = tab == 2 ? ViewStates.Visible : ViewStates.Gone;
        _sceneBox.Visibility = tab == 3 ? ViewStates.Visible : ViewStates.Gone;
        MarkTabs();
        if (tab == 1) FillClothes();
        if (tab == 2) FillHair();
        if (tab == 3) FillScene();
        _view.QueueEvent(() => { _view.ShowLightMarker = tab == 3; _view.RequestRender(); });   // Sonne nur im Reiter Szene
    }

    private FigureStyle CurrentStyle => Styles[_style].Style;

    // ================================================================= Kleidung

    private void FillClothes()
    {
        _clothBox.RemoveAllViews();
        var st = CurrentStyle;
        FillFigureList(_clothBox);
        FillBody(_clothBox);
        AddProp(_clothBox);
        _clothSec = Section(_clothBox, "Kleidung");
        if (st == FigureStyle.Mannequin) { _clothSec.AddView(Note("Die Gliederpuppe trägt keine Kleidung.")); return; }
        if (st.IsReal())
        {
            ClothRow("Oberteil", "top", () => _clothes.RealTop, v => _clothes.RealTop = v, () => _clothes.TopColor, c => _clothes.TopColor = c);
            ClothRow("Unterteil / Kleid", "bottom", () => _clothes.RealBottom, v => _clothes.RealBottom = v, () => _clothes.BottomColor, c => _clothes.BottomColor = c);
            ClothRow("Beine (Strümpfe)", "legs", () => _clothes.RealLegs, v => _clothes.RealLegs = v, () => _clothes.LegsColor, c => _clothes.LegsColor = c);
            ClothRow("Schuhe", "shoes", () => _clothes.RealShoes, v => _clothes.RealShoes = v, () => _clothes.ShoeColor, c => _clothes.ShoeColor = c);
            ClothRow("Kopfbedeckung", "hat", () => _clothes.RealHat, v => _clothes.RealHat = v, () => _clothes.HatColor, c => _clothes.HatColor = c);
            _clothSec.AddView(Note("Kleidung aus den MakeHuman-Asset-Packs (CC0), passt sich Körper und Pose an."));
        }
        else
        {
            Row("Oberteil", TopDef.All.Select(t => (t.Id, t.Name)).ToList(), () => _clothes.Top, v => _clothes.Top = v, () => _clothes.TopColor, c => _clothes.TopColor = c);
            Row("Unterteil / Kleid", BottomDef.All.Select(t => (t.Id, t.Name)).ToList(), () => _clothes.Bottom, v => _clothes.Bottom = v, () => _clothes.BottomColor, c => _clothes.BottomColor = c);
            Row("Schuhe", ShoeDef.All.Select(t => (t.Id, t.Name)).ToList(), () => _clothes.Shoes, v => _clothes.Shoes = v, () => _clothes.ShoeColor, c => _clothes.ShoeColor = c);
            Slider(_clothSec, "Weite Rock/Kleid", 40, 220, () => _clothes.Fullness, v => { _clothes.Fullness = v; ApplyClothes(); });
        }
        _clothSec.AddView(MakeButton("Alles ausziehen", (_, _) =>
        {
            _clothes.Top = _clothes.Bottom = _clothes.Shoes = "none";
            _clothes.RealTop = _clothes.RealBottom = _clothes.RealLegs = _clothes.RealShoes = _clothes.RealHat = "none";
            ApplyClothes(); FillClothes();
        }));
    }

    private void ClothRow(string label, string slot, Func<string> get, Action<string> set, Func<string> getColor, Action<string> setColor)
    {
        var items = new List<(string, string)> { ("none", "Keins") };
        items.AddRange(MhCloth.All.Where(c => c.Slot == slot).OrderBy(c => c.Name).Select(c => (c.Id, c.Name)));
        Row(label, items, get, set, getColor, setColor);
    }

    /// <summary>Zeile: Beschriftung, Auswahlliste und Farbknopf.</summary>
    private void Row(string label, List<(string Id, string Name)> items, Func<string> get, Action<string> set, Func<string> getColor, Action<string> setColor)
    {
        _clothSec.AddView(Label(label));
        var line = new LinearLayout(this) { Orientation = Orientation.Horizontal }.Gap(this, 8);
        line.SetGravity(GravityFlags.CenterVertical);
        var spin = MakeSpinner(items.Select(i => i.Name).ToList(), Math.Max(0, items.FindIndex(i => i.Id == get())), i => { set(items[i].Id); ApplyClothes(); });
        line.AddView(spin, new LinearLayout.LayoutParams(0, Dp(48), 1));
        line.AddView(ColorButton(getColor, c => { setColor(c); ApplyClothes(); }), new LinearLayout.LayoutParams(Dp(56), Dp(48)));
        _clothSec.AddView(line);
    }

    private void ApplyClothes()
    {
        var c = _clothes.Clone();
        _view.Change(m => { m.SetClothing(c); m.GroundToFloor(); });
        SaveState();
    }

    // ================================================================= Haare

    private void FillHair()
    {
        _hairBox.RemoveAllViews();
        var st = CurrentStyle;
        var opts = HairOption.For(st);
        _hairBox.AddView(Label("Frisur"));
        _hairBox.AddView(MakeSpinner(opts.Select(o => o.Name).ToList(), HairOption.IndexOf(opts, _hair, st), i =>
        {
            _hair.MhHair = opts[i].MhHair; _hair.Style = opts[i].Style;
            ApplyHair();
            FillHair();   // Pony/Länge je nach Frisur ein-/ausblenden
        }));
        _hairBox.AddView(Label("Haarfarbe"));
        var line = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        line.AddView(ColorButton(() => _hairColor, c => { _hairColor = c; ApplyHair(); }), new LinearLayout.LayoutParams(Dp(56), Dp(48)));
        _hairBox.AddView(line);
        // Eigene Strähnen-Frisuren (alle Figuren): Pony, Länge, Fülle, Wellen, Wind
        bool strands = st.IsReal() ? _hair.MhHair == "none" && _hair.Style != "auto" : st != FigureStyle.Mannequin || _hair.Style != "auto";
        if (strands)
        {
            {
                _hairBox.AddView(Label("Pony"));
                var bangs = BangsDef.All.ToList();
                _hairBox.AddView(MakeSpinner(bangs.Select(b => b.Name).ToList(), Math.Max(0, bangs.FindIndex(b => b.Id == _hair.Bangs)), i => { _hair.Bangs = bangs[i].Id; ApplyHair(); }));
            }
            Slider(_hairBox, "Länge (%)", 40, 180, () => _hair.Length, v => { _hair.Length = v; ApplyHair(); });
            Slider(_hairBox, "Fülle (%)", 50, 200, () => _hair.Volume, v => { _hair.Volume = v; ApplyHair(); });
            Slider(_hairBox, "Wellen (%)", 0, 100, () => _hair.Wave, v => { _hair.Wave = v; ApplyHair(); });
            Slider(_hairBox, "Wind (%)", 0, 100, () => _hair.Wind, v => { _hair.Wind = v; ApplyHair(); });
        }
        else if (st.IsReal()) _hairBox.AddView(Note("Feste Frisur aus dem MakeHuman-Pack Hair 01 (CC0). Die Strähnen-Frisuren am Ende der Liste sind einstellbar und bewegen sich."));
    }

    private void ApplyHair()
    {
        var h = _hair.Clone(); var col = G.Color.Parse(_hairColor, G.Color.FromRgb(0x5A, 0x3A, 0x2A));
        _view.Change(m => { m.SetHair(h); m.HairColor = col; m.GroundToFloor(); });
        SaveState();
    }

    /// <summary>Kleidung und Haare auf eine (neu aufgebaute) Figur übertragen – im GL-Thread.</summary>
    private void ApplyLook(Mannequin m)
    {
        m.SetClothing(_clothes.Clone());
        m.SetHair(_hair.Clone());
        m.HairColor = G.Color.Parse(_hairColor, G.Color.FromRgb(0x5A, 0x3A, 0x2A));
    }

    // ================================================================= Bausteine

    private TextView Label(string text)
    {
        var t = new TextView(this) { Text = text };
        t.SetTextColor(Ds.TextSoft);
        t.SetPadding(0, Dp(10), 0, 0);
        return t;
    }

    private TextView Note(string text)
    {
        var t = new TextView(this) { Text = text, TextSize = 12 };
        t.SetTextColor(Color.Argb(0x90, 0xFF, 0xFF, 0xFF));
        t.SetPadding(0, Dp(10), 0, Dp(4));
        return t;
    }

    private Spinner MakeSpinner(List<string> names, int selected, Action<int> picked)
    {
        var spin = new Spinner(this).AsField(this);
        var ad = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem, names);
        ad.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        spin.Adapter = ad;
        spin.SetSelection(Math.Clamp(selected, 0, Math.Max(0, names.Count - 1)), false);
        bool ready = false;
        spin.ItemSelected += (_, e) => { if (ready) picked(e.Position); };
        spin.Post(() => ready = true);   // die erste Meldung beim Aufbau ignorieren
        return spin;
    }

    private Button ColorButton(Func<string> get, Action<string> set)
    {
        var b = new Button(this) { Text = "" };
        b.SetMinWidth(Dp(56)); b.SetMinimumWidth(Dp(56)); b.SetMinHeight(Dp(40)); b.SetMinimumHeight(Dp(40));
        b.StateListAnimator = null;
        void Paint() => b.Background = Ds.Round(this, Color.ParseColor(G.Color.Parse(get(), G.Colors.Gray).ToString()), 10, Ds.Stroke);
        Paint();
        b.Click += (_, _) => PickColor(get(), c => { set(c); Paint(); });
        return b;
    }

    private void Slider(LinearLayout box, string label, double min, double max, Func<double> get, Action<double> set, bool live = false, double step = 1)
    {
        string Fmt(double v) => step < 1 ? $"{label}: {v:0.0}" : $"{label}: {v:0}";
        var t = Label(Fmt(get()));
        box.AddView(t);
        var sb = new SeekBar(this) { Max = (int)Math.Round((max - min) / step) }.Slider();
        sb.Progress = (int)Math.Round((get() - min) / step);
        sb.ProgressChanged += (_, e) =>
        {
            if (!e.FromUser) return;
            double v = min + e.Progress * step;
            t.Text = Fmt(v);
            if (live) set(v);
        };
        sb.StopTrackingTouch += (_, _) => set(min + sb.Progress * step);   // ohne live erst beim Loslassen (Neuaufbau kostet etwas)
        box.AddView(sb);
    }
}
