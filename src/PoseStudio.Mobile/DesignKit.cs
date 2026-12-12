using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;

namespace PoseStudio.Mobile;

/// <summary>Design-Sprache der Pose-Studio-Apps (docs/Plan-Design.md): Graphit-Flächen, ein blauer Akzent für Aktionen,
/// Orange nur für die Auswahl in der 3D-Ansicht. Bausteine für Knöpfe, Reiter, Chips, Umschalter und Regler.</summary>
public static class Ds
{
    public static readonly Color Bg = Color.ParseColor("#0F1115");
    public static readonly Color Bar = Color.ParseColor("#13161C");
    public static readonly Color Surface = Color.ParseColor("#161920");
    public static readonly Color Field = Color.ParseColor("#1E222B");
    public static readonly Color Line = Color.ParseColor("#2A2F3A");
    public static readonly Color Stroke = Color.ParseColor("#2E3442");
    public static readonly Color Viewport = Color.ParseColor("#22262F");
    public static readonly Color Text = Color.ParseColor("#E8EAF0");
    public static readonly Color TextSoft = Color.ParseColor("#C9CED8");
    public static readonly Color Muted = Color.ParseColor("#9AA3B2");
    public static readonly Color Accent = Color.ParseColor("#3D6FF2");
    public static readonly Color AccentSoft = Color.ParseColor("#22314F");
    public static readonly Color AccentText = Color.ParseColor("#DCE6FF");
    public static readonly Color Segment = Color.ParseColor("#2B3140");
    public static readonly Color Select = Color.ParseColor("#FF8C1A");
    public static readonly Color Ok = Color.ParseColor("#4CC38A");

    public static int Dp(Context c, float v) => (int)(v * (c.Resources?.DisplayMetrics?.Density ?? 1));

    /// <summary>Abgerundete Fläche (optional mit Rand).</summary>
    public static GradientDrawable Round(Context c, Color fill, float radiusDp, Color? stroke = null, float[]? corners = null)
    {
        var d = new GradientDrawable();
        d.SetColor(fill);
        if (corners != null) d.SetCornerRadii(corners.Select(x => (float)Dp(c, x)).ToArray());
        else d.SetCornerRadius(Dp(c, radiusDp));
        if (stroke is { } s) d.SetStroke(Dp(c, 1), s);
        return d;
    }

    private static void Base(Button b, Context c)
    {
        b.SetAllCaps(false);
        b.StateListAnimator = null;
        b.Elevation = 0;
        b.SetMinHeight(Dp(c, 48)); b.SetMinimumHeight(Dp(c, 48));
        b.SetMinWidth(Dp(c, 48)); b.SetMinimumWidth(Dp(c, 48));
        b.SetPadding(Dp(c, 14), 0, Dp(c, 14), 0);
        b.TextSize = 15;
    }

    /// <summary>Zweitknopf: Feldfarbe, heller Text.</summary>
    public static Button Secondary(this Button b, Context c)
    {
        Base(b, c);
        b.Background = Round(c, Field, 12);
        b.SetTextColor(new ColorStateList(new[] { new[] { -Android.Resource.Attribute.StateEnabled }, Array.Empty<int>() },
            new int[] { Color.Argb(0x66, Text.R, Text.G, Text.B), Text }));
        return b;
    }

    /// <summary>Hauptknopf: Akzent, weiß, halbfett.</summary>
    public static Button Primary(this Button b, Context c)
    {
        Base(b, c);
        b.Background = Round(c, Accent, 12);
        b.SetTextColor(Color.White);
        b.SetTypeface(null, TypefaceStyle.Bold);
        b.SetPadding(Dp(c, 20), 0, Dp(c, 20), 0);
        return b;
    }

    /// <summary>Symbolknopf (48 × 48) mit Vektor-Symbol.</summary>
    public static ImageButton IconButton(Context c, int icon, string description, Action click)
    {
        var b = new ImageButton(c) { ContentDescription = description };
        b.SetImageResource(icon);
        b.SetScaleType(ImageView.ScaleType.Center);
        b.Background = Round(c, Field, 12);
        b.ImageTintList = new ColorStateList(new[] { new[] { -Android.Resource.Attribute.StateEnabled }, Array.Empty<int>() },
            new int[] { Color.ParseColor("#5A6170"), Text });
        b.Click += (_, _) => click();
        b.LayoutParameters = new LinearLayout.LayoutParams(Dp(c, 48), Dp(c, 48)) { LeftMargin = Dp(c, 6) };
        return b;
    }

    /// <summary>Segment-Umschalter (z. B. Darstellung); liefert die Knöpfe zum späteren Markieren.</summary>
    public static (LinearLayout Group, Button[] Items) Segments(Context c, string[] labels, Action<int> pick, float heightDp = 40)
    {
        var g = new LinearLayout(c) { Orientation = Android.Widget.Orientation.Horizontal };
        g.Background = Round(c, Field, 12);
        g.SetPadding(Dp(c, 4), Dp(c, 4), Dp(c, 4), Dp(c, 4));
        var items = new Button[labels.Length];
        for (int i = 0; i < labels.Length; i++)
        {
            int idx = i;
            var b = new Button(c) { Text = labels[i] };
            Base(b, c);
            b.SetMinHeight(Dp(c, heightDp)); b.SetMinimumHeight(Dp(c, heightDp));
            b.Click += (_, _) => pick(idx);
            items[i] = b;
            g.AddView(b, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(c, heightDp)));
        }
        return (g, items);
    }

    public static void MarkSegments(Context c, Button[] items, int active)
    {
        for (int i = 0; i < items.Length; i++)
        {
            items[i].Background = Round(c, i == active ? Segment : Color.Transparent, 9);
            items[i].SetTextColor(i == active ? Color.White : Color.ParseColor("#A8B0BE"));
            items[i].SetTypeface(null, i == active ? TypefaceStyle.Bold : TypefaceStyle.Normal);
        }
    }

    /// <summary>Reiter-Kachel: Symbol über Text.</summary>
    public static LinearLayout TabTile(Context c, int icon, string label, Action click)
    {
        var t = new LinearLayout(c) { Orientation = Android.Widget.Orientation.Vertical, Clickable = true, Focusable = true, ContentDescription = label };
        t.SetGravity(GravityFlags.Center);
        t.SetMinimumHeight(Dp(c, 56));
        var img = new ImageView(c); img.SetImageResource(icon);
        t.AddView(img, new LinearLayout.LayoutParams(Dp(c, 22), Dp(c, 22)));
        var tv = new TextView(c) { Text = label, TextSize = 12, Gravity = GravityFlags.Center };
        tv.SetSingleLine(true);
        t.AddView(tv);
        t.Click += (_, _) => click();
        return t;
    }

    public static void MarkTile(Context c, LinearLayout tile, bool active)
    {
        tile.Background = Round(c, active ? AccentSoft : Color.Transparent, 12);
        var col = active ? AccentText : Color.ParseColor("#A8B0BE");
        if (tile.GetChildAt(0) is ImageView iv) iv.ImageTintList = ColorStateList.ValueOf(col);
        if (tile.ChildCount > 1 && tile.GetChildAt(1) is TextView tv) { tv.SetTextColor(col); tv.SetTypeface(null, active ? TypefaceStyle.Bold : TypefaceStyle.Normal); }
    }

    /// <summary>Chip (rund, 44 dp hoch) mit optionalem Farbpunkt.</summary>
    public static Button Chip(Context c, string text, Color? dot, bool active, Action click)
    {
        var b = new Button(c) { Text = text };
        Base(b, c);
        b.SetMinHeight(Dp(c, 44)); b.SetMinimumHeight(Dp(c, 44));
        b.TextSize = 14;
        b.Background = Round(c, Color.Argb(0xCC, 0x13, 0x16, 0x1C), 22, active ? Accent : Stroke);
        b.SetTextColor(active ? Text : Color.ParseColor("#A8B0BE"));
        if (dot is { } d)
        {
            var g = new GradientDrawable(); g.SetShape(ShapeType.Oval); g.SetColor(d); g.SetSize(Dp(c, 10), Dp(c, 10));
            b.SetCompoundDrawablesWithIntrinsicBounds(g, null, null, null);
            b.CompoundDrawablePadding = Dp(c, 8);
        }
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Regler im neuen Stil (Akzent-Spur, weißer Griff).</summary>
    public static SeekBar Slider(this SeekBar s)
    {
        s.ProgressTintList = ColorStateList.ValueOf(Accent);
        s.ProgressBackgroundTintList = ColorStateList.ValueOf(Line);
        s.ThumbTintList = ColorStateList.ValueOf(Color.White);
        s.SetPadding(s.PaddingLeft, s.PaddingTop + 6, s.PaddingRight, s.PaddingBottom + 6);
        return s;
    }

    /// <summary>Gleichmäßige Lücke zwischen den Kindern eines LinearLayout (ohne Ränder an jedem Element).</summary>
    public static T Gap<T>(this T ll, Context c, float dp) where T : LinearLayout
    {
        var d = new GradientDrawable();
        d.SetColor(Color.Transparent);
        d.SetSize(Dp(c, dp), Dp(c, dp));
        ll.SetDividerDrawable(d);
        ll.ShowDividers = ShowDividers.Middle;
        return ll;
    }

    /// <summary>Auswahlliste im Feldstil.</summary>
    public static Spinner AsField(this Spinner s, Context c)
    {
        s.Background = Round(c, Ds.Field, 12);
        s.SetPadding(Dp(c, 12), 0, Dp(c, 12), 0);
        s.SetMinimumHeight(Dp(c, 48));
        s.SetPopupBackgroundDrawable(Round(c, Ds.Surface, 12, Ds.Stroke));
        return s;
    }

    /// <summary>Abschnittsüberschrift (Großbuchstaben, gedämpft).</summary>
    public static TextView Caption(Context c, string text)
    {
        var t = new TextView(c) { Text = text.ToUpperInvariant(), TextSize = 12, LetterSpacing = 0.04f };
        t.SetTextColor(Muted);
        t.SetTypeface(null, TypefaceStyle.Bold);
        return t;
    }
}
