using Avalonia.Platform.Storage;
using PoseStudio.Model;

namespace PoseStudio.App;

/// <summary>Zielordner für Bilder und Vorlagen. Am Tablet vergibt Android den Zugriff je gewähltem Ordner, am PC gilt ohne Wahl „Bilder\PoseStudio“.</summary>
public sealed class Folders(Settings settings, Func<IStorageProvider?> storage)
{
    public const string UserFolder = "Eigene Vorlagen";

    /// <summary>Ein eigener Ordner ist gewählt.</summary>
    public bool Chosen => settings.Folder != null || PcFolder != null;
    /// <summary>Ordner der bisherigen Ergebnisse am PC: „SwarmUI“ im Zielordner.</summary>
    public string OldResults => Path.Combine(PcFolder ?? DefaultPath, "SwarmUI");
    public bool NeedsChoice => settings.Folder == null && OperatingSystem.IsAndroid();
    public string Label => PcFolder ?? settings.FolderName ?? (OperatingSystem.IsAndroid() ? "Noch kein Ordner gewählt" : DefaultPath);
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "PoseStudio");

    /// <summary>Für diesen PC eingetragener Zielordner.</summary>
    private string? PcFolder => OperatingSystem.IsWindows() ? settings.PcFolders?.FirstOrDefault(p => p.Key.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)).Value : null;

    public async Task<bool> ChooseAsync()
    {
        if (storage() is not { CanPickFolder: true } s) return false;
        var picked = await s.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Ordner für Bilder und Vorlagen" });
        if (picked.Count == 0) return false;
        settings.Folder = await picked[0].SaveBookmarkAsync() ?? throw new IOException("Der Zugriff auf diesen Ordner lässt sich nicht merken.");
        settings.FolderName = picked[0].TryGetLocalPath() ?? picked[0].Name;
        if (OperatingSystem.IsWindows() && picked[0].TryGetLocalPath() is { } path) { (settings.PcFolders ??= new())[Environment.MachineName] = path; settings.Folder = settings.FolderName = null; }
        return true;
    }

    /// <summary>Gewählter Ordner bzw. Standardordner; null, wenn keiner erreichbar ist.</summary>
    public async Task<IStorageFolder?> OpenAsync()
    {
        if (storage() is not { } s) return null;
        if (PcFolder is { } pc) { Directory.CreateDirectory(pc); return await s.TryGetFolderFromPathAsync(new Uri(Path.GetFullPath(pc) + Path.DirectorySeparatorChar)); }
        if (settings.Folder is { } mark) return await s.OpenFolderBookmarkAsync(mark);
        if (OperatingSystem.IsAndroid()) return null;
        Directory.CreateDirectory(DefaultPath);
        return await s.TryGetFolderFromPathAsync(new Uri(DefaultPath + Path.DirectorySeparatorChar));
    }

    // Auf Android arbeiten alle Zugriffe auf gewählte Ordner blockierend, auch die mit „Async“ im Namen, und schon der Name jeder Datei
    // ist eine eigene Abfrage. Im Oberflächen-Thread hing die App bei vollen Ordnern sekundenlang, deshalb läuft hier alles im Hintergrund.

    /// <summary>Dateien und Unterordner eines Ordners nach Namen.</summary>
    public static Task<Dictionary<string, IStorageItem>> ListAsync(IStorageFolder folder) => Task.Run(async () =>
    {
        var all = new Dictionary<string, IStorageItem>(StringComparer.OrdinalIgnoreCase); await foreach (var i in folder.GetItemsAsync()) all[i.Name] = i;
        return all;
    });

    /// <summary>Unterordner; null, wenn es ihn nicht gibt.</summary>
    public static Task<IStorageFolder?> FindFolderAsync(IStorageFolder folder, string name) => Task.Run(async () =>
        await folder.GetFolderAsync(name) ?? (await ListAsync(folder)).GetValueOrDefault(name) as IStorageFolder);   // die Liste findet auch andere Großschreibung

    public static Task<IStorageFolder> SubfolderAsync(IStorageFolder folder, string name) => Task.Run(async () =>
        string.Equals(folder.Name, name, StringComparison.OrdinalIgnoreCase) ? folder
        : await FindFolderAsync(folder, name) ?? await folder.CreateFolderAsync(name) ?? throw new IOException($"Der Ordner „{name}“ ließ sich nicht anlegen."));

    /// <summary>Datei schreiben; eine gleichnamige wird ersetzt (CreateFileAsync liefert dann die vorhandene).</summary>
    public static Task WriteAsync(IStorageFolder folder, string name, byte[] data) => Task.Run(async () =>
    {
        var file = await folder.CreateFileAsync(name) ?? throw new IOException($"„{name}“ ließ sich nicht anlegen.");
        await using var s = await file.OpenWriteAsync();
        if (s.CanSeek) try { s.SetLength(0); } catch (NotSupportedException) { }
        await s.WriteAsync(data);
    });

    public static Task<byte[]> ReadAsync(IStorageFile file) => Task.Run(async () =>
    {
        await using var s = await file.OpenReadAsync();
        using var m = new MemoryStream(); await s.CopyToAsync(m); return m.ToArray();
    });

    public static string SafeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars().Concat(":*?\"<>|/\\")) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        return name.Length == 0 ? "pose" : name;
    }
}

/// <summary>Eine Pose zur Auswahl: eingebaut oder selbst gespeichert.</summary>
public sealed record Template(string Name, string Category, PoseData Pose)
{
    /// <summary>Gespeichertes Vorschaubild (eigene Vorlagen).</summary>
    public Func<Task<byte[]?>>? Image { get; init; }
    /// <summary>Löschen (nur eigene, die diese App selbst verwaltet).</summary>
    public Func<Task>? Delete { get; init; }
}

/// <summary>Eigene Vorlagen (Name.pose.json und Name.png, wie in den heutigen Programmen): aus dem gewählten Ordner, sonst aus dem Datenordner.
/// Am PC werden die Vorlagen des heutigen Windows-Programms mitgelesen, aber nie verändert.</summary>
public sealed class Templates(Settings settings, Folders folders)
{
    public const string Own = "★ Eigene";
    private const string Ext = ".pose.json";

    private string? LocalFolder => settings.DataFolder is { } d ? Path.Combine(d, "Vorlagen") : null;
    /// <summary>Vorlagen des heutigen Windows-Programms; für Tests änderbar.</summary>
    internal string? OldFolder { get; set; } = OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PoseStudio", "Vorlagen") : null;

    public static IEnumerable<Template> BuiltIn() => Presets.All.Select(p => new Template(p.Name, p.Category, p.ToPose()));

    public async Task<List<Template>> LoadAsync()
    {
        var all = new Dictionary<string, Template>(StringComparer.CurrentCultureIgnoreCase);
        if (folders.Chosen)
            try
            {
                if (await folders.OpenAsync() is { } root && await Folders.FindFolderAsync(root, Folders.UserFolder) is { } dir)
                {
                    var files = await Folders.ListAsync(dir);
                    foreach (var (name, item) in files)
                    {
                        if (item is not IStorageFile f || !name.EndsWith(Ext, StringComparison.OrdinalIgnoreCase)) continue;
                        string bare = name[..^Ext.Length]; var png = files.GetValueOrDefault(bare + ".png") as IStorageFile;
                        try
                        {
                            var pose = PoseData.FromJson(System.Text.Encoding.UTF8.GetString(await Folders.ReadAsync(f)));
                            all.TryAdd(bare, new Template(bare, Own, pose) { Image = png == null ? null : async () => await Folders.ReadAsync(png), Delete = async () => { await f.DeleteAsync(); if (png != null) await png.DeleteAsync(); } });
                        }
                        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }   // eine defekte Datei soll die übrigen nicht verstecken
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var (dir, own) in new[] { (LocalFolder, true), (OldFolder, false) })
        {
            if (dir == null || !Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*" + Ext))
            {
                string bare = Path.GetFileName(file)[..^Ext.Length], png = file[..^Ext.Length] + ".png";
                try
                {
                    all.TryAdd(bare, new Template(bare, Own, PoseData.Load(file))
                    {
                        Image = File.Exists(png) ? async () => await File.ReadAllBytesAsync(png) : null,
                        Delete = own ? () => { File.Delete(file); File.Delete(png); return Task.CompletedTask; } : null,
                    });
                }
                catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
            }
        }
        return all.Values.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Unter diesem Namen speichern; eine gleichnamige eigene Vorlage wird ersetzt.</summary>
    public async Task SaveAsync(string name, PoseData pose, byte[] png)
    {
        name = Folders.SafeName(name);
        var json = System.Text.Encoding.UTF8.GetBytes(pose.ToJson());
        if (folders.Chosen && await folders.OpenAsync() is { } root)
        {
            var dir = await Folders.SubfolderAsync(root, Folders.UserFolder);
            await Folders.WriteAsync(dir, name + Ext, json); await Folders.WriteAsync(dir, name + ".png", png);
            return;
        }
        string local = LocalFolder ?? throw new IOException("Kein Ordner für Vorlagen vorhanden.");
        Directory.CreateDirectory(local);
        await File.WriteAllBytesAsync(Path.Combine(local, name + Ext), json); await File.WriteAllBytesAsync(Path.Combine(local, name + ".png"), png);
    }
}
