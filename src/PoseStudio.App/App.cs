using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace PoseStudio.App;

public sealed class App : Application
{
    public override void Initialize()
    {
        // fester Akzent statt der Windows-Farbe
        var blue = Color.Parse("#3D6FF2");
        Styles.Add(new FluentTheme { Palettes = { [ThemeVariant.Dark] = new ColorPaletteResources { Accent = blue }, [ThemeVariant.Light] = new ColorPaletteResources { Accent = blue } } });
        Styles.Add(new Style(x => x.Is<Button>()) { Setters = { new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center), new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(9)) } });
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var view = new ProtoView();
            desktop.MainWindow = new Window { Title = "Pose Studio – Prototyp", Width = 1280, Height = 800, Content = view };
            // Testmodus: --shot <datei.png> [Kulisse] = Messlauf, Fensterbild und Zahlen speichern, beenden
            if (desktop.Args is ["--shot", var file, ..] args) desktop.MainWindow.Opened += async (_, _) =>
            {
                try { await view.ShotAsync(desktop.MainWindow, file, args.Length > 2 ? args[2] : null); }
                catch (Exception ex) { File.WriteAllText(file + ".txt", "FEHLER " + ex); }
                desktop.Shutdown();
            };
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activity) activity.MainViewFactory = () => new ProtoView();
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single) single.MainView = new ProtoView();
        base.OnFrameworkInitializationCompleted();
    }
}
