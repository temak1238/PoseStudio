using System.Globalization;
using Avalonia.Platform.Storage;
using PoseStudio.Model;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Mit „Speichern“ abgelegte Szene: ein Ordner mit allen Bildern für die Generierung und der Szene zum Weiterarbeiten.</summary>
internal sealed record SavedScene(string Folder, string Name, IStorageFile Scene, IStorageFile? Preview);

/// <summary>Ablage wie bisher: …\Tablet\&lt;Name&gt;_&lt;Datum&gt;_&lt;Uhrzeit&gt; im gewählten Ordner. Die Swarm-App liest dieselben Ordner und übergeht die Szenen-Datei.</summary>
internal static class SavedScenes
{
    public const string SceneFile = "szene.pose.json";

    /// <summary>Ordnername wie in der heutigen Posieren-App.</summary>
    public static string FolderFor(string name, string stamp) => $"{Folders.SafeName(name).Replace(' ', '_').Replace("(", "").Replace(")", "")}_{stamp}";

    /// <summary>Name ohne Zeitstempel, mit Leerzeichen.</summary>
    public static string NameOf(string folder)
    {
        var p = folder.Split('_');
        return Time(folder) == null ? folder : string.Join(' ', p[..^2]);
    }

    public static DateTime? Time(string folder)
    {
        var p = folder.Split('_');
        return p.Length >= 3 && DateTime.TryParseExact(p[^2] + p[^1], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
    }

    public static async Task<string> SaveAsync(IStorageFolder root, string name, IReadOnlyList<Exporter.Raw> images, byte[] info, PoseData scene)
    {
        var tablet = await Folders.SubfolderAsync(root, TabletTemplate.FolderName); string dir = FolderFor(name, Exporter.Stamp());
        var into = await Task.Run(() => tablet.CreateFolderAsync(dir)) ?? throw new IOException("Der Ordner zum Speichern ließ sich nicht anlegen.");
        foreach (var raw in images) await Folders.WriteAsync(into, raw.Name, await Task.Run(() => raw.Encode(92)));
        await Folders.WriteAsync(into, TabletTemplate.InfoFile, info);
        await Folders.WriteAsync(into, SceneFile, System.Text.Encoding.UTF8.GetBytes(scene.ToJson()));
        return dir;
    }

    /// <summary>Gespeicherte Szenen, neueste zuerst; dazu die Zahl der älteren Ordner ohne Szenen-Datei.</summary>
    public static async Task<(List<SavedScene> Scenes, int Older)> ListAsync(IStorageFolder root)
    {
        var tablet = string.Equals(root.Name, TabletTemplate.FolderName, StringComparison.OrdinalIgnoreCase) ? root : await Folders.FindFolderAsync(root, TabletTemplate.FolderName);
        if (tablet == null) return ([], 0);
        var dirs = (await Folders.ListAsync(tablet)).Where(i => i.Value is IStorageFolder).Select(i => (Name: i.Key, Folder: (IStorageFolder)i.Value)).ToList();
        // Am Tablet ist jeder Ordner eine eigene Abfrage: einige gleichzeitig
        using var some = new SemaphoreSlim(6); int older = 0;
        var found = await Task.WhenAll(dirs.Select(async d =>
        {
            await some.WaitAsync();
            try
            {
                var files = (await Folders.ListAsync(d.Folder)).Where(i => i.Value is IStorageFile).ToDictionary(i => i.Key, i => (IStorageFile)i.Value, StringComparer.OrdinalIgnoreCase);
                if (files.TryGetValue(SceneFile, out var scene)) return new SavedScene(d.Name, NameOf(d.Name), scene, files.GetValueOrDefault(TabletTemplate.PreviewFile(files.Keys)));
                if (files.ContainsKey(TabletTemplate.PoseFile)) Interlocked.Increment(ref older);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            finally { some.Release(); }
        }));
        return (found.OfType<SavedScene>().OrderByDescending(s => Time(s.Folder) ?? DateTime.MinValue).ToList(), older);
    }

    /// <summary>Verkleinertes Vorschaubild für die Kachel.</summary>
    public static async Task<byte[]?> PreviewAsync(SavedScene s)
    {
        if (s.Preview == null) return null;
        var data = await Folders.ReadAsync(s.Preview);
        return await Task.Run(() => { var p = Images.Decode(data, 340, false); return Images.Encode(p.Data, p.Width, p.Height, false, 88); });
    }
}
