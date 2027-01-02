using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using PoseStudio.App;

namespace PoseStudio.Tests;

/// <summary>Kleiner SwarmUI-Ersatz: Listen, Generierung über WebSocket, Historie, Sterne. Kann die Verbindung mitten in einem Auftrag kappen.</summary>
public sealed class FakeSwarm : IDisposable
{
    private readonly HttpListener _http = new();
    private readonly List<JsonObject> _history = new();
    private readonly HashSet<string> _stars = new();
    public static byte[] Png { get; } = Images.Encode(Enumerable.Repeat(new byte[] { 90, 140, 200, 255 }, 48 * 64).SelectMany(x => x).ToArray(), 48, 64, true);

    public FakeSwarm()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        Url = $"http://localhost:{port}"; _http.Prefixes.Add(Url + "/"); _http.Start(); _ = Task.Run(LoopAsync);
    }

    public string Url { get; }
    /// <summary>Empfangene Aufträge.</summary>
    public List<JsonObject> Jobs { get; } = new();
    /// <summary>So viele Bilder liefern, dann die Verbindung kappen (gerechnet wird trotzdem alles); -1 = nie.</summary>
    public int DropAfter { get; set; } = -1;
    /// <summary>Beim Abbruch gehen so viele Bilder ganz verloren.</summary>
    public int Lose { get; set; }
    /// <summary>Der nächste Auftrag bleibt stehen, bis abgebrochen wird.</summary>
    public bool Hang { get; set; }
    /// <summary>So oft wurde das Neu-Einlesen verlangt.</summary>
    public int Refreshes { get; private set; }
    /// <summary>Beim ersten Bild stehen bleiben und immer neue Vorschauen schicken.</summary>
    public bool KeepDrawing { get; set; }
    /// <summary>Tiefe Anima-Modelle (40 und 52 Blöcke) samt LoRAs anbieten; dazu Störungen, wie sie ein echter Server zeigt.</summary>
    public bool Deep { get; set; }
    public bool HideTypes { get; set; }
    public int FailHeaders { get; set; }
    /// <summary>So oft fehlen die umgebauten Kopien in den Listen.</summary>
    public int HideCopies { get; set; }

    private JsonArray DeepModels(string type)
    {
        string family = HideTypes ? "" : "anima"; bool copies = HideCopies <= 0; if (type == "ControlNet" && !copies) HideCopies--;
        IEnumerable<string> names = type switch { "Stable-Diffusion" => ["Anima/klein", "Anima/tief-40", "Anima/tief-52", "Anima/sdxl"], "LoRA" => ["Stil/a", "Stil/teil", "Stil/eigen40"], "ControlNet" => ["pose"], _ => [] };
        if (copies && type is "LoRA" or "ControlNet" && copies) names = names.Concat(type == "LoRA" ? ["Stil/a-2.9B", "Stil/a-3.8B"] : ["pose-2.9B", "pose-3.8B"]);
        return new JsonArray(names.Select(n => (JsonNode?)Model(n + ".safetensors", type == "LoRA" && n != "Stil/a" ? "" : family)).ToArray());
    }

    private JsonObject Headers(string name)
    {
        if (FailHeaders > 0) { FailHeaders--; return new() { ["error"] = "gerade nicht" }; }
        if (name.Contains("sdxl")) return new() { ["headers"] = new JsonObject { ["model.diffusion_model.input_blocks.1.0.weight"] = 1 } };
        int n = name.Contains("tief-40") || name.Contains("eigen40") ? 40 : name.Contains("tief-52") ? 52 : name.Contains("teil") ? 24 : 28;
        return new() { ["headers"] = new JsonObject(Enumerable.Range(0, n).Select(i => KeyValuePair.Create<string, JsonNode?>($"net.blocks.{i}.adaln_modulation_cross_attn.1.weight", 1))) };
    }

    public void Dispose() => _http.Close();

    private async Task LoopAsync() { while (true) { HttpListenerContext c; try { c = await _http.GetContextAsync(); } catch (Exception) { return; } _ = Task.Run(async () => { try { await HandleAsync(c); } catch (Exception) { try { c.Response.Abort(); } catch (Exception) { } } }); } }

    private static JsonObject Model(string name, string family, string? trigger = null) => new() { ["name"] = name, ["title"] = Path.GetFileNameWithoutExtension(name), ["preview_image"] = "/bild.png", ["trigger_phrase"] = trigger, ["architecture"] = family, ["compat_class"] = family };

    private async Task HandleAsync(HttpListenerContext c)
    {
        string path = c.Request.Url!.AbsolutePath;
        if (c.Request.IsWebSocketRequest) { await GenerateAsync((await c.AcceptWebSocketAsync(null)).WebSocket); return; }
        if (path.StartsWith("/v1/") || path.StartsWith("/api/")) { await SmallServicesAsync(c, path); return; }
        if (!path.StartsWith("/API/")) { c.Response.ContentType = "image/png"; await c.Response.OutputStream.WriteAsync(Png); c.Response.Close(); return; }
        using var r = new StreamReader(c.Request.InputStream); var q = JsonNode.Parse(await r.ReadToEndAsync())!.AsObject();
        const string sdxl = "stable-diffusion-xl-v1";
        JsonObject answer = path[5..] switch
        {
            "GetNewSession" => new() { ["session_id"] = "s1", ["user_id"] = "local", ["version"] = "Test 1" },
            "ListModels" when Deep => new() { ["files"] = DeepModels(q["subtype"]!.ToString()) },
            "GetUserSettings" when PathFormat == null => new() { ["error"] = "nicht erlaubt" },
            "GetUserSettings" => new() { ["settings"] = new JsonObject { ["outpathbuilder"] = new JsonObject { ["type"] = "group", ["value"] = new JsonObject { ["format"] = new JsonObject { ["type"] = "text", ["value"] = PathFormat } } } } },
            "GetModelHeaders" => Headers(q["model"]!.ToString()),
            "ListModels" => new() { ["files"] = q["subtype"]!.ToString() switch
            {
                "Stable-Diffusion" => new JsonArray(Model("Illustrious/wai.safetensors", sdxl), Model("Anima/base.safetensors", "anima"), Model("Video/h3-fl2v.safetensors", "minimax-h3")),
                "LoRA" => new JsonArray(Model("Stil/tusche.safetensors", sdxl, "ink style, monochrome"), Model("Figur/ritter.safetensors", sdxl), Model("Video/h3_fl2v_4step.safetensors", "minimax-h3/lora")),
                "ControlNet" => new JsonArray(Model("anima_3dpose.safetensors", "anima"), Model("noob-depth.safetensors", sdxl)),
                "Clip" => new JsonArray(Model("qwen_3_600m.safetensors", ""), Model("Qwen_HaDeS_T100.safetensors", "")), _ => new JsonArray(),
            } },
            "ListT2IParams" => new() { ["list"] = new JsonArray(P("sampler", "euler", "dpmpp_2m"), P("scheduler", "normal", "karras"), P("refinerupscalemethod", "pixel-lanczos"), P("refinermethod", "PostApply"), P("vae", "None"), P("yolomodelinternal", "face_yolov8m.pt")) },
            "ListImages" => new() { ["files"] = new JsonArray((q["path"]?.ToString() == "Starred" ? _history.Where(h => _stars.Contains(h["src"]!.ToString())) : Enumerable.Reverse(_history)).Select(h => (JsonNode?)h.DeepClone()).ToArray()) },
            "ToggleImageStarred" => new() { ["new_state"] = _stars.Remove(q["path"]!.ToString()) ? false : _stars.Add(q["path"]!.ToString()) },
            "GetCurrentStatus" => new() { ["status"] = new JsonObject { ["waiting_gens"] = 0, ["live_gens"] = 0 } },
            _ => new(),
        };
        if (path.EndsWith("TriggerRefresh")) Refreshes++;
        if (path.EndsWith("InterruptAll")) Hang = false;
        c.Response.ContentType = "application/json"; await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(answer.ToJsonString())); c.Response.Close();
    }

    /// <summary>Fragen an das nachgebaute Sprachmodell.</summary>
    public List<string> Questions { get; } = new();

    /// <summary>Namensformat in den Benutzereinstellungen; null = nicht lesbar.</summary>
    public string? PathFormat { get; set; } = "raw/[year]-[month]-[day]/[seed]-[model]";

    /// <summary>Diese AnimaDex-Seite scheitert einmal (0 = keine).</summary>
    public int FailDexPage { get; set; }
    public List<int> DexPages { get; } = new();

    /// <summary>6 Seiten mit je 20 Charakteren, der erste heißt Anna.</summary>
    private string DexPage(string query)
    {
        int page = int.Parse(System.Text.RegularExpressions.Regex.Match(query, @"page=(\d+)").Groups[1].Value); lock (DexPages) DexPages.Add(page);
        if (page == FailDexPage) { FailDexPage = 0; return "kaputt"; }
        var list = Enumerable.Range((page - 1) * 20, 20).Select(i => (JsonNode?)new JsonObject { ["slug"] = "c" + i, ["name"] = i == 0 ? "Anna" : "Figur " + i, ["trigger"] = i == 0 ? "anna" : "figur " + i, ["tags"] = new JsonArray(), ["count"] = 1, ["thumb_url"] = "/bild.png" });
        return new JsonObject { ["total"] = 120, ["page"] = page, ["pages"] = 6, ["results"] = new JsonArray(list.ToArray()) }.ToJsonString();
    }

    /// <summary>Sprachmodell (OpenAI-Schnittstelle) und AnimaDex.</summary>
    private async Task SmallServicesAsync(HttpListenerContext c, string path)
    {
        using var r = new StreamReader(c.Request.InputStream); string body = await r.ReadToEndAsync(); string query = Uri.UnescapeDataString(c.Request.Url!.Query);
        if (path.EndsWith("completions")) lock (Questions) Questions.Add(body);
        string answer = path switch
        {
            "/v1/models" => """{"data":[{"id":"testmodell"}]}""",
            "/v1/chat/completions" => new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = """{"tags":"1girl, red dress, night, quatschwort xyz","text":"","notes":"Nacht ergänzt."}""" } }) }.ToJsonString(),
            _ when path.EndsWith("/facets") => """{"total":2}""",
            _ when path.Contains("/facet/") => """{"values":[{"value":"white hair","label":"Weiß","count":5}]}""",
            _ when path.Contains("/artists/") => """{"total":1,"page":1,"pages":1,"results":[{"slug":"m","name":"Maler","trigger":"maler (stil)","count":9,"thumb_url":"/bild.png"}]}""",
            _ => query.Contains("q=frie") ? """{"total":1,"page":1,"pages":1,"results":[{"slug":"f","name":"Frieren","copyright_name":"Sousou no Frieren","trigger":"frieren, sousou no frieren","tags":["white hair","elf"],"count":7,"thumb_url":"/bild.png"}]}""" : DexPage(query),
        };
        c.Response.ContentType = "application/json"; await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(answer)); c.Response.Close();
    }

    private static JsonObject P(string id, params string[] values) => new() { ["id"] = id, ["values"] = new JsonArray(values.Select(v => (JsonNode?)v).ToArray()) };

    private async Task GenerateAsync(WebSocket ws)
    {
        var buffer = new byte[1 << 20]; using var m = new MemoryStream(); WebSocketReceiveResult r;
        do { r = await ws.ReceiveAsync(buffer, default); m.Write(buffer, 0, r.Count); } while (!r.EndOfMessage);
        var p = JsonNode.Parse(m.ToArray())!.AsObject(); lock (Jobs) Jobs.Add(p);
        Task Send(JsonObject o) => ws.SendAsync(Encoding.UTF8.GetBytes(o.ToJsonString()), WebSocketMessageType.Text, true, default);
        while (Hang) await Task.Delay(20);
        int n = int.Parse(p["images"]!.ToString()), drop = DropAfter; long seed = long.Parse(p["seed"]!.ToString()); bool cut = false;
        for (int i = 0; i < n; i++)
        {
            if (i == drop && !cut) { cut = true; DropAfter = -1; ws.Abort(); }
            if (cut && Lose > 0) { Lose--; continue; }
            string src = $"raw/2026-12-26/bild-{seed + i}-{Jobs.Count}" + (p.ContainsKey("videomodel") ? ".mp4" : ".png"); var used = new JsonObject { ["prompt"] = p["prompt"]!.ToString(), ["seed"] = seed + i, ["width"] = p["width"]!.ToString(), ["height"] = p["height"]!.ToString(), ["model"] = p["model"]?.ToString(), ["steps"] = 20 };
            if (p.ContainsKey("refinercontrolpercentage")) used["refinercontrolpercentage"] = 0.1;
            string meta = new JsonObject { ["sui_image_params"] = used }.ToJsonString(); lock (_history) _history.Add(new JsonObject { ["src"] = src, ["metadata"] = meta });
            if (cut) continue;
            await Send(new JsonObject { ["gen_progress"] = new JsonObject { ["overall_percent"] = (i + 0.5) / n, ["current_percent"] = 0.5, ["preview"] = "data:image/png;base64," + Convert.ToBase64String(Png) } });
            for (int k = 0; KeepDrawing; k++) { await Task.Delay(40); await Send(new JsonObject { ["gen_progress"] = new JsonObject { ["overall_percent"] = 0.5, ["current_percent"] = 0.5, ["preview"] = "data:image/png;base64," + Convert.ToBase64String(Png) } }); }
            await Send(new JsonObject { ["image"] = new JsonObject { ["image"] = "View/local/" + src, ["metadata"] = meta } });
        }
        if (!cut) await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", default);
    }
}
