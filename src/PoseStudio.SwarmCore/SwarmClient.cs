using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PoseStudio.Swarm;

/// <summary>Modell oder LoRA aus SwarmUI (ListModels).</summary>
public sealed record SwarmModel(string Name, string Title, string? PreviewUrl, string? Trigger, string? Architecture, string? CompatClass = null, string? Description = null)
{
    /// <summary>Modellfamilie (z. B. „anima“, „stable-diffusion-xl-v1“ für SDXL/Illustrious): Modelle und ControlNets passen zusammen, wenn sie gleich ist.</summary>
    public string Family => !string.IsNullOrWhiteSpace(CompatClass) ? CompatClass! : (Architecture ?? "").Split('/')[0];
    /// <summary>Lesbarer Name der Familie für Hinweise.</summary>
    public static string FamilyLabel(string family) => family switch
    {
        "" => "unbekannt",
        "stable-diffusion-xl-v1" => "SDXL / Illustrious",
        "anima" => "Anima",
        _ => family,
    };
    /// <summary>Name ohne Endung, so wie SwarmUI ihn in Parametern erwartet.</summary>
    public string Id => Name.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase) ? Name[..^12] : Name;
    public string Folder => Name.Contains('/') ? Name[..Name.LastIndexOf('/')] : "";
    public string Short => string.IsNullOrWhiteSpace(Title) ? Path.GetFileNameWithoutExtension(Name) : Title;
}

/// <summary>Bild aus der SwarmUI-Historie mit seinen Generierungs-Parametern.</summary>
public sealed record SwarmHistoryImage(string Src, string Url, JsonObject? Params, string? OriginalPrompt)
{
    /// <summary>Kleines Vorschaubild von SwarmUI (JPG, ca. 35 KB statt mehrerer MB) – für Kacheln.</summary>
    public string PreviewUrl => Url.StartsWith("data:") ? Url : Url + (Url.Contains('?') ? "&" : "?") + "preview=true";
}

/// <summary>Fortschritt einer laufenden Generierung.</summary>
public sealed record SwarmProgress(double Overall, double Current, string? PreviewDataUrl, string? Status);

/// <summary>Fertiges Bild einer Generierung: Pfad auf dem Server und Metadaten (JSON).</summary>
public sealed record SwarmResult(string Path, string? Metadata);

/// <summary>Verbindung zu SwarmUI während einer Generierung verloren. <see cref="Started"/>: der Auftrag war schon beim Server
/// (die Bilder entstehen dort evtl. trotzdem und lassen sich aus der Historie nachholen); sonst kam er nie an.</summary>
public sealed class SwarmConnectionException(bool started, Exception inner)
    : Exception((started ? "Verbindung zu SwarmUI unterbrochen: " : "SwarmUI nicht erreichbar: ") + inner.Message, inner)
{
    public bool Started { get; } = started;
}

/// <summary>Schlanker Client für die HTTP/WebSocket-API von SwarmUI (POST /API/&lt;Route&gt; mit JSON, session_id im Body).</summary>
public sealed class SwarmClient : IDisposable
{
    private readonly HttpClient _http;
    private string? _session;
    public string BaseUrl { get; }
    public string UserId { get; private set; } = "local";
    public string? Version { get; private set; }

    /// <summary>Vollständige Listen aus <see cref="ListModelsAsync"/> je Typ, mit den umgebauten Anima-Kopien (für <see cref="AnimaBlocks.Adapt"/>).</summary>
    private readonly Dictionary<string, List<SwarmModel>> _allModels = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Blockzahl je Modell-Id, vom Benutzer festgelegt (<see cref="SwarmSettings.ModelBlocks"/>); fehlt = aus dem Dateinamen geschätzt.</summary>
    public IReadOnlyDictionary<string, int>? ModelBlocks { get; set; }
    /// <summary>Bilder im Ausgabeordner von SwarmUI nach Hoch, Quer und Quadrat trennen; wird bei jedem Auftrag gefragt.</summary>
    public Func<bool>? SortByShape { get; set; }

    public const string PathKey = "overrideoutpathformat";

    /// <summary>Unterordner zur Bildgröße. Bis 5 % Unterschied gilt als Quadrat.</summary>
    public static string ShapeOf(double w, double h) => Math.Abs(w / h - 1) <= 0.05 ? "Quadrat" : w > h ? "Quer" : "Hoch";

    /// <summary>Unterordner vor den Dateinamen setzen, der Rest des Formats bleibt.</summary>
    public static string WithFolder(string format, string folder) { int at = format.Replace('\\', '/').LastIndexOf('/') + 1; return format[..at] + folder + "/" + format[at..]; }

    /// <summary>Das Namensformat kommt jedes Mal frisch aus den Benutzereinstellungen von SwarmUI, Änderungen dort gelten also weiter. Ist es nicht lesbar, legt SwarmUI wie gewohnt ab.</summary>
    private async Task SetPathAsync(JsonObject body, CancellationToken ct)
    {
        body.Remove(PathKey);   // steht auch in den Angaben übernommener Bilder
        if (SortByShape?.Invoke() != true || !double.TryParse(body["width"]?.ToString(), CultureInfo.InvariantCulture, out var w) || !double.TryParse(body["height"]?.ToString(), CultureInfo.InvariantCulture, out var h) || w <= 0 || h <= 0) return;
        try
        {
            var r = await PostAsync("GetUserSettings", new JsonObject(), ct);
            if (((r["settings"] as JsonObject)?["outpathbuilder"]?["value"] as JsonObject)?["format"]?["value"]?.ToString() is { } format && format.Trim() != "") body[PathKey] = WithFolder(format.Trim(), ShapeOf(w, h));
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException or JsonException) { }
    }

    public SwarmClient(string baseUrl)
    {
        BaseUrl = baseUrl.TrimEnd('/');
        if (!BaseUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) BaseUrl = "http://" + BaseUrl;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    }

    public void Dispose() => _http.Dispose();

    private async Task<string> SessionAsync(CancellationToken ct)
    {
        if (_session != null) return _session;
        var r = await PostRawAsync("GetNewSession", new JsonObject(), ct);
        _session = r["session_id"]?.GetValue<string>() ?? throw new InvalidOperationException("SwarmUI hat keine Sitzung geliefert.");
        UserId = r["user_id"]?.GetValue<string>() ?? "local";
        Version = r["version"]?.GetValue<string>();
        return _session;
    }

    /// <summary>Im Hintergrund: Bilderlisten und eingebettete Bilder sind viele MB groß, ihr JSON hielte sonst die Oberfläche an.</summary>
    private Task<JsonObject> PostRawAsync(string route, JsonObject body, CancellationToken ct) => Task.Run(() => PostNowAsync(route, body, ct), ct);

    private async Task<JsonObject> PostNowAsync(string route, JsonObject body, CancellationToken ct)
    {
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{BaseUrl}/API/{route}", content, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"SwarmUI {route}: HTTP {(int)resp.StatusCode} {text}");
        return JsonNode.Parse(text) as JsonObject ?? new JsonObject();
    }

    /// <summary>API-Aufruf mit Sitzung; bei abgelaufener Sitzung einmal neu anmelden.</summary>
    private async Task<JsonObject> PostAsync(string route, JsonObject body, CancellationToken ct = default)
    {
        for (int attempt = 0; ; attempt++)
        {
            body["session_id"] = await SessionAsync(ct);
            var r = await PostRawAsync(route, (JsonObject)body.DeepClone(), ct);
            if (r["error_id"]?.GetValue<string>() == "invalid_session_id" && attempt == 0) { _session = null; continue; }
            if (r["error"] is JsonNode err) throw new InvalidOperationException("SwarmUI: " + err);
            return r;
        }
    }

    /// <summary>Verbindung prüfen; liefert die SwarmUI-Version.</summary>
    public async Task<string> ConnectAsync(CancellationToken ct = default)
    {
        _session = null;
        await SessionAsync(ct);
        return Version ?? "?";
    }

    /// <summary>Modelle ("Stable-Diffusion") oder LoRAs ("LoRA") mit Vorschaubild-Adresse und Trigger-Wörtern.</summary>
    /// <summary>SwarmUI die Modell-Ordner neu einlesen lassen (neue Modelle/LoRAs auf der Platte), danach neu auflisten.</summary>
    public async Task TriggerRefreshAsync(CancellationToken ct = default) => await PostAsync("TriggerRefresh", new JsonObject { ["strong"] = true }, ct);

    public async Task<List<SwarmModel>> ListModelsAsync(string subtype, CancellationToken ct = default)
    {
        var r = await PostAsync("ListModels", new JsonObject { ["path"] = "", ["depth"] = 8, ["subtype"] = subtype, ["dataImages"] = false }, ct);
        var list = new List<SwarmModel>();
        foreach (var f in r["files"] as JsonArray ?? new JsonArray())
        {
            if (f is not JsonObject o) continue;
            string name = o["name"]?.GetValue<string>() ?? "";
            string? prev = o["preview_image"]?.GetValue<string>();
            if (prev != null && prev.StartsWith("/")) prev = BaseUrl + prev;
            else if (prev != null && !prev.StartsWith("data:") && !Uri.IsWellFormedUriString(prev, UriKind.Absolute)) prev = BaseUrl + "/" + prev;   // z. B. imgs/model_placeholder.jpg
            list.Add(new SwarmModel(name, o["title"]?.GetValue<string>() ?? "", prev, o["trigger_phrase"]?.GetValue<string>(), o["architecture"]?.GetValue<string>(), o["compat_class"]?.GetValue<string>(),
                o["description"] is JsonValue dv && dv.TryGetValue<string>(out var desc) ? desc : null));
        }
        list = list.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        _allModels[subtype] = list;
        // umgebaute Anima-Kopien (<name>-2.9B/-3.8B) nicht zur Auswahl anbieten – Pose Studio nimmt sie beim Senden selbst
        return subtype is "LoRA" or "ControlNet" ? list.Where(m => !AnimaBlocks.IsCopy(m.Name)).ToList() : list;
    }

    /// <summary>Blockzahl des Modells (Anima 28/40/52): Einstellung, sonst ausgelesen (<see cref="DetectBlocksAsync"/>), sonst aus dem Namen geschätzt.</summary>
    public int BlocksOf(string? model) => AnimaBlocks.Of(FindModel(model), ModelBlocks, Detected);

    /// <summary>Beim Server ausgelesene Blockzahl; null = (noch) nicht bekannt.</summary>
    public int? Detected(SwarmModel m) => _detectedBlocks.TryGetValue(m.Name, out var b) ? b : null;
    /// <summary>Wurde die Blockzahl dieses Modells schon abgefragt (auch erfolglos)?</summary>
    public bool BlocksQueried(SwarmModel m) => _detectedBlocks.ContainsKey(m.Name);

    /// <summary>Modellfamilie eines Modells aus der zuletzt geladenen Liste („“ = unbekannt).</summary>
    public string FamilyOf(string? model) => FindModel(model)?.Family ?? "";
    private SwarmModel? FindModel(string? model) => AnimaBlocks.Find(_allModels.GetValueOrDefault("Stable-Diffusion") ?? new(), model);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int?> _detectedBlocks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Blockzahl eines Anima-Modells aus seinen Gewichtsnamen auslesen (SwarmUI GetModelHeaders, ~30 ms je Modell) und merken.
    /// Fehler (ältere SwarmUI, fehlendes Recht) ergeben null – dann gilt die Schätzung aus dem Namen.</summary>
    public async Task<int?> DetectBlocksAsync(string? model, CancellationToken ct = default)
    {
        if (FindModel(model) is not { } m || !AnimaBlocks.MayBeAnima(m)) return null;
        if (_detectedBlocks.TryGetValue(m.Name, out var known)) return known;
        for (int attempt = 0; ; attempt++)
            try
            {
                var keys = await KeysAsync(m.Name, "Stable-Diffusion", ct);
                int? blocks = AnimaBlocks.IsAnima(m) || AnimaBlocks.LooksLikeAnima(keys) ? AnimaBlocks.FromKeys(keys) : null;
                return _detectedBlocks[m.Name] = blocks;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (attempt > 0) return null;   // nicht merken: beim nächsten Bild wieder versuchen
                await Task.Delay(300, ct);
            }
    }

    private async Task<List<string>> KeysAsync(string name, string subtype, CancellationToken ct) =>
        (await PostAsync("GetModelHeaders", new JsonObject { ["model"] = name, ["subtype"] = subtype }, ct))["headers"] is JsonObject h ? h.Select(kv => kv.Key).ToList() : throw new InvalidOperationException("keine Angaben zur Datei");

    /// <summary>Auftrag vor dem Senden prüfen: Blockzahl aus der Modelldatei lesen, LoRAs und ControlNets auf die passenden Kopien umstellen (in place). Fehlt etwas
    /// in den Listen, werden sie einmal frisch geholt. Liefert Warnungen zu allem, was auf diesem Modell nicht richtig wirken kann.</summary>
    public async Task<List<string>> PrepareAsync(JsonObject p, CancellationToken ct = default)
    {
        var notes = new List<string>(); string? model = p["model"]?.ToString(); if (string.IsNullOrWhiteSpace(model)) return notes;
        var (loras, nets) = AnimaBlocks.Used(p); if (loras.Count + nets.Count == 0) return notes;
        async Task ReloadAsync(params string[] types) { foreach (var t in types) try { await ListModelsAsync(t, ct); } catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException or JsonException) { } }
        if (FindModel(model) is not { Family: not "" }) await ReloadAsync("Stable-Diffusion");
        if (FindModel(model) is not { } m) { notes.Add("SwarmUI nennt das gewählte Modell nicht in seiner Liste, die LoRA-Zuordnung ist deshalb ungeprüft."); return notes; }
        if (!AnimaBlocks.MayBeAnima(m)) return notes;
        int? read = await DetectBlocksAsync(model, ct); int blocks = BlocksOf(model);
        if (read == null && m.Family == "" && blocks == AnimaBlocks.Standard) return notes;   // kein Anima
        if (read == null) notes.Add($"Die Blockzahl des Modells ließ sich nicht lesen, angenommen sind {blocks}.");
        List<string> Adapt() => AnimaBlocks.Adapt(p, blocks, _allModels.GetValueOrDefault("LoRA") ?? new(), _allModels.GetValueOrDefault("ControlNet") ?? new());
        bool listed = _allModels.GetValueOrDefault("LoRA") is { Count: > 0 } || loras.Count == 0; listed &= _allModels.GetValueOrDefault("ControlNet") is { Count: > 0 } || nets.Count == 0;
        if (!listed || Adapt().Count > 0) { await ReloadAsync("LoRA", "ControlNet"); Adapt(); }

        // Kontrolle am fertigen Auftrag statt an der Absicht
        string suffix = AnimaBlocks.Suffix(blocks); (loras, nets) = AnimaBlocks.Used(p); var weak = new List<string>(); var foreign = new List<string>();
        foreach (var (names, type) in new[] { (loras, "LoRA"), (nets, "ControlNet") })
            foreach (var name in names.Where(n => suffix == "" || !n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
            {
                string file = name[(name.LastIndexOf('/') + 1)..]; int? own = await OwnBlocksAsync(name, type, ct);
                if (own > AnimaBlocks.Standard + 4) { if (Math.Abs(own.Value - blocks) > 4) foreign.Add($"{file} ({own} Blöcke)"); }   // für ein anderes tiefes Modell gemacht
                else if (own != null && suffix != "") weak.Add(file);
            }
        if (weak.Count > 0) notes.Add($"{string.Join(", ", weak)} {(weak.Count == 1 ? "wirkt" : "wirken")} auf diesem Modell kaum: Es hat {blocks} Blöcke, die Kopie „{suffix}“ fehlt (Convert-AnimaBlocks.ps1).");
        if (foreign.Count > 0) notes.Add($"{string.Join(", ", foreign)} {(foreign.Count == 1 ? "passt" : "passen")} nicht zu diesem Modell mit {blocks} Blöcken.");
        return notes;
    }

    /// <summary>Für wie viele Blöcke eine LoRA oder ein ControlNet gemacht ist (höchste Blocknummer in der Datei); null = keine Blöcke oder nicht lesbar.</summary>
    private async Task<int?> OwnBlocksAsync(string name, string type, CancellationToken ct)
    {
        if (_own.TryGetValue(type + "/" + name, out var known)) return known;
        try { return _own[type + "/" + name] = AnimaBlocks.FromKeys(await KeysAsync(name + ".safetensors", type, ct)); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException or JsonException) { return AnimaBlocks.Standard; }   // im Zweifel warnen
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int?> _own = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Blockzahl aller Anima-Modelle im Hintergrund auslesen (nach dem Verbinden).</summary>
    public async Task DetectAllBlocksAsync(CancellationToken ct = default)
    {
        foreach (var m in (_allModels.GetValueOrDefault("Stable-Diffusion") ?? new()).Where(AnimaBlocks.IsAnima).ToList())
            await DetectBlocksAsync(m.Name, ct);
    }

    /// <summary>Auswahl für das VAE-Feld: None (im Modell enthaltene VAE) und die VAE-Dateien; „Automatic“ fehlt, weil die API es ablehnt.</summary>
    public static List<string> VaeChoices(List<string>? paramValues, IEnumerable<SwarmModel> vaeFiles)
    {
        var list = new List<string> { "None" };
        foreach (var v in paramValues is { Count: > 0 } ? paramValues : vaeFiles.Select(f => f.Id))
            if (!list.Contains(v, StringComparer.OrdinalIgnoreCase) && !v.Equals("Automatic", StringComparison.OrdinalIgnoreCase)) list.Add(v);
        return list;
    }

    /// <summary>Auswahlwerte eines Parameters (z. B. sampler, scheduler, vae, refinerupscalemethod).</summary>
    public async Task<Dictionary<string, List<string>>> ListParamValuesAsync(IEnumerable<string> ids, CancellationToken ct = default)
    {
        var want = ids.ToHashSet();
        var r = await PostAsync("ListT2IParams", new JsonObject(), ct);
        var result = new Dictionary<string, List<string>>();
        foreach (var p in r["list"] as JsonArray ?? new JsonArray())
        {
            if (p is not JsonObject o) continue;
            string id = o["id"]?.GetValue<string>() ?? "";
            if (!want.Contains(id) || o["values"] is not JsonArray vals) continue;
            result[id] = vals.Select(v => v?.ToString() ?? "").ToList();
        }
        return result;
    }

    /// <summary>Neueste Bilder der Historie mit ihren Parametern (sui_image_params) und dem Original-Prompt (mit Wildcards).</summary>
    public async Task<List<SwarmHistoryImage>> ListHistoryAsync(int max, CancellationToken ct = default)
    {
        var r = await PostAsync("ListImages", new JsonObject { ["path"] = "", ["depth"] = 4, ["sortBy"] = "Date", ["sortReverse"] = false }, ct);
        return await Task.Run(() => ReadHistory(r, max), ct);
    }

    private List<SwarmHistoryImage> ReadHistory(JsonObject r, int max)
    {
        var list = new List<SwarmHistoryImage>();
        foreach (var f in r["files"] as JsonArray ?? new JsonArray())
        {
            if (f is not JsonObject o) continue;
            string src = o["src"]?.GetValue<string>() ?? "";
            if (!src.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !src.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                && !src.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) continue;
            JsonObject? prm = null; string? orig = null;
            try
            {
                if (o["metadata"]?.GetValue<string>() is { } meta && JsonNode.Parse(meta) is JsonObject m)
                {
                    prm = m["sui_image_params"] as JsonObject;
                    orig = m["sui_extra_data"]?["original_prompt"]?.GetValue<string>();
                }
            }
            catch { /* Metadaten sind laut Doku nicht garantiert JSON */ }
            list.Add(new SwarmHistoryImage(src, ImageUrl(src), prm?.DeepClone() as JsonObject, orig));
            if (list.Count >= max) break;
        }
        return list;
    }

    /// <summary>Adresse eines Bildes aus der Historie bzw. eines Generierungs-Ergebnisses.</summary>
    public string ImageUrl(string path)
    {
        if (path.StartsWith("data:") || path.StartsWith("http")) return path;
        path = path.TrimStart('/');
        if (!path.StartsWith("View/", StringComparison.OrdinalIgnoreCase)) path = $"View/{UserId}/{path}";
        return BaseUrl + "/" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
    }

    public async Task<byte[]> DownloadAsync(string urlOrPath, CancellationToken ct = default)
    {
        if (urlOrPath.StartsWith("data:"))
            return Convert.FromBase64String(urlOrPath[(urlOrPath.IndexOf(',') + 1)..]);
        return await _http.GetByteArrayAsync(urlOrPath.StartsWith("http") ? urlOrPath : ImageUrl(urlOrPath), ct);
    }

    // ------------------------------------------------------------------ Bild vergrößern

    private List<string>? _upscalers;

    /// <summary>Upscale-Modelle des Servers (Dateinamen wie in ComfyUI).</summary>
    public async Task<List<string>> ListUpscalersAsync(CancellationToken ct = default)
    {
        if (_upscalers != null) return _upscalers;
        var o = JsonNode.Parse(await _http.GetStringAsync(BaseUrl + "/ComfyBackendDirect/object_info/UpscaleModelLoader", ct));
        var spec = o?["UpscaleModelLoader"]?["input"]?["required"]?["model_name"] as JsonArray;
        // neuere ComfyUI: ["COMBO", {options: […]}], ältere: [[…]]
        var names = spec?.Count > 1 && spec[1]?["options"] is JsonArray a ? a : spec?.Count > 0 ? spec[0] as JsonArray : null;
        return _upscalers = (names ?? new()).Select(x => x?.ToString() ?? "").Where(x => x != "").ToList();
    }

    /// <summary>Upscale-Modell: das gewünschte, sonst eines für Anime, sonst das erste; null = keins installiert.</summary>
    public static string? PickUpscaler(IReadOnlyList<string> names, string? wanted) =>
        names.FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase))
        ?? names.FirstOrDefault(n => n.Contains("esrgan", StringComparison.OrdinalIgnoreCase) && n.Contains("anime", StringComparison.OrdinalIgnoreCase))
        ?? names.FirstOrDefault(n => n.Contains("anime", StringComparison.OrdinalIgnoreCase))
        ?? names.FirstOrDefault();

    /// <summary>Verlangt der Auftrag ein vergrößertes Init-Bild (<see cref="Inpaint.UpscaleKey"/>), das Bild vorher hochskalieren. Läuft direkt
    /// über ComfyUI: nur Pixel, ohne VAE und ohne Bildmodell – was nicht markiert ist, bleibt so, wie es ist.</summary>
    private async Task UpscaleInitAsync(JsonObject body, IProgress<SwarmProgress>? progress, CancellationToken ct)
    {
        bool wanted = body.ContainsKey(Inpaint.UpscaleKey);
        string? model = body[Inpaint.UpscaleModelKey]?.ToString();
        body.Remove(Inpaint.UpscaleKey); body.Remove(Inpaint.UpscaleModelKey);
        if (!wanted || body["initimage"]?.ToString() is not { } init) return;
        progress?.Report(new SwarmProgress(0, 0, null, "Vergrößere das Bild …"));
        int w = int.Parse(body["width"]!.ToString()), h = int.Parse(body["height"]!.ToString());
        try { body["initimage"] = "data:image/png;base64," + Convert.ToBase64String(await UpscaleAsync(init[(init.IndexOf(',') + 1)..], w, h, model, ct)); }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { throw new InvalidOperationException("Bild vergrößern fehlgeschlagen: " + ex.Message, ex); }
    }

    /// <summary>Bild (Base64) auf w×h vergrößern; liefert ein PNG.</summary>
    public async Task<byte[]> UpscaleAsync(string base64, int w, int h, string? wanted, CancellationToken ct = default)
    {
        static JsonObject Node(string type, JsonObject inputs) => new() { ["class_type"] = type, ["inputs"] = inputs };
        var wf = new JsonObject { ["1"] = Node("SwarmLoadImageB64", new() { ["image_base64"] = base64 }) };
        string src = "1";
        if (PickUpscaler(await ListUpscalersAsync(ct), wanted) is { } model)
        {
            wf["2"] = Node("UpscaleModelLoader", new() { ["model_name"] = model });
            wf["3"] = Node("ImageUpscaleWithModel", new() { ["upscale_model"] = new JsonArray("2", 0), ["image"] = new JsonArray("1", 0) });
            src = "3";
        }
        wf["4"] = Node("ImageScale", new() { ["image"] = new JsonArray(src, 0), ["upscale_method"] = "lanczos", ["width"] = w, ["height"] = h, ["crop"] = "disabled" });
        wf["5"] = Node("PreviewImage", new() { ["images"] = new JsonArray("4", 0) });   // nur temporär, landet nicht in der Historie
        const string direct = "/ComfyBackendDirect/";
        using var content = new StringContent(new JsonObject { ["prompt"] = wf, ["client_id"] = "posestudio-" + Guid.NewGuid().ToString("N") }.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(BaseUrl + direct + "prompt", content, ct);
        string text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)resp.StatusCode} {(text.Length > 300 ? text[..300] : text)}");
        string id = JsonNode.Parse(text)?["prompt_id"]?.ToString() ?? throw new InvalidOperationException("ComfyUI hat den Auftrag nicht angenommen.");
        // wartet auch hinter anderen Aufträgen in der ComfyUI-Warteschlange
        var until = DateTime.UtcNow.AddMinutes(15);
        while (DateTime.UtcNow < until)
        {
            try { await Task.Delay(400, ct); }
            catch (OperationCanceledException)
            {
                // abgebrochen: nicht in der ComfyUI-Warteschlange liegen lassen (läuft es schon, ist es in Sekunden fertig)
                try
                {
                    using var del = new StringContent(new JsonObject { ["delete"] = new JsonArray(id) }.ToJsonString(), Encoding.UTF8, "application/json");
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    using var _ = await _http.PostAsync(BaseUrl + direct + "queue", del, cts.Token);
                }
                catch { }
                throw;
            }
            var e = JsonNode.Parse(await _http.GetStringAsync(BaseUrl + direct + "history/" + id, ct))?[id];
            if (e == null) continue;
            if (e["status"]?["status_str"]?.ToString() == "error") throw new InvalidOperationException("ComfyUI meldet einen Fehler (Grafikspeicher voll?).");
            if ((e["outputs"]?["5"]?["images"] as JsonArray)?.FirstOrDefault() is not { } im) continue;
            string q(string k) => Uri.EscapeDataString(im[k]?.ToString() ?? "");
            return await _http.GetByteArrayAsync($"{BaseUrl}{direct}view?filename={q("filename")}&subfolder={q("subfolder")}&type={q("type")}", ct);
        }
        throw new TimeoutException("keine Antwort von ComfyUI.");
    }

    /// <summary>Bilder generieren (WebSocket mit Fortschritt). Vorher <see cref="PrepareAsync"/> aufrufen. Parameter wie in SwarmUI (prompt, model, initimage …).</summary>
    public async Task<List<SwarmResult>> GenerateAsync(JsonObject parameters, IProgress<SwarmProgress>? progress, CancellationToken ct)
    {
        var body = (JsonObject)parameters.DeepClone();
        return await Task.Run(() => SendAsync(body, progress, ct), CancellationToken.None);   // Senden und Empfangen im Hintergrund, beides viele MB
    }

    private async Task<List<SwarmResult>> SendAsync(JsonObject body, IProgress<SwarmProgress>? progress, CancellationToken ct)
    {
        await UpscaleInitAsync(body, progress, ct);
        await SetPathAsync(body, ct);
        body["session_id"] = await SessionAsync(ct);
        var wsUrl = new Uri((BaseUrl.StartsWith("https", StringComparison.OrdinalIgnoreCase) ? "wss" : "ws") + BaseUrl[BaseUrl.IndexOf(':')..] + "/API/GenerateText2ImageWS");
        using var ws = new ClientWebSocket();
        try
        {
            await ws.ConnectAsync(wsUrl, ct);
            await ws.SendAsync(Encoding.UTF8.GetBytes(body.ToJsonString()), WebSocketMessageType.Text, true, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new SwarmConnectionException(false, ex); }
        var results = new List<SwarmResult>();
        var buffer = new byte[1 << 16];
        using var msg = new MemoryStream();
        while (ws.State == WebSocketState.Open)
        {
            msg.SetLength(0);
            WebSocketReceiveResult rr;
            do
            {
                try { rr = await ws.ReceiveAsync(buffer, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { throw new SwarmConnectionException(true, ex); }
                if (rr.MessageType == WebSocketMessageType.Close) break;
                msg.Write(buffer, 0, rr.Count);
            } while (!rr.EndOfMessage);
            if (rr.MessageType == WebSocketMessageType.Close) break;
            if (JsonNode.Parse(Encoding.UTF8.GetString(msg.ToArray())) is not JsonObject o) continue;
            if (o["error"] is JsonNode err)
            {
                if (o["error_id"]?.GetValue<string>() == "invalid_session_id") _session = null;
                throw new InvalidOperationException("SwarmUI: " + err);
            }
            if (o["gen_progress"] is JsonObject gp)
                progress?.Report(new SwarmProgress(gp["overall_percent"]?.GetValue<double>() ?? 0, gp["current_percent"]?.GetValue<double>() ?? 0,
                    gp["preview"]?.GetValue<string>(), null));
            if (o["status"] is JsonObject st)
                progress?.Report(new SwarmProgress(0, 0, null, $"Warteschlange: {st["waiting_gens"]}, läuft: {st["live_gens"]}"));
            if (o["image"] is JsonNode img)
            {
                string? path = img is JsonObject io ? io["image"]?.GetValue<string>() : img.GetValue<string>();
                string? meta = img is JsonObject io2 ? io2["metadata"]?.ToString() : null;
                if (path != null) results.Add(new SwarmResult(path, meta));
            }
        }
        if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived)
            try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
        return results;
    }

    /// <summary>Pfad eines Ergebnisses relativ zum Ausgabeordner des Benutzers (z. B. „raw/2026-11-21/bild.png“).</summary>
    public string RelativePath(string resultPath)
    {
        string p = Uri.UnescapeDataString(resultPath.TrimStart('/'));
        int q = p.IndexOf('?'); if (q >= 0) p = p[..q];
        if (p.StartsWith("View/", StringComparison.OrdinalIgnoreCase)) p = p[5..];
        if (p.StartsWith(UserId + "/", StringComparison.OrdinalIgnoreCase)) p = p[(UserId.Length + 1)..];
        if (p.StartsWith("Starred/", StringComparison.OrdinalIgnoreCase)) p = p[8..];
        return p;
    }

    /// <summary>Stern in SwarmUI umschalten (SwarmUI kopiert das Bild nach „Starred/…“ bzw. entfernt die Kopie). Liefert den neuen Zustand.</summary>
    public async Task<bool> ToggleStarAsync(string resultPath, CancellationToken ct = default)
    {
        var r = await PostAsync("ToggleImageStarred", new JsonObject { ["path"] = RelativePath(resultPath) }, ct);
        return r["new_state"]?.GetValue<bool>() ?? false;
    }

    /// <summary>Alle Bilder mit Stern (relative Pfade wie <see cref="RelativePath"/>).</summary>
    public async Task<HashSet<string>> ListStarredAsync(CancellationToken ct = default)
    {
        var r = await PostAsync("ListImages", new JsonObject { ["path"] = "Starred", ["depth"] = 6, ["sortBy"] = "Date", ["sortReverse"] = false }, ct);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in r["files"] as JsonArray ?? new JsonArray())
            if (f is JsonObject o && o["src"]?.GetValue<string>() is { } src) set.Add(RelativePath(src));
        return set;
    }

    /// <summary>Tatsächlichen Seed eines Ergebnisses aus der Historie lesen (die direkte Rückmeldung enthält nur den angefragten).</summary>
    public async Task<long?> LookupSeedAsync(string resultPath, CancellationToken ct = default)
    {
        string p = Uri.UnescapeDataString(resultPath.TrimStart('/'));
        if (p.StartsWith("View/", StringComparison.OrdinalIgnoreCase)) p = p[5..];
        if (p.StartsWith(UserId + "/", StringComparison.OrdinalIgnoreCase)) p = p[(UserId.Length + 1)..];
        int slash = p.LastIndexOf('/');
        string folder = slash > 0 ? p[..slash] : "", file = p[(slash + 1)..];
        var r = await PostAsync("ListImages", new JsonObject { ["path"] = folder, ["depth"] = 1, ["sortBy"] = "Date", ["sortReverse"] = false }, ct);
        foreach (var f in r["files"] as JsonArray ?? new JsonArray())
        {
            if (f is not JsonObject o || o["src"]?.GetValue<string>() is not { } src || !src.EndsWith(file, StringComparison.Ordinal)) continue;
            try
            {
                if (o["metadata"]?.GetValue<string>() is { } meta && JsonNode.Parse(meta)?["sui_image_params"]?["seed"] is JsonNode s
                    && long.TryParse(s.ToString(), out var seed) && seed >= 0) return seed;
            }
            catch { }
        }
        return null;
    }

    /// <summary>Aktuelle Sitzungs-ID (für <see cref="SessionBusyAsync"/> nach einem Verbindungsabbruch).</summary>
    public string? SessionId => _session;

    /// <summary>Wie viele Generierungen einer Sitzung noch warten oder laufen. SwarmUI arbeitet Aufträge auch nach einem
    /// Verbindungsabbruch zu Ende. 0, wenn die Sitzung nicht mehr existiert; Ausnahme, wenn der Server nicht erreichbar ist.</summary>
    public async Task<int> SessionBusyAsync(string sessionId, CancellationToken ct = default)
    {
        // Ungültige Sitzung kommt als HTTP-Fehler mit error_id – daher Antwort unabhängig vom Statuscode lesen
        using var content = new StringContent(new JsonObject { ["session_id"] = sessionId }.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{BaseUrl}/API/GetCurrentStatus", content, ct);
        var r = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct)) as JsonObject ?? new JsonObject();
        if (r["error_id"]?.GetValue<string>() == "invalid_session_id") return 0;
        if (r["status"] is not JsonObject st) throw new InvalidOperationException("SwarmUI: kein Status");
        return (st["waiting_gens"]?.GetValue<int>() ?? 0) + (st["live_gens"]?.GetValue<int>() ?? 0);
    }

    /// <summary>Laufende Generierungen dieser Sitzung abbrechen.</summary>
    public async Task InterruptAsync()
    {
        try { await PostAsync("InterruptAll", new JsonObject { ["other_sessions"] = false }); } catch { }
    }
}
