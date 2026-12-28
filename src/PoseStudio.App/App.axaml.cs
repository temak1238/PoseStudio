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

    public override void Initialize() { TouchGuard.Register(); AvaloniaXamlLoader.Load(this); }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Testmodus: --shot <datei.png> [Kulisse] = Messlauf, Fensterbild und Zahlen speichern, beenden; ohne eigene Einstellungen
            bool shot = desktop.Args is ["--shot" or "--pose-test" or "--swarm-test", _, ..], swarm = shot && desktop.Args![0] == "--swarm-test", pose = swarm || shot && desktop.Args![0] == "--pose-test";
            if (pose) Directory.CreateDirectory(desktop.Args![1]);
            var settings = shot ? Settings.Load(pose ? desktop.Args![1] : null) : Settings.Load(Settings.DefaultFolder, Edition.Old);
            // Ergebnisse gehören in den Zielordner, dort findet sie auch das Tablet; frühere im Datenordner bleiben in der Liste
            if (Edition.Final && !shot && OperatingSystem.IsWindows()) settings.OldResults = true;
            var view = new MainView(settings);
            var w = desktop.MainWindow = new Window { Title = Edition.Final ? "Pose Studio" : "Pose Studio (Testversion)", Width = 1280, Height = 800, MinWidth = 480, MinHeight = 480, Content = view, Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://PoseStudio.App/Assets/PoseStudio.ico"))) };
            if (!shot) w.Opened += (_, _) => ((IHost)view).Run(view.StartAsync);
            if (!shot) w.Closing += (_, _) => view.Finish();
            if (shot) w.Opened += async (_, _) =>
            {
                string file = desktop.Args![1];
                try { if (pose) File.WriteAllText(Path.Combine(file, "ergebnis.txt"), swarm ? await SwarmSelfTest.RunAsync(view, file) : await SelfTest.RunAsync(view.Pose, file)); else await view.ShotAsync(w, file, desktop.Args.Length > 2 ? desktop.Args[2] : null); }
                catch (Exception ex) { File.WriteAllText(pose ? Path.Combine(file, "ergebnis.txt") : file + ".txt", "FEHLER " + ex); }
                desktop.Shutdown();
            };
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activity) activity.MainViewFactory = Mobile;
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single) single.MainView = Mobile();
        base.OnFrameworkInitializationCompleted();
    }

    private MainView? _view;

    /// <summary>Android baut das Fenster neu auf, obwohl die App noch läuft, z. B. nach dem Wegwischen aus der Übersicht während einer Generierung.
    /// Dann dieselbe Oberfläche weiterzeigen: Eine zweite würde alles neu laden und die laufende Warteschlange doppelt führen.</summary>
    internal MainView Mobile()
    {
        if (_view is { } old) { if (old.Parent is ContentControl c) c.Content = null; return old; }
        var view = _view = new MainView(Settings.Load(Settings.DefaultFolder, Edition.Old));
        // Android darf Apps im Hintergrund jederzeit beenden
        if (this.TryGetFeature<IActivatableLifetime>() is { } life) { life.Deactivated += (_, _) => view.Hidden(); life.Activated += (_, _) => view.Resumed(); }
        view.AttachedToVisualTree += Restore;
        void Restore(object? sender, VisualTreeAttachmentEventArgs e) { view.AttachedToVisualTree -= Restore; ((IHost)view).Run(view.StartAsync); }
        return view;
    }
}
