namespace PoseStudio.App;

/// <summary>Was nur das Gerät kann; die Android-App trägt sich beim Start ein, am PC bleibt es leer.</summary>
public static class Device
{
    /// <summary>Im Hintergrund weiterarbeiten: Text für die Benachrichtigung, null = nichts mehr zu tun.</summary>
    public static Action<string?>? KeepAlive { get; set; }
    /// <summary>Bild oder Video in die Galerie legen.</summary>
    public static Func<string, Task>? SaveToGallery { get; set; }
    /// <summary>Datei an eine andere App weitergeben.</summary>
    public static Func<string, Task>? Share { get; set; }
    /// <summary>Adresse im Browser öffnen.</summary>
    public static Action<string>? OpenUrl { get; set; }
    /// <summary>Daten der abgelösten Swarm-App (nur in der endgültigen Ausgabe).</summary>
    public static OldData? OldData { get; set; }
    /// <summary>Datei mit dem zuständigen Programm öffnen (Videos).</summary>
    public static Func<string, Task>? Open { get; set; }
    /// <summary>Freigegebenen Ordner (Adresse „content://…“) schnell lesen und beschreiben; null = am PC, dort liegen die Dateien offen.</summary>
    public static Func<string, IResultFolder>? OpenTree { get; set; }
    /// <summary>Wann und warum das Gerät die App zuletzt beendet hat; null = weiß das Gerät nicht.</summary>
    public static Func<string>? Exits { get; set; }
}
