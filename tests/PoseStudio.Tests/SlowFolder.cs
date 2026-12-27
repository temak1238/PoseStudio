using System.Reflection;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace PoseStudio.Tests;

/// <summary>Ordner und Dateien, die sich wie auf Android gewählte verhalten: Alles blockiert, auch der Name. Zählt Zugriffe aus dem Oberflächen-Thread.
/// Als Proxy, weil Avalonia eigene Klassen für diese Schnittstellen nicht zulässt.</summary>
public class SlowItem : DispatchProxy
{
    public static int OnUi;
    public static void Block(int ms) { if (Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref OnUi); Thread.Sleep(ms); }

    private string _name = "";
    public byte[] Data { get; private set; } = [];
    public Dictionary<string, IStorageItem> Files { get; } = new();

    public static IStorageFile File(string name) { var f = Create<IStorageFile, SlowItem>(); Of(f)._name = name; return f; }
    public static IStorageFolder Folder(string name, int files = 0)
    {
        var f = Create<IStorageFolder, SlowItem>(); var me = Of(f); me._name = name;
        for (int i = 0; i < files; i++) me.Files[$"alt{i}.png"] = File($"alt{i}.png");
        return f;
    }
    public static SlowItem Of(IStorageItem i) => (SlowItem)(object)i;

    protected override object? Invoke(MethodInfo? m, object?[]? a)
    {
        Block(m!.Name == "get_Name" ? 2 : 20);
        switch (m.Name)
        {
            case "get_Name": return _name;
            case "Dispose": return null;
            case "OpenReadAsync": return Task.FromResult<Stream>(new MemoryStream(Data));
            case "OpenWriteAsync": Data = []; return Task.FromResult<Stream>(new Target(this));
            case "GetItemsAsync": return Items();
            case "GetFolderAsync": return Task.FromResult(Files.GetValueOrDefault((string)a![0]!) as IStorageFolder);
            case "CreateFolderAsync": { var f = Folder((string)a![0]!); Files[(string)a[0]!] = f; return Task.FromResult<IStorageFolder?>(f); }
            case "CreateFileAsync": { string n = (string)a![0]!; if (!Files.TryGetValue(n, out var f)) Files[n] = f = File(n); return Task.FromResult(f as IStorageFile); }
            default: throw new NotSupportedException(m.Name);
        }
    }

    private async IAsyncEnumerable<IStorageItem> Items() { await Task.CompletedTask; foreach (var f in Files.Values.ToList()) yield return f; }

    private sealed class Target(SlowItem file) : MemoryStream { protected override void Dispose(bool on) { if (on) { Block(300); file.Data = ToArray(); } base.Dispose(on); } }
}