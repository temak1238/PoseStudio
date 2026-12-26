using Android.Content;
using Android.Content.Res;

namespace PoseStudio.Mobile;

/// <summary>Größe der Bedienung in Prozent (beide Tablet-Apps): Die App bekommt eine eigene Bildschirmdichte. Damit wachsen Knöpfe, Schrift,
/// Menüs und Dialoge gemeinsam, Bilder und die 3D-Ansicht behalten ihre volle Auflösung. Wirkt beim nächsten Aufbau der Oberfläche.</summary>
public static class UiScale
{
    public const int Min = 60, Max = 130, Step = 5;

    private static ISharedPreferences? Prefs(Context c) => c.GetSharedPreferences("bedienung", FileCreationMode.Private);

    public static int Get(Context c)
    {
        try { return Math.Clamp(Prefs(c)?.GetInt("groesse", 100) ?? 100, Min, Max); }
        catch { return 100; }
    }

    /// <summary>Sofort auf die Platte: Danach startet die App gegebenenfalls neu.</summary>
    public static void Set(Context c, int percent) => Prefs(c)?.Edit()?.PutInt("groesse", Math.Clamp(percent, Min, Max))?.Commit();

    /// <summary>Kontext mit angepasster Dichte (für AttachBaseContext der Activity).</summary>
    public static Context? Wrap(Context? c)
    {
        if (c == null || Get(c) is var p && p == 100) return c;
        int dpi = (int)(c.Resources?.Configuration?.DensityDpi ?? 0);
        if (dpi <= 0) return c;
        // nur die Dichte überschreiben, alles andere (Drehung, Sprache …) kommt weiter vom System
        return c.CreateConfigurationContext(new Configuration { DensityDpi = dpi * p / 100 }) ?? c;
    }
}
