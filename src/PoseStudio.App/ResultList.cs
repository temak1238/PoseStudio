using System.Text.Json.Nodes;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Ein Bild (oder Video) der Ergebnisliste; vor der Fertigstellung ein Platzhalter der Warteschlange.</summary>
public sealed class ResultItem
{
    public string Caption { get; set; } = "";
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
    private JsonObject? _sent;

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

/// <summary>Ergebnisliste, neueste zuerst. Ablage wie in den heutigen Apps: je Bild eine Begleitdatei, die Reihenfolge in results.json.</summary>
public sealed class ResultList
{
    private readonly List<ResultItem> _items = new();

    /// <param name="folder">Ordner der Bilder.</param>
    public ResultList(string folder)
    {
        Folder = folder; Directory.CreateDirectory(folder);
        foreach (var r in ResultStore.LoadLight(folder)) _items.Add(new ResultItem { File = r.Path, Caption = r.Caption, Seed = r.Seed, ServerPath = r.ServerPath, Starred = r.Starred, Done = true });
    }

    public string Folder { get; }
    public IReadOnlyList<ResultItem> Items => _items;
    public IEnumerable<ResultItem> Done => _items.Where(i => i.Done);
    /// <summary>Einträge kamen dazu oder fielen weg.</summary>
    public event Action? Changed;
    /// <summary>Ein Bild ist fertig und gespeichert.</summary>
    public event Action<ResultItem>? Finished;

    /// <summary>Bilder im Ordner aufnehmen, die noch nicht in der Liste stehen; einsortiert nach dem Zeitstempel im Namen.</summary>
    public void Merge()
    {
        var known = _items.Where(i => i.File != null).Select(i => Path.GetFileName(i.File!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(Folder).Where(f => ResultPrune.IsResultImage(Path.GetFileName(f)) && !known.Contains(Path.GetFileName(f))).ToList())
        {
            var m = (Caption: (string?)null, Seed: -1L, Server: (string?)null, Starred: false); try { if (System.IO.File.Exists(f + ".json")) m = ResultStore.ReadMeta(System.IO.File.ReadAllBytes(f + ".json")); } catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { }
            var item = new ResultItem { File = f, Caption = m.Caption ?? Path.GetFileName(f), Seed = m.Seed, ServerPath = m.Server, Starred = m.Starred, Done = true };
            int at = _items.FindIndex(i => i.Done && string.CompareOrdinal(Path.GetFileName(i.File), Path.GetFileName(f)) < 0); _items.Insert(at < 0 ? _items.Count : at, item);
        }
        SaveOrder(); Changed?.Invoke();
    }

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
        var open = items.Where(i => i is { Done: true, Aspect: null, File: not null }).ToList(); if (open.Count == 0) return false;
        var found = await Task.Run(() => open.Select(i => AspectOf(i.File!)).ToList());
        for (int n = 0; n < open.Count; n++) open[n].Aspect = found[n];
        return true;
    }

    /// <summary>Unlesbare Bilder gelten als 3:4.</summary>
    private static double AspectOf(string file) { try { return Images.AspectOf(ResultStore.IsVideo(file) ? ResultStore.PosterOf(file) : file) ?? 0.75; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0.75; } }

    public ResultItem AddAfter(ResultItem? last) { var i = new ResultItem(); _items.Insert(last == null ? 0 : _items.IndexOf(last) + 1, i); Changed?.Invoke(); return i; }

    public void Remove(IEnumerable<ResultItem> items) { bool any = false; foreach (var i in items.ToList()) any |= _items.Remove(i); if (any) { SaveOrder(); Changed?.Invoke(); } }

    public void SaveOrder() => ResultStore.SaveIndex(Folder, Done.Where(i => i.File != null).Select(i => i.File!));

    /// <summary>Fertiges Bild in einen Platzhalter übernehmen und mit allen Angaben speichern.</summary>
    public async Task FillAsync(ResultItem item, byte[] data, string serverPath, long seed, JsonObject sent, string caption, int index)
    {
        string file = Path.Combine(Folder, $"swarm_{DateTime.Now:yyyyMMdd_HHmmss}_{index}{ResultStore.ExtensionOf(serverPath)}");
        for (int n = 1; System.IO.File.Exists(file); n++) file = Path.Combine(Folder, $"swarm_{DateTime.Now:yyyyMMdd_HHmmss}_{index}-{n}{ResultStore.ExtensionOf(serverPath)}");
        double aspect = await Task.Run(() => { System.IO.File.WriteAllBytes(file, data); ResultStore.Save(file, caption, seed, sent, serverPath); if (ResultStore.IsVideo(file) && Poster(sent) is { } still) System.IO.File.WriteAllBytes(ResultStore.PosterOf(file), still); return AspectOf(file); });
        item.File = file; item.ServerPath = serverPath; item.Seed = seed; item.Caption = caption; item.Aspect = aspect; item.Done = true;
        item.Release(); SaveOrder(); item.Raise(); Finished?.Invoke(item);
    }

    /// <summary>Standbild eines Videos für die Kachel: das gesendete Startbild.</summary>
    private static byte[]? Poster(JsonObject sent)
    {
        if (sent["initimage"]?.ToString() is not { } url || !url.StartsWith("data:")) return null;
        try { return Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]); } catch (FormatException) { return null; }
    }

    /// <summary>Stern merken (gesetzt wird er in SwarmUI).</summary>
    public static async Task SetStarAsync(ResultItem i, bool on) { if (i.File is not { } f || i.Starred == on) return; await Task.Run(() => ResultStore.Save(f, i.Caption, i.Seed, i.Sent, i.ServerPath, on)); i.Starred = on; i.Raise(); }

    /// <summary>Aus der Liste nehmen und die lokale Kopie löschen; die Bilder auf dem SwarmUI-Server bleiben.</summary>
    public void Delete(IEnumerable<ResultItem> items) { var list = items.Where(i => i.Done).ToList(); Remove(list); foreach (var i in list) if (i.File != null) DeleteFile(i.File); }

    private static void DeleteFile(string file)
    {
        foreach (var f in new[] { file, file + ".json", ResultStore.PosterOf(file) })
            try { System.IO.File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Was beim Aufräumen wegfiele: Einträge der Liste und Dateien, die nicht mehr in der Liste stehen.</summary>
    public (List<ResultItem> Items, List<string> Files) ToPrune(int keepDays, bool keepStarred, DateTime now)
    {
        var gone = Done.Where(i => !ResultPrune.Keep(ResultPrune.DateOf(i.File, i.ServerPath), i.Starred, keepDays, keepStarred, now)).ToList();
        return (gone, ResultPrune.FilesToPrune(Folder, keepDays, keepStarred, now, Done.Select(i => i.File!)));
    }

    public void Prune(int keepDays, bool keepStarred, DateTime now) { var (items, files) = ToPrune(keepDays, keepStarred, now); Delete(items); foreach (var f in files) DeleteFile(f); }

    /// <summary>Kleines Bild für die Kachel, einmal erzeugt und daneben abgelegt.</summary>
    public async Task<byte[]?> ThumbAsync(ResultItem i, string cache)
    {
        if (i.File is not { } file) return i.Preview;
        string from = i.IsVideo ? ResultStore.PosterOf(file) : file, small = Path.Combine(cache, Path.GetFileName(file) + ".jpg");
        return await Task.Run(() =>
        {
            try { if (System.IO.File.Exists(small)) return System.IO.File.ReadAllBytes(small); } catch (IOException) { }   // gerade in Arbeit: selbst erzeugen
            if (!System.IO.File.Exists(from)) return null;
            var p = Images.Decode(System.IO.File.ReadAllBytes(from), 420, false); var jpg = Images.Encode(p.Data, p.Width, p.Height, false, 86);
            // Mehrere Kacheln können dasselbe Bild zugleich anfordern: erst fertig schreiben, dann umbenennen
            string part = $"{small}.{Guid.NewGuid():N}.neu";
            try { Directory.CreateDirectory(cache); System.IO.File.WriteAllBytes(part, jpg); System.IO.File.Move(part, small, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { try { System.IO.File.Delete(part); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } }
            return jpg;
        });
    }
}
