using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>Verbindung zu SwarmUI mit den Listen, aus denen gewählt wird.</summary>
public sealed class SwarmLink(Func<SwarmSettings> settings) : IDisposable
{
    public enum State { Off, Connecting, Ready, Failed }

    private readonly SemaphoreSlim _one = new(1);
    /// <summary>Ausgabeordner nach Hoch, Quer und Quadrat trennen?</summary>
    public Func<bool>? SortByShape { get; init; }

    public SwarmClient? Client { get; private set; }
    public State Status { get; private set; }
    public string Text { get; private set; } = "Noch nicht verbunden.";
    public IReadOnlyList<SwarmModel> Models { get; private set; } = [];
    /// <summary>Videomodelle; sie stehen nicht unter den Bildmodellen.</summary>
    public IReadOnlyList<SwarmModel> Videos { get; private set; } = [];
    public IReadOnlyList<SwarmModel> Loras { get; private set; } = [];
    public IReadOnlyList<SwarmModel> ControlNets { get; private set; } = [];
    public IReadOnlyList<string> Vaes { get; private set; } = [];
    /// <summary>Dateien im Ordner der Text-Encoder.</summary>
    public IReadOnlyList<string> Encoders { get; private set; } = [];
    public IReadOnlyList<string> Yolos { get; private set; } = [];
    private Dictionary<string, List<string>> _values = new();
    /// <summary>Auswahlwerte eines Parameters (sampler, scheduler, refinerupscalemethod, refinermethod).</summary>
    public IReadOnlyList<string> Values(string id) => _values.GetValueOrDefault(id) ?? [];

    /// <summary>Zustand oder Listen haben sich geändert.</summary>
    public event Action? Changed;

    public static string Address(string url) { url = url.Trim().TrimEnd('/'); return url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? url : "http://" + url; }

    public SwarmModel? Model(string? id) => string.IsNullOrWhiteSpace(id) ? null : Models.FirstOrDefault(m => Same(m.Id, id) || Same(m.Name, id)) ?? Models.FirstOrDefault(m => Same(Path.GetFileNameWithoutExtension(m.Name), id));
    public SwarmModel? Lora(string id) => Loras.FirstOrDefault(l => Same(l.Id, id));
    public string FamilyOf(string? id) => Model(id)?.Family ?? "";
    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>ControlNets, die zum gewählten Modell passen.</summary>
    public IReadOnlyList<string> ControlNetsFor(string? model)
    {
        string family = FamilyOf(model);
        return ControlNets.Where(c => family == "" || c.Family == "" || c.Family == family).Select(c => c.Id).ToArray();
    }

    /// <param name="refresh">SwarmUI vorher seine Ordner neu einlesen lassen.</param>
    public async Task<bool> ConnectAsync(bool refresh = false)
    {
        await _one.WaitAsync();
        try
        {
            var s = settings(); var c = new SwarmClient(s.Url) { ModelBlocks = s.ModelBlocks, SortByShape = SortByShape };
            Status = State.Connecting; Text = "Verbinde …"; Changed?.Invoke();
            try
            {
                string version = await c.ConnectAsync();
                if (refresh) { Text = "SwarmUI liest seine Ordner neu ein …"; Changed?.Invoke(); await c.TriggerRefreshAsync(); }
                var all = await c.ListModelsAsync("Stable-Diffusion"); var models = all.Where(m => VideoModels.FamilyOf(m) == null).ToArray();
                var loras = await c.ListModelsAsync("LoRA"); var vaes = await c.ListModelsAsync("VAE"); var nets = await c.ListModelsAsync("ControlNet"); var encoders = await c.ListModelsAsync("Clip");
                var values = await c.ListParamValuesAsync(["sampler", "scheduler", "refinerupscalemethod", "refinermethod", "vae", "yolomodelinternal"]);
                // Der alte Client bleibt offen: Ein laufender Auftrag kann ihn noch brauchen
                Client = c; Models = models; Videos = VideoModels.VideoModelsOf(all); Loras = loras; ControlNets = nets; _values = values; Encoders = encoders.Select(e => e.Id).ToArray(); Vaes = SwarmClient.VaeChoices(values.GetValueOrDefault("vae"), vaes); Yolos = values.GetValueOrDefault("yolomodelinternal") ?? [];
                SwarmSettings.PersonYolo = SwarmSettings.FindPersonYolo(Yolos);
                if (s.ControlModel == "" && ControlNetsFor(s.Model).FirstOrDefault(n => n.Contains("3dpose", StringComparison.OrdinalIgnoreCase)) is { } pose) s.ControlModel = pose;
                Status = State.Ready; Text = $"Verbunden mit SwarmUI {version}: {Models.Count} Modelle, {Loras.Count} LoRAs.";
                return true;
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or OperationCanceledException or IOException or UriFormatException or System.Text.Json.JsonException or NotSupportedException)
            {
                if (!ReferenceEquals(c, Client)) c.Dispose();
                Status = State.Failed; Text = "Keine Verbindung: " + (ex is OperationCanceledException ? "SwarmUI antwortet nicht." : ex.Message);
                return false;
            }
        }
        finally { _one.Release(); Changed?.Invoke(); }
    }

    /// <summary>Verbunden, und zwar mit der eingestellten Adresse? Sonst jetzt verbinden.</summary>
    public async Task<SwarmClient> EnsureAsync()
    {
        if (Client is { } c && Status == State.Ready && Same(c.BaseUrl, Address(settings().Url))) return c;
        return await ConnectAsync() ? Client! : throw new InvalidOperationException(Text);
    }

    /// <summary>Anderes Modell: VAE und ControlNet der neuen Modellfamilie nehmen. Liefert einen Satz dazu, wenn die Familie wechselt.</summary>
    public string? UseModel(SwarmModel m)
    {
        var s = settings(); string old = FamilyOf(s.Model); s.Model = m.Id;
        if (!s.SwitchFamily(old, m.Family)) return null;
        var fit = ControlNetsFor(m.Id);
        // Ohne eigenes 3D-Pose-ControlNet (z. B. Illustrious): Tiefe aus der Szene
        if (s.ControlModel == "" && fit.Count > 0 && !fit.Any(n => n.Contains("3dpose", StringComparison.OrdinalIgnoreCase)))
        {
            s.ControlFromImage = true; s.ControlRegions = false; s.TemplateControlKind = 2; s.ControlModel = SwarmSettings.SuggestImageControlModel(2, fit) ?? fit[0];
        }
        return $"Modellfamilie {SwarmModel.FamilyLabel(m.Family)}: VAE „{(s.Vae == "" ? "Standard" : s.Vae)}“, {(s.TextEncoder == "" ? "" : $"Text-Encoder „{s.TextEncoder}“, ")}ControlNet „{(s.ControlModel == "" ? "keins" : s.ControlModel)}“" + (fit.Count == 0 ? ". Kein passendes ControlNet installiert." : ".");
    }

    public void Dispose() => Client?.Dispose();
}
