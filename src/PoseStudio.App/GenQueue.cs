using System.Diagnostics;
using System.Text.Json.Nodes;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Warteschlange der Generierung. Aufträge laufen nacheinander und überstehen Verbindungsabbrüche und Neustarts: SwarmUI rechnet einen angenommenen
/// Auftrag auch ohne Verbindung zu Ende, die Bilder werden dann aus seiner Historie geholt (erkannt an Seed und Prompt). Alles im Oberflächen-Thread.</summary>
public sealed class GenQueue
{
    private sealed record Job(JsonObject P, int Count, string What, long Seed, List<ResultItem> Open, Action<IReadOnlyList<ResultItem>>? Done = null);
    /// <summary>Verbindung riss ab, als SwarmUI schon rechnete. Requeue: was am Ende fehlt, neu einreihen.</summary>
    private sealed record Lost(JsonObject P, int Count, string What, long Seed, DateTime Since, List<ResultItem> Open, HashSet<long> Found, bool Requeue, string? Session);

    private readonly ResultList _results;
    private readonly Func<Task<SwarmClient>> _connect;
    private readonly string? _file;
    private readonly List<Job> _waiting = new();
    private readonly List<Lost> _lost = new();
    private Job? _running;
    private SwarmClient? _client;
    private CancellationTokenSource? _cancel;
    private bool _recovering;

    /// <param name="connect">Liefert die Verbindung oder wirft, wenn SwarmUI nicht erreichbar ist.</param>
    /// <param name="file">Hier wird die Warteschlange gesichert; null = nicht sichern.</param>
    public GenQueue(ResultList results, Func<Task<SwarmClient>> connect, string? file) { _results = results; _connect = connect; _file = file; }

    public int Waiting => _waiting.Count;
    public bool Running => _running != null;
    /// <summary>Keine Verbindung: Die Aufträge warten, bis „Fortsetzen“ gedrückt wird oder die App wieder nach vorne kommt.</summary>
    public bool Paused { get; private set; }
    /// <summary>Bild, das gerade entsteht.</summary>
    public ResultItem? Current => _running?.Open.FirstOrDefault(i => !i.Done);
    public int Recovering => _lost.Sum(l => l.Open.Count(i => !i.Done));
    public double Progress { get; private set; }
    public string Status { get; private set; } = "";
    /// <summary>Wartezeiten beim Nachholen; in Tests kürzer.</summary>
    internal TimeSpan Poll { get; set; } = TimeSpan.FromSeconds(10);
    internal TimeSpan Settle { get; set; } = TimeSpan.FromSeconds(20);

    public event Action? Changed;
    /// <summary>Etwas am Auftrag wirkt vermutlich nicht wie gewünscht (z. B. fehlende LoRA-Kopie).</summary>
    public event Action<string>? Warned;

    private void Say(string text) { Status = text; Raise(); }
    private void Raise()
    {
        Changed?.Invoke();
        Device.KeepAlive?.Invoke(_running is { } r ? "Generiere: " + r.What + (Waiting > 0 ? $" · {Waiting} warten" : "") : Waiting > 0 && !Paused ? $"{Waiting} in der Warteschlange" : Recovering > 0 ? $"Hole {Recovering} Bilder vom Server nach" : null);
    }

    private string Behind => Waiting > 0 ? $" · {Waiting} in der Warteschlange" : "";

    /// <summary>Auftrag einreihen; er startet sofort, wenn nichts anderes läuft.</summary>
    public void Add(JsonObject p, int count, string what, Action<IReadOnlyList<ResultItem>>? done = null)
    {
        // Zufallsseed selbst würfeln: Nachbessern und Nachholen brauchen den Seed jedes Bildes
        if (!long.TryParse(p["seed"]?.ToString(), out long seed) || seed < 0) p["seed"] = seed = Random.Shared.Next(1, int.MaxValue);
        _waiting.Add(new Job(p, count, what, seed, _results.AddPlaceholders(count, "Wartet: " + what, 0, p), done));
        if (Running) Say($"Eingereiht: {what}");
        Resume();
    }

    /// <summary>Weiterarbeiten, auch nach einer Pause.</summary>
    public void Resume()
    {
        Paused = false; Save(); Raise();
        if (_running == null && _waiting.Count > 0) _ = PumpAsync();
        if (_lost.Count > 0) _ = RecoverAsync();
    }

    public void ClearWaiting()
    {
        var gone = _waiting.SelectMany(j => j.Open).ToList(); _waiting.Clear(); Paused = false; Save();
        _results.Remove(gone); Say("Warteschlange geleert." + (Running ? " Der laufende Auftrag läuft weiter." : ""));
    }

    /// <summary>Laufenden Auftrag abbrechen, wartende bleiben.</summary>
    public async Task CancelAsync() { _cancel?.Cancel(); if (_client is { } c) await c.InterruptAsync(); }

    private async Task PumpAsync()
    {
        while (!Paused && _running == null && _waiting.Count > 0)
        {
            var job = _waiting[0]; _waiting.RemoveAt(0); _running = job;
            try { await ExecuteAsync(job); }
            finally { _running = null; Progress = 0; Save(); Raise(); }
        }
    }

    private static string Titled(string what, long seed) => what.Contains("Seed") ? what : $"{what} · Seed {seed}";

    private async Task ExecuteAsync(Job job)
    {
        var (p, _, what, seed, open, _) = job;
        // Schon vor dem Verbinden, sonst verpufft ein Abbrechen in dieser Zeit
        SwarmClient client; var cancel = _cancel = new CancellationTokenSource();
        Say("Verbinde mit SwarmUI …");
        try { client = _client = await _connect(); }
        catch (Exception ex) when (!cancel.IsCancellationRequested) { Hold(job, ex.Message); return; }
        catch (Exception) { Drop(open); Say("Abgebrochen." + Behind); return; }
        if (cancel.IsCancellationRequested) { Drop(open); Say("Abgebrochen." + Behind); return; }
        Save();
        var clock = Stopwatch.StartNew();
        foreach (var i in open) { i.Caption = "Warte auf SwarmUI …"; i.Raise(); }
        List<string> notes; try { notes = await client.PrepareAsync(p, cancel.Token); } catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException or OperationCanceledException) { notes = cancel.IsCancellationRequested ? [] : ["Die LoRA-Zuordnung ließ sich nicht prüfen."]; }
        if (notes.Count > 0) Warned?.Invoke(string.Join(" ", notes));
        string note = notes.Count > 0 ? " Hinweis: " + string.Join(" ", notes) : "";
        Say("Generiere: " + what + note + Behind);
        var progress = new Progress<SwarmProgress>(r =>
        {
            if (!ReferenceEquals(_running, job)) return;   // Meldung kam nach dem Ende an
            if (r.Status != null) { Say(r.Status + Behind); return; }
            Progress = r.Overall;
            if (open.FirstOrDefault(i => !i.Done) is { } first)
            {
                if (r.PreviewDataUrl is { } url && url.IndexOf(',') is > 0 and var comma) try { first.Preview = Convert.FromBase64String(url[(comma + 1)..]); } catch (FormatException) { }
                first.Progress = r.Current; first.Caption = $"Läuft, {r.Overall:P0}"; first.Raise();
            }
            Raise();
        });
        try
        {
            var made = await client.GenerateAsync(p, progress, cancel.Token);
            for (int i = 0; i < made.Count; i++)
            {
                if (i >= open.Count) open.Add(_results.AddAfter(open.LastOrDefault()));
                var data = await client.DownloadAsync(made[i].Path, cancel.Token);
                long? known = ResultStore.SeedFrom(made[i].Metadata); if (known is null or < 0) known = await client.LookupSeedAsync(made[i].Path);
                long s = known is >= 0 ? known.Value : seed + i;
                await _results.FillAsync(open[i], data, made[i].Path, s, p, Titled(what, s), i);
            }
            Drop(open);
            Say((made.Count == 0 ? "SwarmUI hat kein Bild geliefert." : $"Fertig: {made.Count} {(made.Count == 1 ? "Bild" : "Bilder")} in {clock.Elapsed.TotalSeconds:0} s.") + note + Behind);
            job.Done?.Invoke(open.Where(i => i.Done).ToList());
        }
        catch (Exception) when (cancel.IsCancellationRequested) { Drop(open); Say("Abgebrochen." + Behind); }
        catch (SwarmConnectionException ex) when (!ex.Started) { Hold(job, ex.Message); }
        catch (Exception ex) when (ex is SwarmConnectionException or HttpRequestException or IOException or System.Net.WebSockets.WebSocketException or OperationCanceledException)
        {
            var left = open.Where(i => !i.Done).ToList();
            foreach (var i in left) { i.Caption = "Verbindung unterbrochen, Bild wird nachgeholt …"; i.Preview = null; i.Raise(); }
            if (left.Count > 0) _lost.Add(new Lost(p, job.Count, what, seed, DateTime.UtcNow, left, open.Where(i => i.Done).Select(i => i.Seed).ToHashSet(), true, client.SessionId));
            Say("Verbindung unterbrochen. SwarmUI rechnet weiter, die Bilder werden nachgeholt." + Behind);
            _ = RecoverAsync();
        }
        catch (Exception ex) { Drop(open); Say("Fehler: " + ex.Message + Behind); }
    }

    private void Drop(IEnumerable<ResultItem> open) => _results.Remove(open.Where(i => !i.Done));

    /// <summary>SwarmUI nicht erreichbar: Auftrag wieder nach vorne und anhalten.</summary>
    private void Hold(Job job, string why)
    {
        foreach (var i in job.Open) { i.Caption = "Angehalten: " + job.What; i.Preview = null; i.Raise(); }
        _waiting.Insert(0, job); Paused = true;
        Say(why.TrimEnd('.') + ". Die Warteschlange ist angehalten.");
    }

    // ================================================================= Nachholen

    private async Task RecoverAsync()
    {
        if (_recovering) return;
        _recovering = true;
        try
        {
            while (_lost.Count > 0)
            {
                SwarmClient? c = null; List<SwarmHistoryImage>? history = null;
                try { c = await _connect(); history = await c.ListHistoryAsync(150); } catch (Exception) { }   // nicht erreichbar: später noch einmal
                if (c != null && history != null)
                {
                    foreach (var l in _lost.ToList()) await TryAsync(c, l, history);
                    foreach (var l in _lost.Where(l => DateTime.UtcNow - l.Since > Settle).ToList())
                    {
                        try
                        {
                            if (l.Session != null && await c.SessionBusyAsync(l.Session) > 0) continue;
                            await TryAsync(c, l, await c.ListHistoryAsync(150));   // letzter Blick, nachdem SwarmUI fertig ist
                        }
                        catch (Exception) { continue; }
                        if (_lost.Remove(l)) GiveUp(l);
                    }
                    Save(); Raise();
                }
                if (_lost.Count > 0) await Task.Delay(Poll);
            }
        }
        finally { _recovering = false; Save(); Raise(); }
    }

    private void GiveUp(Lost l)
    {
        var open = l.Open.Where(i => !i.Done).ToList(); var missing = Enumerable.Range(0, l.Count).Select(i => l.Seed + i).Where(s => !l.Found.Contains(s)).ToList();
        int n = Math.Min(open.Count, missing.Count);
        if (!l.Requeue || n == 0) { _results.Remove(open); if (open.Count > 0) Say($"{open.Count} Bilder von „{l.What}“ gingen beim Verbindungsabbruch verloren."); return; }
        _results.Remove(open.Skip(n));
        // Gleiche Seeds noch einmal; Lücken in der Reihe werden eigene Aufträge
        int at = 0;
        for (int i = 0; i < n;)
        {
            int k = 1; while (i + k < n && missing[i + k] == missing[i] + k) k++;
            var p = l.P.DeepClone().AsObject(); p["images"] = k; p["seed"] = missing[i]; var part = open.GetRange(i, k);
            foreach (var x in part) { x.Caption = "Wartet (neu): " + l.What; x.Raise(); }
            _waiting.Insert(at++, new Job(p, k, l.What, missing[i], part)); i += k;
        }
        Say($"{n} Bilder von „{l.What}“ fehlten nach dem Verbindungsabbruch und sind neu eingereiht.");
        if (!Paused && _running == null) _ = PumpAsync();
    }

    private async Task TryAsync(SwarmClient c, Lost l, List<SwarmHistoryImage> history)
    {
        static string Norm(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string want = Norm(l.P["prompt"]?.ToString()); var have = _results.Items.Where(i => i.ServerPath != null).Select(i => c.RelativePath(i.ServerPath!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Same(JsonObject b, string key) => l.P[key] is not { } x || b[key] is not { } y || x.ToString() == y.ToString();
        foreach (var h in history)
        {
            if (l.Open.FirstOrDefault(i => !i.Done) is not { } item) break;
            if (h.Params is not { } q || !long.TryParse(q["seed"]?.ToString(), out long seed) || seed < l.Seed || seed >= l.Seed + l.Count || l.Found.Contains(seed)) continue;
            if (Norm(q["prompt"]?.ToString()) != want && Norm(h.OriginalPrompt) != want || !Same(q, "width") || !Same(q, "height")) continue;
            if (l.P.ContainsKey("refinercontrolpercentage") != q.ContainsKey("refinercontrolpercentage") || !have.Add(c.RelativePath(h.Src))) continue;
            byte[] data; try { data = await c.DownloadAsync(h.Src); } catch (Exception) { return; }
            l.Found.Add(seed); await _results.FillAsync(item, data, h.Src, seed, l.P, Titled(l.What, seed), (int)(seed - l.Seed));
            Say($"Bild von „{l.What}“ nachgeholt.");
        }
        if (l.Open.All(i => i.Done)) _lost.Remove(l);
    }

    // ================================================================= Sichern

    private void Save()
    {
        if (_file == null) return;
        // DeepClone teilt sich die eingebetteten Bilder mit dem Auftrag; teuer (viele MB) ist erst das Schreiben, das läuft im Hintergrund
        static JsonObject J(JsonObject p, int count, string what, long seed) => new() { ["p"] = p.DeepClone(), ["count"] = count, ["what"] = what, ["seed"] = seed };
        var lost = new List<JsonObject>();
        void Add(JsonObject o, IEnumerable<ResultItem> open, DateTime since, string? session) { o["open"] = open.Count(i => !i.Done); o["since"] = since; o["session"] = session; lost.Add(o); }
        foreach (var l in _lost) Add(J(l.P, l.Count, l.What, l.Seed), l.Open, l.Since, l.Session);
        // Beendet jemand die App jetzt, kommen die Bilder des laufenden Auftrags beim nächsten Start aus der Historie
        if (_running is { } r) Add(J(r.P, r.Count, r.What, r.Seed), r.Open, DateTime.UtcNow, _client?.SessionId);
        var waiting = _waiting.Select(j => J(j.P, j.Count, j.What, j.Seed)).ToList();
        lock (_gate)
        {
            _next = (waiting, lost);   // ein älterer, noch nicht geschriebener Stand ist überholt
            if (_busy) return;
            _busy = true; Saved = Task.Run(WriteLoop);
        }
    }

    private readonly object _gate = new();
    private (List<JsonObject> Waiting, List<JsonObject> Lost)? _next;
    private bool _busy;
    /// <summary>Endet, wenn der letzte Stand auf dem Speicher ist.</summary>
    public Task Saved { get; private set; } = Task.CompletedTask;

    private void WriteLoop()
    {
        while (true)
        {
            (List<JsonObject> Waiting, List<JsonObject> Lost) now;
            lock (_gate) { if (_next is not { } n) { _busy = false; return; } now = n; _next = null; }
            try { Write(_file!, now.Waiting, now.Lost); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Write(string file, List<JsonObject> waiting, List<JsonObject> lost)
    {
        if (lost.Count + waiting.Count == 0) { File.Delete(file); return; }
        using (var to = File.Create(file + ".neu"))
        using (var w = new System.Text.Json.Utf8JsonWriter(to, new System.Text.Json.JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            // Je Auftrag wegschreiben, sonst lägen alle eingebetteten Bilder noch einmal im Speicher
            foreach (var (name, list) in new[] { ("waiting", waiting), ("lost", lost) }) { w.WriteStartArray(name); foreach (var o in list) { o.WriteTo(w); w.Flush(); } w.WriteEndArray(); }
            w.WriteEndObject();
        }
        File.Move(file + ".neu", file, true);
    }

    /// <summary>Beim letzten Mal offene Aufträge; null = keine.</summary>
    public static JsonObject? Pending(string? file)
    {
        try { return file != null && File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject : null; }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { return null; }
    }

    public static int CountOf(JsonObject pending) => ((pending["waiting"] as JsonArray)?.Count ?? 0) + ((pending["lost"] as JsonArray)?.Count ?? 0);

    /// <summary>Offene Aufträge wieder aufnehmen. Fertige Bilder werden immer geholt; neu gerechnet wird nur mit <paramref name="resume"/>.</summary>
    public void Restore(JsonObject pending, bool resume)
    {
        foreach (var l in (pending["lost"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (l["p"] is not JsonObject p || (int?)l["open"] is not > 0 and var _) continue;
            int open = (int)l["open"]!, count = (int?)l["count"] ?? open; long seed = (long?)l["seed"] ?? 0;
            _lost.Add(new Lost(p.DeepClone().AsObject(), count, l["what"]?.ToString() ?? "", seed, (DateTime?)l["since"] ?? DateTime.UtcNow, _results.AddPlaceholders(open, "Unterbrochen, Bild wird nachgeholt …", 0, p), Enumerable.Range(0, Math.Max(0, count - open)).Select(i => seed + i).ToHashSet(), resume, l["session"]?.ToString()));
        }
        if (resume)
            foreach (var w in (pending["waiting"] as JsonArray ?? []).OfType<JsonObject>())
                if (w["p"] is JsonObject p) { int count = (int?)w["count"] ?? 1; string what = w["what"]?.ToString() ?? ""; _waiting.Add(new Job(p.DeepClone().AsObject(), count, what, (long?)w["seed"] ?? 0, _results.AddPlaceholders(count, "Wartet: " + what, _results.Items.Count(i => !i.Done), p))); }
        Resume();
    }
}
