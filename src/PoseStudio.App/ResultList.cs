using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Ein Bild (oder Video) der Ergebnisliste; vor der Fertigstellung ein Platzhalter der Warteschlange.</summary>
public sealed class ResultItem
{
    public string Caption { get; set; } = "";
    /// <summary>Datei auf diesem Gerät. Liegt das Bild nur im gemeinsamen Ordner, holt <see cref="ResultList.NeedAsync"/> sie erst dorthin.</summary>
    public string? File { get; set; }
    public string? ServerPath { get; set; }
    public long Seed { get; set; } = -1;
    public bool Starred { get; set; }
    public bool Done { get; set; }
    /// <summary>Vorschau, während das Bild entsteht.</summary>
    public byte[]? Preview { get; set; }
    public double Progress { get; set; }
    /// <summary>Breite durch Höhe; null = noch nicht bekannt.</summary>
    public double? Aspect { get; set; }
    /// <summary>Unterordner eines anderen Geräts; leer = eigener Ordner.</summary>
    public string Place { get; internal set; } = "";
    /// <summary>Entstanden am, nach dem Dateinamen.</summary>
    public DateTime Time { get; internal set; }
    /// <summary>Fundstelle im gemeinsamen Ordner; null = liegt (noch) nur auf diesem Gerät.</summary>
    internal ResultList.Found? Shared { get; set; }
    /// <summary>Stand der Begleitdatei, aus der die Angaben stammen; null = noch nicht gelesen.</summary>
    internal string? Stamp { get; set; }
    /// <summary>War schon einmal im gemeinsamen Ordner. Fehlt es dort später, wurde es auf einem anderen Gerät gelöscht.</summary>
    internal bool Seen { get; set; }
    private JsonObject? _sent;

    internal string Key => Place + "/" + Path.GetFileName(File);
    public bool IsVideo => ResultStore.IsVideo(File);
    /// <summary>So beginnt die Beschriftung nachgebesserter Bilder, seit es das Nachbessern gibt; daran sind auch ältere zu erkennen.</summary>
    internal const string RefinedCaption = "Nachgebessert";
    public bool Refined => Done && Caption.StartsWith(RefinedCaption, StringComparison.Ordinal);
    /// <summary>Gesendete Einstellungen; bei Bedarf aus der Begleitdatei gelesen (mit eingebetteten Bildern oft mehrere MB).</summary>
    public JsonObject? Sent { get => _sent ?? (File is { } f ? ResultStore.ReadSent(f) : null); set => _sent = value; }

    /// <summary>Etwas an dieser Kachel hat sich geändert.</summary>
    public event Action? Changed;
    public void Raise() => Changed?.Invoke();
    /// <summary>Gesendete Einstellungen aus dem Speicher nehmen, sobald sie in der Begleitdatei stehen.</summary>
    internal void Release() { _sent = null; Preview = null; }
}

/// <summary>Ergebnisliste, neueste zuerst. Sie entsteht aus dem Inhalt der Ordner: je Bild eine Begleitdatei mit seinen Angaben. Eine gemeinsame Listendatei gibt es
/// nicht, weil PC und Tablet dieselben Ordner benutzen und sie sich gegenseitig überschreiben würden. Jedes Gerät schreibt in seinen Unterordner und liest alle.</summary>
public sealed class ResultList
{
    /// <summary>Ein Bild in einem Ordner samt Begleitdatei und Standbild.</summary>
    internal sealed record Found(string Place, IResultFolder Folder, FolderFile Image, FolderFile? Side, FolderFile? Poster)
    {
        public string Key => Place + "/" + Image.Name;
        public string Stamp => Side == null ? "" : $"{Side.Size}-{Side.Modified}";
    }

    private readonly List<ResultItem> _items = new();
    private readonly string? _index;
    private readonly Dictionary<string, string> _more = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _writing = new(StringComparer.OrdinalIgnoreCase), _deleted = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _sync = new(1), _meta = new(1), _load = new(2);
    private readonly Dictionary<string, Task> _fetch = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="folder">Eigener Ordner; am Tablet mit gemeinsamem Ordner nur ein begrenzter Zwischenspeicher.</param>
    /// <param name="index">Merkdatei dieses Geräts, damit die Liste beim Start sofort dasteht; null = ohne.</param>
    /// <param name="more">Ordner anderer Geräte (PC): Name → Pfad.</param>
    public ResultList(string folder, string? index = null, IReadOnlyDictionary<string, string>? more = null)
    {
        Folder = folder; _index = index; if (more != null) foreach (var (name, path) in more) _more[name] = path; Directory.CreateDirectory(folder);
        if (LoadIndex() is { } known) { _items.AddRange(known); return; }
        // Gleichzeitig lesen: Die Begleitdateien enthalten oft das Ausgangsbild und bremsen sonst den Start, vor allem auf Netzlaufwerken
        try { _items.AddRange(Sorted(ListLocal().AsParallel().WithDegreeOfParallelism(8).Select(f => { var i = ItemOf(f); try { Take(i, f, f.Side == null ? null : File.ReadAllBytes((string)f.Side.Key)); } catch (Exception e) when (IsIo(e)) { } return i; }).ToList())); }
        catch (Exception e) when (IsIo(e) || e is AggregateException) { }
    }

    public string Folder { get; }
    public IReadOnlyList<ResultItem> Items => _items;
    public IEnumerable<ResultItem> Done => _items.Where(i => i.Done);
    /// <summary>Einträge kamen dazu oder fielen weg.</summary>
    public event Action? Changed;
    /// <summary>Ein Bild ist fertig und gespeichert.</summary>
    public event Action<ResultItem>? Finished;
    /// <summary>So viel darf am Tablet zwischengespeichert bleiben.</summary>
    internal long CacheLimit { get; set; } = 300L << 20;
    internal TimeSpan CacheRest { get; set; } = TimeSpan.FromMinutes(30);

    private static bool IsIo(Exception e) => e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException;

    // ================================================================= Dateien → Einträge

    private static readonly Regex Stamped = new(@"(?<!\d)(20\d{6}_\d{6})(?!\d)");

    /// <summary>Zeitpunkt aus dem Namen (swarm_20261228_201500_0.png), sonst die Änderungszeit der Datei.</summary>
    internal static DateTime TimeOf(string name, long modified) =>
        Stamped.Match(name) is { Success: true } m && DateTime.TryParseExact(m.Value, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : DateTimeOffset.FromUnixTimeMilliseconds(modified).LocalDateTime;

    /// <summary>Kopien, die Syncthing bei Konflikten anlegt, und seine halb übertragenen Dateien.</summary>
    private static bool Foreign(string name) => name.Contains(".sync-conflict-", StringComparison.Ordinal) || name.StartsWith(".syncthing.", StringComparison.Ordinal) || name.StartsWith("~syncthing~", StringComparison.Ordinal);

    private static List<Found> Group(string place, IResultFolder folder, List<FolderFile> files)
    {
        var all = new Dictionary<string, FolderFile>(StringComparer.OrdinalIgnoreCase); foreach (var f in files) all[f.Name] = f;
        return files.Where(f => ResultPrune.IsResultImage(f.Name) && !Foreign(f.Name)).Select(f => new Found(place, folder, f, all.GetValueOrDefault(f.Name + ".json"), all.GetValueOrDefault(ResultStore.PosterOf(f.Name)))).ToList();
    }

    private List<Found> ListLocal()
    {
        var all = Group("", new LocalFolder(Folder), LocalFolder.List(Folder)); foreach (var (name, path) in _more) all.AddRange(Group(name, new LocalFolder(path), LocalFolder.List(path)));
        return all;
    }

    private string PathOf(string place, string name) => place == "" ? Path.Combine(Folder, name) : _more.TryGetValue(place, out var dir) ? Path.Combine(dir, name) : Path.Combine(Folder, "andere", place, name);

    private ResultItem ItemOf(Found f) => new() { File = PathOf(f.Place, f.Image.Name), Place = f.Place, Caption = f.Image.Name, Time = TimeOf(f.Image.Name, f.Image.Modified), Done = true };

    /// <summary>Angaben aus der Begleitdatei übernehmen; null = es gibt keine.</summary>
    private static void Take(ResultItem i, Found f, byte[]? side)
    {
        i.Stamp = f.Stamp; if (side == null) return;
        var m = ResultStore.ReadMeta(side); i.Caption = m.Caption ?? f.Image.Name; i.Seed = m.Seed; i.ServerPath = m.Server; i.Starred = m.Starred;
    }

    private static IEnumerable<ResultItem> Sorted(IEnumerable<ResultItem> items) => items.OrderByDescending(i => i.Time).ThenBy(i => i.File, StringComparer.Ordinal);

    // ================================================================= Merkdatei

    private List<ResultItem>? LoadIndex()
    {
        try
        {
            if (_index == null || !File.Exists(_index) || JsonNode.Parse(File.ReadAllText(_index)) is not JsonObject o || o["items"] is not JsonArray all) return null;
            var list = new List<ResultItem>();
            foreach (var n in all.OfType<JsonObject>())
            {
                string place = (string?)n["place"] ?? "", name = (string?)n["name"] ?? ""; if (name == "") continue;
                list.Add(new ResultItem { Place = place, File = PathOf(place, name), Caption = (string?)n["caption"] ?? name, Seed = (long?)n["seed"] ?? -1, ServerPath = (string?)n["server"], Starred = (bool?)n["starred"] ?? false, Aspect = (double?)n["aspect"], Time = new DateTime((long?)n["time"] ?? 0), Stamp = (string?)n["stamp"], Seen = (bool?)n["seen"] ?? false, Done = true });
            }
            return list;
        }
        catch (Exception e) when (IsIo(e) || e is InvalidOperationException or FormatException) { return null; }
    }

    private Task _saved = Task.CompletedTask;
    /// <summary>Merkdatei ist geschrieben.</summary>
    internal Task Saved => _saved;

    /// <summary>Liste für den nächsten Start merken.</summary>
    public void Remember()
    {
        if (_index == null) return;
        var all = new JsonArray(); foreach (var i in Done.Where(i => i.File != null)) all.Add((JsonNode)new JsonObject { ["place"] = i.Place, ["name"] = Path.GetFileName(i.File), ["caption"] = i.Caption, ["seed"] = i.Seed, ["server"] = i.ServerPath, ["starred"] = i.Starred, ["aspect"] = i.Aspect, ["time"] = i.Time.Ticks, ["stamp"] = i.Stamp, ["seen"] = i.Seen });
        var o = new JsonObject { ["items"] = all };
        _saved = _saved.ContinueWith(_ => { try { Directory.CreateDirectory(Path.GetDirectoryName(_index)!); File.WriteAllText(_index + ".neu", o.ToJsonString()); File.Move(_index + ".neu", _index, true); } catch (Exception e) when (IsIo(e)) { } }, TaskScheduler.Default);
    }

    // ================================================================= Abgleich

    /// <summary>Liste mit den Ordnern abgleichen: neue Bilder anderer Geräte zeigen, dort gelöschte entfernen, eigene hochladen.</summary>
    /// <param name="shared">Gemeinsamer Ordner am Tablet; null = die Dateien liegen unmittelbar auf diesem Gerät.</param>
    public async Task SyncAsync(SharedFolders? shared = null)
    {
        await _sync.WaitAsync();
        try
        {
            var found = shared == null ? await Task.Run(ListLocal) : await ListSharedAsync(shared);
            await ApplyAsync(found, shared != null);
            if (shared != null) { await UploadAllAsync(shared); await TrimAsync(found); }
        }
        finally { _sync.Release(); }
        await ReadMetaAsync();
    }

    /// <summary>PC: Ordner anderer Geräte neu festlegen.</summary>
    public void UseOther(IReadOnlyDictionary<string, string> more) { _more.Clear(); foreach (var (name, path) in more) _more[name] = path; foreach (var i in _items.Where(i => i.Place != "" && i.File != null)) i.File = PathOf(i.Place, Path.GetFileName(i.File!)); }

    /// <summary>Ein anderer gemeinsamer Ordner gilt: Was auf diesem Gerät liegt, wird dorthin neu hochgeladen statt als gelöscht zu gelten.</summary>
    public void ForgetShared() { foreach (var i in _items) { i.Seen = false; i.Shared = null; } Remember(); }

    private async Task<List<Found>> ListSharedAsync(SharedFolders shared)
    {
        // Ein plötzlich fehlender Ordner heißt „SD-Karte weg“, nicht „alles gelöscht“
        if (shared.Own == null && _items.Any(i => i is { Place: "", Seen: true })) throw new IOException("Der gemeinsame Ordner ist nicht erreichbar.");
        var all = shared.Own is { } own ? Group("", own, await own.ListAsync()) : [];
        foreach (var (place, folder) in shared.Others) all.AddRange(Group(place, folder, await folder.ListAsync()));
        return all;
    }

    private async Task ApplyAsync(List<Found> found, bool shared)
    {
        var there = new Dictionary<string, Found>(StringComparer.OrdinalIgnoreCase); foreach (var f in found) there[f.Key] = f;
        // Eigene Dateien am Tablet, die noch nicht hochgeladen sind
        var local = shared ? await Task.Run(() => Group("", new LocalFolder(Folder), LocalFolder.List(Folder))) : [];
        var known = new Dictionary<string, ResultItem>(StringComparer.OrdinalIgnoreCase); foreach (var i in Done.Where(i => i.File != null)) known[i.Key] = i;
        var waiting = local.Where(f => !there.ContainsKey(f.Key)).ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
        var gone = new List<ResultItem>();
        foreach (var (key, i) in known)
        {
            if (there.TryGetValue(key, out var f))
            {
                // Erstmals im gemeinsamen Ordner gefunden, dieselben Angaben: nicht noch einmal lesen
                if (shared && !i.Seen && f.Side != null && i.Stamp?.StartsWith(f.Side.Size + "-", StringComparison.Ordinal) == true) i.Stamp = f.Stamp;
                i.Shared = shared ? f : null; if (shared) i.Seen = true; continue;
            }
            if (shared ? !i.Seen && waiting.ContainsKey(key) : File.Exists(i.File)) continue;
            gone.Add(i);
        }
        var fresh = there.Values.Concat(waiting.Values).Where(f => !known.ContainsKey(f.Key) && !_deleted.Contains(f.Key) && !_writing.Contains(f.Image.Name)).Select(f => (Item: ItemOf(f), Found: f)).OrderByDescending(x => x.Item.Time).ToList();
        foreach (var (i, f) in fresh) if (shared && there.ContainsKey(f.Key)) { i.Shared = f; i.Seen = true; }
        // Die neuesten gleich mit ihren Angaben zeigen, ältere folgen danach
        foreach (var (i, f) in fresh.Take(24)) await ReadMetaAsync(i, f);
        // Inzwischen kann ein Bild fertig oder gelöscht sein
        var now = Done.Where(i => i.File != null).Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        fresh.RemoveAll(x => now.Contains(x.Item.Key) || _deleted.Contains(x.Item.Key));
        foreach (var i in gone) { _items.Remove(i); if (shared) DeleteFile(i.File!); }
        foreach (var (i, _) in fresh) { int at = _items.FindIndex(o => o.Done && (o.Time < i.Time || o.Time == i.Time && string.CompareOrdinal(o.File, i.File) > 0)); _items.Insert(at < 0 ? _items.Count : at, i); }
        _deleted.RemoveWhere(k => !there.ContainsKey(k));
        // Geänderte Begleitdateien, z. B. ein Stern vom anderen Gerät
        foreach (var i in Done) if (there.TryGetValue(i.Key, out var f) && i.Stamp != null && i.Stamp != f.Stamp && !_writing.Contains(f.Image.Name)) { i.Stamp = null; if (shared) TryDelete(i.File + ".json"); }
        foreach (var i in Done) if (i.Stamp == null && (there.GetValueOrDefault(i.Key) ?? waiting.GetValueOrDefault(i.Key)) is { } f) _unread[i] = f;
        if (gone.Count + fresh.Count > 0) Changed?.Invoke(); if (gone.Count + fresh.Count + _unread.Count > 0) Remember();
    }

    private readonly Dictionary<ResultItem, Found> _unread = new();

    private static async Task ReadMetaAsync(ResultItem i, Found f)
    {
        try { var side = f.Side == null ? null : await f.Folder.ReadAsync(f.Side); Take(i, f, side); } catch (Exception e) when (IsIo(e)) { }   // wird beim nächsten Abgleich wieder versucht
    }

    /// <summary>Angaben nachlesen, neueste zuerst. Beim ersten Mal können das am Tablet viele große Dateien sein.</summary>
    private async Task ReadMetaAsync()
    {
        if (_unread.Count == 0 || !await _meta.WaitAsync(0)) return;
        try
        {
            int n = 0;
            while (_unread.Count > 0)
            {
                var next = _unread.OrderByDescending(x => x.Key.Time).Take(4).ToList(); foreach (var (i, _) in next) _unread.Remove(i);
                await Task.WhenAll(next.Where(x => _items.Contains(x.Key)).Select(async x => { await ReadMetaAsync(x.Key, x.Value); x.Key.Raise(); }));
                if (++n % 50 == 0) Remember();
            }
            Remember(); Changed?.Invoke();
        }
        finally { _meta.Release(); }
    }

    private async Task UploadAllAsync(SharedFolders shared)
    {
        IResultFolder? own = shared.Own;
        foreach (var i in Done.Where(i => i.Place == "" && i.File != null && File.Exists(i.File)).ToList())
        {
            // Vollständig drüben?
            if (i.Shared is { } there && there.Image.Size == new FileInfo(i.File!).Length || !_items.Contains(i)) continue;
            own ??= await shared.CreateOwn(); string name = Path.GetFileName(i.File!); FolderFile? side = null, poster = null;
            // Das Bild zuletzt: Ist es da, sind auch seine Angaben da
            if (File.Exists(i.File + ".json")) side = await own.WriteAsync(name + ".json", await File.ReadAllBytesAsync(i.File + ".json"), i.Shared?.Side);
            if (File.Exists(ResultStore.PosterOf(i.File!))) poster = await own.WriteAsync(ResultStore.PosterOf(name), await File.ReadAllBytesAsync(ResultStore.PosterOf(i.File!)), i.Shared?.Poster);
            var image = await own.WriteAsync(name, await File.ReadAllBytesAsync(i.File!), i.Shared?.Image);
            var f = new Found("", own, image, side, poster); i.Shared = f; i.Seen = true; i.Stamp = f.Stamp;
            if (!_items.Contains(i)) await DeleteSharedAsync(f);   // währenddessen gelöscht
            Remember();
        }
    }

    /// <summary>Am Tablet nur die zuletzt gebrauchten Dateien behalten. Gelöscht wird nur, was beim letzten Abgleich in voller Größe im gemeinsamen Ordner lag.</summary>
    private async Task TrimAsync(List<Found> found)
    {
        var all = found.Select(f => (File: PathOf(f.Place, f.Image.Name), f.Image.Size)).ToList(); long limit = CacheLimit; var rest = DateTime.UtcNow - CacheRest;
        await Task.Run(() =>
        {
            long sum = 0;
            foreach (var (file, size) in all.Select(x => (Info: new FileInfo(x.File), x.Size)).Where(x => x.Info.Exists).OrderByDescending(x => x.Info.LastWriteTimeUtc))
            {
                sum += file.Length + (new FileInfo(file.FullName + ".json") is { Exists: true } side ? side.Length : 0);
                if (sum > limit && file.Length == size && file.LastWriteTimeUtc < rest) DeleteFile(file.FullName);
            }
        });
    }

    /// <summary>Datei, Angaben und Standbild auf dieses Gerät holen, falls sie nur im gemeinsamen Ordner liegen. Danach gelten <see cref="ResultItem.File"/> und <see cref="ResultItem.Sent"/>.</summary>
    public async Task NeedAsync(ResultItem i)
    {
        if (i.File is not { } file || i.Shared is not { } f) return;
        if (!_fetch.TryGetValue(i.Key, out var running)) { running = FetchAsync(file, f); _fetch[i.Key] = running; }
        try { await running; } finally { _fetch.Remove(i.Key); }
    }

    private static Task FetchAsync(string file, Found f) => Task.Run(async () =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        async Task Get(FolderFile? from, string to) { if (from == null || File.Exists(to)) return; await File.WriteAllBytesAsync(to + ".neu", await f.Folder.ReadAsync(from)); File.Move(to + ".neu", to, true); }
        await Get(f.Side, file + ".json"); await Get(f.Poster, ResultStore.PosterOf(file)); await Get(f.Image, file);
        try { File.SetLastWriteTimeUtc(file, DateTime.UtcNow); } catch (Exception e) when (IsIo(e)) { }   // zuletzt gebraucht
    });

    // ================================================================= Einträge

    /// <param name="p">Auftrag; daraus kommt das Bildformat der Platzhalter.</param>
    public List<ResultItem> AddPlaceholders(int count, string caption, int at = 0, JsonObject? p = null)
    {
        double? aspect = double.TryParse(p?["width"]?.ToString(), out double w) && double.TryParse(p?["height"]?.ToString(), out double h) && w > 0 && h > 0 ? w / h : null;
        var list = Enumerable.Range(0, count).Select(_ => new ResultItem { Caption = caption, Aspect = aspect }).ToList();
        _items.InsertRange(Math.Min(at, _items.Count), list); Changed?.Invoke(); return list;
    }

    /// <summary>Seitenverhältnisse fertiger Bilder nachlesen, die noch keins haben. Falsch = es gab nichts zu tun.</summary>
    public static async Task<bool> MeasureAsync(IEnumerable<ResultItem> items)
    {
        // Liegt das Bild nur im gemeinsamen Ordner, kommt das Format mit dem Vorschaubild
        var open = items.Where(i => i is { Done: true, Aspect: null, File: not null, Shared: null }).ToList(); if (open.Count == 0) return false;
        var found = await Task.Run(() => open.Select(i => AspectOf(i.File!)).ToList());
        for (int n = 0; n < open.Count; n++) open[n].Aspect = found[n];
        return true;
    }

    /// <summary>Unlesbare Bilder gelten als 3:4.</summary>
    private static double AspectOf(string file) { try { return Images.AspectOf(ResultStore.IsVideo(file) ? ResultStore.PosterOf(file) : file) ?? 0.75; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0.75; } }

    public ResultItem AddAfter(ResultItem? last) { var i = new ResultItem(); _items.Insert(last == null ? 0 : _items.IndexOf(last) + 1, i); Changed?.Invoke(); return i; }

    public void Remove(IEnumerable<ResultItem> items) { bool any = false; foreach (var i in items.ToList()) any |= _items.Remove(i); if (any) { Remember(); Changed?.Invoke(); } }

    /// <summary>Fertiges Bild in einen Platzhalter übernehmen und mit allen Angaben speichern.</summary>
    public async Task FillAsync(ResultItem item, byte[] data, string serverPath, long seed, JsonObject sent, string caption, int index)
    {
        string stem = $"swarm_{DateTime.Now:yyyyMMdd_HHmmss}_{index}", ext = ResultStore.ExtensionOf(serverPath), file = Path.Combine(Folder, stem + ext);
        for (int n = 1; System.IO.File.Exists(file) || _writing.Contains(Path.GetFileName(file)); n++) file = Path.Combine(Folder, $"{stem}-{n}{ext}");
        // Ein Abgleich zur selben Zeit soll die halb geschriebene Datei nicht für ein fremdes Bild halten
        string name = Path.GetFileName(file); _writing.Add(name);
        try
        {
            var (aspect, stamp) = await Task.Run(() => { System.IO.File.WriteAllBytes(file, data); ResultStore.Save(file, caption, seed, sent, serverPath); if (ResultStore.IsVideo(file) && Poster(sent) is { } still) System.IO.File.WriteAllBytes(ResultStore.PosterOf(file), still); return (AspectOf(file), StampOf(file)); });
            item.File = file; item.Time = TimeOf(name, 0); item.Stamp = stamp; item.ServerPath = serverPath; item.Seed = seed; item.Caption = caption; item.Aspect = aspect; item.Done = true;
        }
        finally { _writing.Remove(name); }
        item.Release(); Remember(); item.Raise(); Finished?.Invoke(item);
    }

    private static string StampOf(string file) => new FileInfo(file + ".json") is { Exists: true } f ? $"{f.Length}-{new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds()}" : "";

    /// <summary>Standbild eines Videos für die Kachel: das gesendete Startbild.</summary>
    private static byte[]? Poster(JsonObject sent)
    {
        if (sent["initimage"]?.ToString() is not { } url || !url.StartsWith("data:")) return null;
        try { return Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]); } catch (FormatException) { return null; }
    }

    /// <summary>Stern merken (gesetzt wird er in SwarmUI).</summary>
    /// <param name="chosen">Hier angetippt. Beim bloßen Abgleich mit SwarmUI bleibt die Begleitdatei im gemeinsamen Ordner unberührt, sonst schrieben alle Geräte zugleich daran.</param>
    public async Task SetStarAsync(ResultItem i, bool on, bool chosen = true)
    {
        if (i.File is not { } f || i.Starred == on) return;
        if (i.Shared == null || chosen)
        {
            await NeedAsync(i); string stamp = await Task.Run(() => { ResultStore.Save(f, i.Caption, i.Seed, i.Sent, i.ServerPath, on); return StampOf(f); });
            if (i.Shared is { } s) { var side = await s.Folder.WriteAsync(Path.GetFileName(f) + ".json", await File.ReadAllBytesAsync(f + ".json"), s.Side); i.Shared = s with { Side = side }; stamp = i.Shared.Stamp; }
            i.Stamp = stamp;
        }
        i.Starred = on; i.Raise();
    }

    /// <summary>Aus der Liste nehmen und die Dateien löschen, auch im gemeinsamen Ordner; die Bilder auf dem SwarmUI-Server bleiben.</summary>
    public async Task DeleteAsync(IEnumerable<ResultItem> items)
    {
        var list = items.Where(i => i is { Done: true, File: not null }).ToList(); foreach (var i in list) _deleted.Add(i.Key); Remove(list);
        await Task.Run(() => { foreach (var i in list) if (i.Shared == null) DeleteFile(i.File!); });
        int failed = 0; Exception? why = null;
        foreach (var i in list.Where(i => i.Shared != null))
            try { await DeleteSharedAsync(i.Shared!); DeleteFile(i.File!); } catch (Exception e) when (IsIo(e)) { failed++; why = e; _deleted.Remove(i.Key); }   // der nächste Abgleich holt es zurück
        if (failed > 0) throw new IOException($"{(failed == 1 ? "1 Bild ließ" : failed + " Bilder ließen")} sich im gemeinsamen Ordner nicht löschen: {why!.Message}");
    }

    private static async Task DeleteSharedAsync(Found f) { foreach (var x in new[] { f.Image, f.Side, f.Poster }) if (x != null) await f.Folder.DeleteAsync(x); }

    private static void TryDelete(string file) { try { File.Delete(file); } catch (Exception e) when (IsIo(e)) { } }
    private static void DeleteFile(string file) { TryDelete(file); TryDelete(file + ".json"); TryDelete(ResultStore.PosterOf(file)); }

    /// <summary>Was beim Aufräumen wegfiele.</summary>
    public List<ResultItem> ToPrune(int keepDays, bool keepStarred, DateTime now) => Done.Where(i => !ResultPrune.Keep(ResultPrune.DateFromServerPath(i.ServerPath) ?? i.Time, i.Starred, keepDays, keepStarred, now)).ToList();

    /// <summary>Kleines Bild für die Kachel, einmal erzeugt und daneben abgelegt.</summary>
    public async Task<byte[]?> ThumbAsync(ResultItem i, string cache)
    {
        if (i.File is not { } file) return i.Preview;
        string from = i.IsVideo ? ResultStore.PosterOf(file) : file, small = Path.Combine(cache, (i.Place == "" ? "" : i.Place + "_") + Path.GetFileName(file) + ".jpg"); var shared = i.Shared;
        var (jpg, aspect) = await Task.Run(async () =>
        {
            try { if (System.IO.File.Exists(small)) return (System.IO.File.ReadAllBytes(small), 0.0); } catch (IOException) { }   // gerade in Arbeit: selbst erzeugen
            byte[] data;
            if (System.IO.File.Exists(from)) data = System.IO.File.ReadAllBytes(from);
            else if (shared != null && (i.IsVideo ? shared.Poster : shared.Image) is { } far)
            {
                // Nur für das kleine Bild lohnt kein Zwischenspeichern des großen; wenige zugleich, sie belegen je mehrere MB
                await _load.WaitAsync(); try { data = await shared.Folder.ReadAsync(far); } finally { _load.Release(); }
            }
            else return ((byte[]?)null, 0.0);
            var p = Images.Decode(data, 420, false); var jpg = Images.Encode(p.Data, p.Width, p.Height, false, 86);
            // Mehrere Kacheln können dasselbe Bild zugleich anfordern: erst fertig schreiben, dann umbenennen
            string part = $"{small}.{Guid.NewGuid():N}.neu";
            try { Directory.CreateDirectory(cache); System.IO.File.WriteAllBytes(part, jpg); System.IO.File.Move(part, small, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { try { System.IO.File.Delete(part); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } }
            return (jpg, (double)p.Width / p.Height);
        });
        if (i.Aspect == null && jpg != null && shared != null)
        {
            if (aspect == 0) try { var (w, h) = Images.SizeOf(jpg); aspect = (double)w / h; } catch (InvalidDataException) { return jpg; }
            i.Aspect = aspect; i.Raise();
        }
        return jpg;
    }
}
