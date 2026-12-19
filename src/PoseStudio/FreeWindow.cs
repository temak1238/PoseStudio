using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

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
            // nicht größer als der Bildschirm des öffnenden Fensters
            var scr = ScreenOf(opener);
            if (!double.IsNaN(w.Width) && w.Width > scr.Width) w.Width = scr.Width;
            if (!double.IsNaN(w.Height) && w.Height > scr.Height) w.Height = scr.Height;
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

    /// <summary>Sichtbarer Bereich des Fensters; maximiert/minimiert = Arbeitsbereich SEINES Bildschirms.</summary>
    private static Rect BoundsOf(Window opener) =>
        opener.IsVisible && opener.WindowState == WindowState.Normal && opener.ActualWidth > 0
            ? new Rect(opener.Left, opener.Top, opener.ActualWidth, opener.ActualHeight)
            : ScreenOf(opener);

    /// <summary>Arbeitsbereich des Bildschirms, auf dem das Fenster liegt (in WPF-Einheiten).</summary>
    internal static Rect ScreenOf(Window win)
    {
        try
        {
            var hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd == IntPtr.Zero) return SystemParameters.WorkArea;
            var mon = MonitorFromWindow(hwnd, 2 /*MONITOR_DEFAULTTONEAREST*/);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return SystemParameters.WorkArea;
            var r = new Rect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top);
            var src = PresentationSource.FromVisual(win);
            if (src?.CompositionTarget != null) r.Transform(src.CompositionTarget.TransformFromDevice);
            return r;
        }
        catch { return SystemParameters.WorkArea; }
    }

    private static void CenterOver(Window w, Rect r)
    {
        // innerhalb des Bildschirms halten, auf dem das Fenster gelandet ist (nicht über zwei Bildschirme)
        var area = ScreenOf(w);
        double left = r.Left + (r.Width - w.ActualWidth) / 2, top = r.Top + (r.Height - w.ActualHeight) / 2;
        w.Left = Math.Max(area.Left, Math.Min(left, area.Right - w.ActualWidth));
        w.Top = Math.Max(area.Top, Math.Min(top, area.Bottom - w.ActualHeight));
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}
