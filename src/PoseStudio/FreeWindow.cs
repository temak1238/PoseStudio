using System.Windows;

namespace PoseStudio;

/// <summary>
/// Nebenfenster ohne Owner öffnen: jedes Fenster lässt sich für sich nach vorne holen, eigener
/// Taskleisten-Eintrag. Ein Owner würde das Fenster immer über dem öffnenden halten.
/// Das Fenster schließt mit dem öffnenden Fenster und erscheint mittig darüber.
/// </summary>
public static class FreeWindow
{
    public static void ShowFree(this Window w, Window opener)
    {
        w.Owner = null;
        w.ShowInTaskbar = true;
        if (w.WindowStartupLocation == WindowStartupLocation.CenterOwner)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            // vorläufig ungefähr mittig, im Loaded genau (dann ist die Größe bekannt)
            var r = BoundsOf(opener);
            double w0 = double.IsNaN(w.Width) ? 600 : w.Width, h0 = double.IsNaN(w.Height) ? 400 : w.Height;
            w.Left = r.Left + (r.Width - w0) / 2; w.Top = r.Top + (r.Height - h0) / 2;
            w.Loaded += (_, _) => CenterOver(w, BoundsOf(opener));
        }
        if (w.Icon == null) w.Icon = opener.Icon;
        EventHandler close = (_, _) => { if (w.IsLoaded) w.Close(); };
        opener.Closed += close;
        w.Closed += (_, _) => opener.Closed -= close;
        w.Show();
    }

    /// <summary>Sichtbarer Bereich des Fensters; maximiert/minimiert = Arbeitsbereich.</summary>
    private static Rect BoundsOf(Window opener) =>
        opener.IsVisible && opener.WindowState == WindowState.Normal && opener.ActualWidth > 0
            ? new Rect(opener.Left, opener.Top, opener.ActualWidth, opener.ActualHeight)
            : SystemParameters.WorkArea;

    private static void CenterOver(Window w, Rect r)
    {
        var area = SystemParameters.VirtualScreenWidth > 0
            ? new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)
            : SystemParameters.WorkArea;
        double left = r.Left + (r.Width - w.ActualWidth) / 2, top = r.Top + (r.Height - w.ActualHeight) / 2;
        w.Left = Math.Max(area.Left, Math.Min(left, area.Right - w.ActualWidth));
        w.Top = Math.Max(area.Top, Math.Min(top, area.Bottom - w.ActualHeight));
    }
}
