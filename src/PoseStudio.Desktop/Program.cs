using Avalonia;

namespace PoseStudio.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<PoseStudio.App.App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
