using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace PoseStudio.Swarm;

/// <summary>Sprachmodell-Anbindung (global, gehört nicht zum Profil). Der API-Schlüssel steht bewusst nicht hier, siehe <see cref="LlmKeys"/>.</summary>
public sealed class LlmSettings
{
    public const string OpenAiUrl = "https://api.openai.com/v1";
    public const string DefaultOpenAiModel = "gpt-6-luna";

    /// <summary>false = OpenAI, true = eigener Server (Ollama, LM Studio, llama.cpp …).</summary>
    public bool Local { get; set; }
    public string OpenAiModel { get; set; } = DefaultOpenAiModel;
    public string LocalUrl { get; set; } = "http://localhost:11434";
    public string LocalModel { get; set; } = "";
    /// <summary>Zuletzt gewählte Aufgabe (<see cref="AssistMode"/>) und Anweisung.</summary>
    public AssistMode Mode { get; set; }
    public string Instruction { get; set; } = "";
    /// <summary>Bild → Prompt: was beschrieben wird und in welcher Form (zuletzt gewählt).</summary>
    public ImageParts Parts { get; set; } = ImageParts.Default;
    public AssistFormat Format { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string Model { get => Local ? LocalModel : OpenAiModel; set { if (Local) LocalModel = value; else OpenAiModel = value; } }

    /// <summary>Kennung, unter der der Schlüssel abgelegt ist (je Anbindung ein eigener).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string KeyName => Local ? "local" : "openai";
}

/// <summary>Ablage der API-Schlüssel; jedes Programm hängt seinen sicheren Speicher ein (Windows: DPAPI, Android: SecureStorage).</summary>
public static class LlmKeys
{
    public static Func<string, Task<string?>> Load { get; set; } = _ => Task.FromResult<string?>(null);
    /// <summary>Schlüssel speichern; null oder leer = löschen.</summary>
    public static Func<string, string?, Task> Save { get; set; } = (_, _) => Task.CompletedTask;
}

/// <summary>Fehler mit einer Meldung, die man so anzeigen kann.</summary>
public sealed class LlmException(string message) : Exception(message);

/// <summary>Schlanker Client für die OpenAI-Schnittstelle „chat/completions“, die auch Ollama, LM Studio und llama.cpp anbieten.</summary>
public sealed class LlmClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _local;
    public string BaseUrl { get; }

    public LlmClient(LlmSettings s, string? key)
    {
        _local = s.Local;
        BaseUrl = s.Local ? Normalize(s.LocalUrl) : LlmSettings.OpenAiUrl;
        if (BaseUrl == "") throw new LlmException("Adresse des lokalen Servers fehlt.");
        if (!s.Local && string.IsNullOrWhiteSpace(key)) throw new LlmException("API-Schlüssel von OpenAI fehlt (unter „Anbindung“ eintragen).");
        // lokale Modelle müssen evtl. erst geladen werden
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(s.Local ? 300 : 120) };
        if (!string.IsNullOrWhiteSpace(key)) _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
    }

    /// <summary>„192.168.188.2“ → „http://192.168.188.2:11434/v1“ (Ollama-Port, wenn keiner angegeben); ungültig = leer.</summary>
    public static string Normalize(string? url)
    {
        string u = (url ?? "").Trim().TrimEnd('/');
        if (u == "") return "";
        if (!u.Contains("://")) u = "http://" + u;
        if (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return "";
        bool noPort = uri.Scheme == "http" && uri.IsDefaultPort && !u[7..].Contains(':');
        string path = uri.AbsolutePath.TrimEnd('/');
        return $"{uri.Scheme}://{uri.Host}{(noPort ? ":11434" : uri.IsDefaultPort ? "" : ":" + uri.Port)}{(path == "" ? "/v1" : path)}";
    }

    // Modelle, die keinen Text schreiben oder nicht über chat/completions laufen
    private static readonly string[] NotChat = { "embed", "whisper", "tts", "dall-e", "image", "audio", "realtime", "moderation", "transcribe", "sora", "codex", "instruct", "babbage", "davinci", "search", "research", "live", "-pro" };

    /// <summary>Verfügbare Modelle (bei OpenAI nur die zum Schreiben, neueste zuerst).</summary>
    public async Task<List<string>> ModelsAsync(CancellationToken ct = default)
    {
        var r = await SendAsync(new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/models"), ct);
        var list = (r["data"] as JsonArray ?? new()).Select(x => (Id: x?["id"]?.ToString() ?? "", Created: long.TryParse(x?["created"]?.ToString(), out var c) ? c : 0)).Where(x => x.Id != "");
        return _local ? list.Select(x => x.Id).Order().ToList()
                      : list.Where(x => !NotChat.Any(n => x.Id.Contains(n, StringComparison.OrdinalIgnoreCase))).OrderByDescending(x => x.Created).Select(x => x.Id).ToList();
    }

    /// <summary>Eine Frage stellen (optional mit einem JPEG-Bild) und die Antwort als Text holen.</summary>
    public async Task<string> AskAsync(string model, string system, string user, byte[]? jpeg = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(model)) throw new LlmException("Kein Modell gewählt (unter „Anbindung“).");
        JsonNode content = jpeg == null ? JsonValue.Create(user)! : new JsonArray(
            new JsonObject { ["type"] = "text", ["text"] = user },
            new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) } });
        var body = new JsonObject
        {
            ["model"] = model.Trim(),
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = content }),
            ["stream"] = false,
        };
        try
        {
            var r = await SendAsync(new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/chat/completions") { Content = Json(body) }, ct);
            var choice = (r["choices"] as JsonArray)?.FirstOrDefault();
            if (choice?["message"]?["refusal"]?.ToString() is { Length: > 0 } no) throw new LlmException("Das Modell hat abgelehnt: " + no);
            if (choice?["finish_reason"]?.ToString() == "content_filter") throw new LlmException("Der Inhaltsfilter des Anbieters hat die Antwort gesperrt.");
            string text = choice?["message"]?["content"]?.ToString() ?? "";
            if (text.Trim() == "") throw new LlmException("Das Modell hat eine leere Antwort geschickt.");
            return text;
        }
        finally { if (_local) await UnloadAsync(model.Trim()); }
    }

    /// <summary>Ollama: Modell sofort entladen, damit SwarmUI den Grafikspeicher wieder hat. Andere Server kennen den Aufruf nicht – egal.</summary>
    private async Task UnloadAsync(string model)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            string root = BaseUrl.EndsWith("/v1") ? BaseUrl[..^3] : BaseUrl;
            using var _ = await _http.PostAsync(root + "/api/generate", Json(new JsonObject { ["model"] = model, ["keep_alive"] = 0 }), cts.Token);
        }
        catch { }
    }

    private static StringContent Json(JsonObject o) => new(o.ToJsonString(), Encoding.UTF8, "application/json");

    private async Task<JsonNode> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        string text; HttpStatusCode code; bool ok;
        try
        {
            using (req)
            using (var r = await _http.SendAsync(req, ct)) { text = await r.Content.ReadAsStringAsync(ct); code = r.StatusCode; ok = r.IsSuccessStatusCode; }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new LlmException("Zeitüberschreitung – das Modell hat nicht rechtzeitig geantwortet."); }
        catch (HttpRequestException ex) { throw new LlmException($"{(_local ? "Lokaler Server" : "OpenAI")} nicht erreichbar: {ex.Message}"); }
        JsonNode? n = null;
        try { n = JsonNode.Parse(text); } catch (System.Text.Json.JsonException) { }
        if (ok) return n is JsonObject ? n : throw new LlmException("Unerwartete Antwort – ist die Adresse richtig?");
        var err = (n as JsonObject)?["error"];
        string msg = (err as JsonObject)?["message"]?.ToString() ?? err?.ToString() ?? "";
        string type = (err as JsonObject)?["code"]?.ToString() ?? "";
        throw new LlmException(code switch
        {
            // Meldung des Servers hier weglassen: sie enthält Teile des Schlüssels
            HttpStatusCode.Unauthorized => "API-Schlüssel wird nicht angenommen.",
            HttpStatusCode.TooManyRequests when type == "insufficient_quota" => "Kein Guthaben für die OpenAI-API. Das ChatGPT-Abo zählt hier nicht, Guthaben gibt es unter platform.openai.com → Billing.",
            HttpStatusCode.TooManyRequests => "Zu viele Anfragen – kurz warten und noch einmal versuchen.",
            HttpStatusCode.NotFound => "Modell oder Adresse nicht gefunden. " + msg,
            _ => $"Fehler {(int)code}: {msg}",
        });
    }

    public void Dispose() => _http.Dispose();
}
