using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace PoseStudio.App;

public partial class App : Application
{
    /// <summary>Gezeigtes Design (true = dunkel), für Teile außerhalb von Avalonia wie die Android-Statusleiste.</summary>
    public static event Action<bool>? DarkChanged;
    public static bool IsDark { get; private set; } = true;
    internal static void ReportTheme(bool dark) { IsDark = dark; DarkChanged?.Invoke(dark); }

    /// <summary>null = wie das Gerät, auch wenn es später umschaltet.</summary>
    internal static ThemeVariant ThemeOf(bool? dark) => dark switch { true => ThemeVariant.Dark, false => ThemeVariant.Light, _ => ThemeVariant.Default };

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Testmodus: --shot <datei.png> [Kulisse] = Messlauf, Fensterbild und Zahlen speichern, beenden; ohne eigene Einstellungen
            bool shot = desktop.Args is ["--shot", _, ..];
            var view = new MainView(Settings.Load(shot ? null : Settings.DefaultFolder));
            var w = desktop.MainWindow = new Window { Title = "Pose Studio (Testversion)", Width = 1280, Height = 800, MinWidth = 480, MinHeight = 480, Content = view };
            w.Closing += (_, _) => view.SaveState();
            if (shot) w.Opened += async (_, _) =>
            {
                string file = desktop.Args![1];
                try { await view.ShotAsync(w, file, desktop.Args.Length > 2 ? desktop.Args[2] : null); }
                catch (Exception ex) { File.WriteAllText(file + ".txt", "FEHLER " + ex); }
                desktop.Shutdown();
            };
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activity) activity.MainViewFactory = Mobile;
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single) single.MainView = Mobile();
        base.OnFrameworkInitializationCompleted();
    }

    private MainView Mobile()
    {
        var view = new MainView(Settings.Load(Settings.DefaultFolder));
        // Android darf Apps im Hintergrund jederzeit beenden
        if (this.TryGetFeature<IActivatableLifetime>() is { } life) life.Deactivated += (_, _) => view.SaveState();
        return view;
    }
}
