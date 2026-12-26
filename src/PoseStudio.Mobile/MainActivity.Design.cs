using Android.Graphics;
using Android.Views;
using Android.Widget;
using PoseStudio.Model;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.Mobile;

/// <summary>Neues Design (docs/Plan-Design.md): schwebende Elemente in der Ansicht, Menü, einklappbares Bedienfeld.</summary>
public partial class MainActivity
{
    private Button? _formatChip, _lookChip;
    private LinearLayout _looksGroup = null!;
    private LinearLayout _figureChips = null!, _rail = null!;
    private FrameLayout _handle = null!;
    private bool _panelCollapsed;
    private LinearLayout[] _tiles = Array.Empty<LinearLayout>(), _railTiles = Array.Empty<LinearLayout>();

    private static readonly (int Icon, string Name)[] TabDefs =
    {
        (Resource.Drawable.ic_pose, "Pose"), (Resource.Drawable.ic_figur, "Figur"), (Resource.Drawable.ic_haare, "Haare"), (Resource.Drawable.ic_szene, "Szene"),
    };

    private void SetLook(int look)
    {
        _look = Math.Clamp(look, 0, Looks.Length - 1);
        ApplyScene();
        UpdateLabels();
        if (_tab == 3) FillScene();   // Konturbreite nur im Cel-Shading
    }

    private void ShowMoreMenu(View anchor)
    {
        var menu = new PopupMenu(this, anchor);
        menu.Menu!.Add(0, 1, 0, "Format: " + Formats[_format].Name + " …");
        menu.Menu.Add(0, 2, 1, "Kamera zurücksetzen");
        menu.Menu.Add(0, 3, 2, "Speicherordner …");
        menu.Menu.Add(0, 4, 3, $"Größe der Bedienung: {UiScale.Get(this)} % …");
        menu.MenuItemClick += (_, e) =>
        {
            switch (e.Item!.ItemId)
            {
                case 1: ChooseFormat(); break;
                case 2: _view.CameraFit(false); _view.CameraPreset(0, 5); break;
                case 4: ChooseUiScale(); break;
                case 3: _saveAfterPick = false; ChooseFolder(); break;
            }
        };
        menu.Show();
    }

    /// <summary>Regler 60–130 %; „Übernehmen“ baut die Oberfläche in der neuen Größe auf (die Szene bleibt).</summary>
    private void ChooseUiScale()
    {
        int now = UiScale.Get(this), pick = now;
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        box.SetPadding(Dp(24), Dp(12), Dp(24), 0);
        var label = new TextView(this) { TextSize = 18, Text = $"{now} %" };
        var bar = new SeekBar(this) { Max = (UiScale.Max - UiScale.Min) / UiScale.Step, Progress = (now - UiScale.Min) / UiScale.Step, ContentDescription = "Größe der Bedienung" }.Slider();
        bar.ProgressChanged += (_, e) => { pick = UiScale.Min + e.Progress * UiScale.Step; label.Text = $"{pick} %"; };
        box.AddView(label); box.AddView(bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(48)));
        void Use(int percent) { if (percent == now) return; UiScale.Set(this, percent); SaveState(); Recreate(); }
        new Android.App.AlertDialog.Builder(this).SetTitle("Größe der Bedienung")!.SetView(box)!
            .SetPositiveButton("Übernehmen", (_, _) => Use(pick))!.SetNeutralButton("100 %", (_, _) => Use(100))!.SetNegativeButton("Abbrechen", (_, _) => { })!.Show();
    }

    private void ChooseFormat()
    {
        new Android.App.AlertDialog.Builder(this).SetTitle("Format")!
            .SetSingleChoiceItems(Formats.Select(f => f.Name).ToArray(), _format, (s, e) =>
            {
                _format = e.Which; _frame.Aspect = Formats[_format].Aspect; UpdateLabels(); SaveState();
                (s as Android.App.AlertDialog)?.Dismiss();
            })!
            .Show();
    }

    /// <summary>Figuren-Chips oben links, Format oben rechts, Kameraleiste unten, Infozeile unten rechts.</summary>
    private void BuildViewOverlays(FrameLayout v)
    {
        _figureChips = new LinearLayout(this) { Orientation = Orientation.Horizontal };   // Lücken über RightMargin
        v.AddView(_figureChips, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Top | GravityFlags.Left) { LeftMargin = Dp(14), TopMargin = Dp(14) });

        var right = new LinearLayout(this) { Orientation = Orientation.Horizontal }.Gap(this, 8);
        _lookChip = Ds.Chip(this, Looks[_look] + " ▾", null, false, () =>
            new Android.App.AlertDialog.Builder(this).SetTitle("Darstellung")!
                .SetSingleChoiceItems(Looks, _look, (s, e) => { (s as Android.App.AlertDialog)?.Dismiss(); SetLook(e.Which); })!.Show());
        _lookChip.Visibility = ViewStates.Gone;
        _formatChip = Ds.Chip(this, Formats[_format].Name + " ▾", null, false, ChooseFormat);
        right.AddView(_lookChip); right.AddView(_formatChip);
        v.AddView(right, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Top | GravityFlags.Right) { RightMargin = Dp(36), TopMargin = Dp(14) });

        var (cams, items) = Ds.Segments(this, new[] { "Vorne", "3/4", "Seite", "Hinten", "Ganz" }, i =>
        {
            switch (i)
            {
                case 0: _view.CameraPreset(0, 5); break;
                case 1: _view.CameraPreset(35, 5); break;
                case 2: _view.CameraPreset(90, 5); break;
                case 3: _view.CameraPreset(180, 5); break;
                default: _view.CameraFit(false); break;
            }
        }, 44);
        cams.Background = Ds.Round(this, Color.Argb(0xCC, 0x13, 0x16, 0x1C), 14, Ds.Stroke);
        Ds.MarkSegments(this, items, -1);
        v.AddView(cams, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.Left) { LeftMargin = Dp(14), BottomMargin = Dp(14) });

        _info = new TextView(this) { Text = _status, TextSize = 12 };
        _info.SetTextColor(Color.ParseColor("#8790A0"));
        _info.SetMaxWidth(Dp(420));
        v.AddView(_info, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.Right) { RightMargin = Dp(36), BottomMargin = Dp(18) });

        // Griff zum Ein-/Ausklappen: am linken Rand des Bedienfelds, senkrecht mittig – in beiden Zuständen an derselben Stelle
        _handle = new FrameLayout(this) { Clickable = true, ContentDescription = "Bedienfeld einklappen" };
        _handle.Background = Ds.Round(this, Ds.Surface, 0, Ds.Stroke, new float[] { 10, 10, 0, 0, 0, 0, 10, 10 });
        var arrow = new TextView(this) { Text = "›", TextSize = 18, Gravity = GravityFlags.Center };
        arrow.SetTextColor(Ds.TextSoft);
        _handle.AddView(arrow, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _handle.Click += (_, _) => { _panelCollapsed = !_panelCollapsed; arrow.Text = _panelCollapsed ? "‹" : "›"; _handle.ContentDescription = _panelCollapsed ? "Bedienfeld ausklappen" : "Bedienfeld einklappen"; ApplyOrientation(); };
        v.AddView(_handle, new FrameLayout.LayoutParams(Dp(24), Dp(72), GravityFlags.Right | GravityFlags.CenterVertical));
    }

    /// <summary>Chips der Figuren in der Ansicht: antippen = aktiv, aktive antippen = Figurenstil wählen, + = neue Figur.</summary>
    private void RefreshFigureChips()
    {
        if (_figureChips == null) return;
        _figureChips.RemoveAllViews();
        for (int i = 0; i < _specs.Count; i++)
        {
            int idx = i;
            var pal = ControlPalette.Figures[i % ControlPalette.Figures.Length];
            string label = i == _active ? $"Figur {i + 1} · {Styles[Math.Clamp(_specs[i].Style, 0, Styles.Length - 1)].Name} ▾" : $"Figur {i + 1}";
            var c = Ds.Chip(this, label, Color.Rgb(pal.R, pal.G, pal.B), i == _active, () =>
            {
                if (idx == _active) ChooseStyle();
                else _view.QueueEvent(() => _view.SetActive(idx));
            });
            _figureChips.AddView(c, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { RightMargin = Dp(8) });
        }
        var add = Ds.Chip(this, "+", null, false, () =>
        {
            var sp = CaptureSpec(); sp.Clothes = new ClothingSettings(); sp.Hair = new HairSettings();
            AddFigure(sp, Presets.All.First(p => p.Name == "Neutral stehen (A-Pose)").ToPose());
        });
        add.ContentDescription = "Figur hinzufügen";
        _figureChips.AddView(add);
    }

    /// <summary>Figurenstil der aktiven Figur aus einer Liste wählen.</summary>
    private void ChooseStyle()
    {
        new Android.App.AlertDialog.Builder(this).SetTitle("Figurenstil")!
            .SetSingleChoiceItems(Styles.Select(s => s.Name).ToArray(), _style, (s, e) =>
            {
                (s as Android.App.AlertDialog)?.Dismiss();
                if (e.Which == _style) return;
                bool wasFemale = Styles[_style].Style.IsFemale();
                _style = e.Which;
                bool female = Styles[_style].Style.IsFemale();
                if (wasFemale != female && Math.Abs(_props.HeightCm - (wasFemale ? 168 : 180)) < 0.5) _props.HeightCm = female ? 168 : 180;
                RebuildFigure();
                UpdateLabels();
                if (_tab != 0) ShowTab(_tab);
            })!
            .Show();
    }

    /// <summary>Schmale Leiste mit den Reiter-Symbolen (eingeklapptes Bedienfeld, Querformat).</summary>
    private View BuildRail()
    {
        _rail = new LinearLayout(this) { Orientation = Orientation.Vertical, Visibility = ViewStates.Gone };
        _rail.SetBackgroundColor(Ds.Surface);
        _rail.SetPadding(Dp(10), Dp(10), Dp(10), Dp(10));
        _railTiles = TabDefs.Select((t, i) =>
        {
            var tile = Ds.TabTile(this, t.Icon, "", () => { _panelCollapsed = false; ApplyOrientation(); ShowTab(i); });
            tile.ContentDescription = t.Name;
            tile.RemoveViewAt(1);
            _rail.AddView(tile, new LinearLayout.LayoutParams(Dp(52), Dp(52)) { BottomMargin = Dp(6) });
            return tile;
        }).ToArray();
        return _rail;
    }

    /// <summary>Reiter als Kacheln (Symbol + Text).</summary>
    private View BuildTabs()
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetPadding(Dp(10), Dp(10), Dp(10), Dp(6));
        _tiles = TabDefs.Select((t, i) =>
        {
            var tile = Ds.TabTile(this, t.Icon, t.Name, () => ShowTab(i));
            row.AddView(tile, new LinearLayout.LayoutParams(0, Dp(56), 1) { RightMargin = i < 3 ? Dp(4) : 0 });
            return tile;
        }).ToArray();
        return row;
    }

    private void MarkTabs()
    {
        for (int i = 0; i < _tiles.Length; i++) Ds.MarkTile(this, _tiles[i], i == _tab);
        for (int i = 0; i < _railTiles.Length; i++) Ds.MarkTile(this, _railTiles[i], i == _tab);
    }
}
