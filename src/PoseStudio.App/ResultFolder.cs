using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Datei in einem Ergebnis-Ordner; <paramref name="Key"/> ist, was der Ordner zum Öffnen braucht.</summary>
/// <param name="Modified">Änderungszeit in Millisekunden seit 1970 (UTC).</param>
public sealed record FolderFile(string Name, long Size, long Modified, object Key);

/// <summary>Ein Ordner mit Ergebnissen: am PC ein gewöhnlicher, am Tablet einer, den Android freigegeben hat. Alles läuft im Hintergrund.</summary>
public interface IResultFolder
{
    Task<List<FolderFile>> ListAsync();
    Task<byte[]> ReadAsync(FolderFile file);
    /// <param name="old">Vorhandene Datei gleichen Namens, die ersetzt wird.</param>
    Task<FolderFile> WriteAsync(string name, byte[] data, FolderFile? old);
    /// <summary>Löschen; eine schon verschwundene Datei ist kein Fehler.</summary>
    Task DeleteAsync(FolderFile file);
}

/// <summary>Gewöhnlicher Ordner. Fehlt er, ist er leer.</summary>
public sealed class LocalFolder(string path) : IResultFolder
{
    private static FolderFile Of(FileInfo f) => new(f.Name, f.Length, new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds(), f.FullName);
    public static List<FolderFile> List(string path) { var d = new DirectoryInfo(path); return d.Exists ? d.EnumerateFiles().Select(Of).ToList() : []; }
    public Task<List<FolderFile>> ListAsync() => Task.Run(() => List(path));
    public Task<byte[]> ReadAsync(FolderFile file) => Task.Run(() => File.ReadAllBytes((string)file.Key));
    public Task<FolderFile> WriteAsync(string name, byte[] data, FolderFile? old) => Task.Run(() => { Directory.CreateDirectory(path); string to = Path.Combine(path, name); File.WriteAllBytes(to, data); return Of(new FileInfo(to)); });
    public Task DeleteAsync(FolderFile file) => Task.Run(() => File.Delete((string)file.Key));
}

/// <summary>Der gemeinsame Ordner am Tablet: der eigene Unterordner, in den es schreibt, und die der anderen Geräte.</summary>
/// <param name="Own">null = gibt es noch nicht.</param>
/// <param name="CreateOwn">Legt den eigenen Unterordner an.</param>
public sealed record SharedFolders(IResultFolder? Own, Func<Task<IResultFolder>> CreateOwn, IReadOnlyList<(string Place, IResultFolder Folder)> Others);
