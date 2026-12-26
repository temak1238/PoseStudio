using System.Reflection;

namespace PoseStudio.App;

/// <summary>Testversion (eigener Ordner, rührt nichts Vorhandenes an) oder endgültige Ausgabe, die die bisherigen Programme ablöst.
/// Gebaut wird die endgültige mit <c>-p:PoseStudioFinal=true</c>.</summary>
public static class Edition
{
#if POSE_FINAL
    public static bool Final => true;
#else
    public static bool Final => false;
#endif
    public static Version Version { get; } = Update.UpdateChecker.Normalize(typeof(Edition).Assembly.GetName().Version ?? new Version(0, 0, 0));

    private static string Of(Environment.SpecialFolder f) => Environment.GetFolderPath(f, Environment.SpecialFolderOption.Create);
    public static string ProgramFolder => Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
    /// <summary>Ordner „Daten“ neben dem Programm: dann liegt alles dort (portabel).</summary>
    public static string PortableFolder => Path.Combine(ProgramFolder, "Daten");
    public static string RoamingFolder => Path.Combine(Of(Environment.SpecialFolder.ApplicationData), "PoseStudio");

    /// <summary>Ablage dieser Ausgabe.</summary>
    public static string DataFolder => !Final ? Path.Combine(Of(Environment.SpecialFolder.LocalApplicationData), "PoseStudio-Neu")
        : !OperatingSystem.IsWindows() ? Path.Combine(Of(Environment.SpecialFolder.LocalApplicationData), "PoseStudio") : Directory.Exists(PortableFolder) ? PortableFolder : RoamingFolder;

    /// <summary>Daten der bisherigen Programme, die beim ersten Start übernommen werden; null = nichts übernehmen.</summary>
    public static OldData? Old => !Final ? null : Device.OldData ?? (OperatingSystem.IsWindows() ? new OldData(File.Exists(Path.Combine(DataFolder, "settings.json")) ? DataFolder : RoamingFolder, false, null, ProgramFolder) : null);
}
