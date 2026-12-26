using Avalonia.Controls;
using Avalonia.Layout;
using PoseStudio.Swarm;

namespace PoseStudio.App;

/// <summary>AnimaDex-Suche, Prompt verbessern, Bild → Prompt und die Anbindung des Sprachmodells.</summary>
internal sealed partial class GeneratePage
{
    /// <summary>Charakter oder Künstler suchen; figure = für den Prompt dieser Figur.</summary>
    private async Task FindAsync(bool artists, FigureRegions.FigurePrompt? figure = null)
    {
        await _host.ShowAsync("AnimaDex", new DexFinder(_hub, artists, (e, text) =>
        {
            if (e.IsArtist) S.Style = text;
            else if (figure != null) { figure.CharacterTrigger = e.PromptText(false); figure.Character = text; }
            else { S.CharacterTags = e.Tags.Select(AnimaDexClient.EscapeParens).ToList(); S.CharacterTrigger = e.PromptText(false); S.Character = text; }
            Set(() => { });
        }), true, ("Fertig", true));
        Later();
    }

    /// <summary>Prompt überarbeiten; mit Bild: aus dem Bild schreiben lassen.</summary>
    public async Task AssistAsync(byte[]? jpeg = null)
    {
        if (S.Llm is { Local: true, LocalModel: "" } || (!S.Llm.Local && string.IsNullOrEmpty(await LlmKeys.Load(S.Llm.KeyName)))) { await ShowModelSetupAsync(); if (S.Llm is { Local: true, LocalModel: "" } || (!S.Llm.Local && string.IsNullOrEmpty(await LlmKeys.Load(S.Llm.KeyName)))) return; }
        bool pose = _all.Source != GenSource.PromptOnly && (S.UseInitImage || S.UseControlNet);
        var p = new AssistPanel(_hub, new AssistRequest(jpeg == null ? AssistMode.Improve : AssistMode.Image, S.Prompt, "", _hub.Link.FamilyOf(S.Model), S.Character, S.Style, pose, S.MainTriggerTags(), jpeg), ShowModelSetupAsync);
        var answer = jpeg == null ? await _host.ShowAsync("Prompt verbessern", p, true, ("Abbrechen", null), ("Übernehmen", "neu")) : await _host.ShowAsync("Bild → Prompt", p, true, ("Abbrechen", null), ("Anhängen", "dazu"), ("Ersetzen", "neu"));
        if (answer is not string how || p.Text == "") return;
        _hub.Replace(() => S.Prompt = how == "dazu" ? PromptAssist.Append(S.Prompt, p.Text) : p.Text); _host.Say("Prompt übernommen. „Zurück“ am Prompt holt den alten wieder.");
    }

    private async Task DescribeAsync()
    {
        if (await _host.PickFileAsync("Bild wählen", Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll) is { } f) await AssistAsync(await Task.Run(() => AssistPanel.ToJpeg(f.Data)));
    }

    /// <summary>Anbieter, Adresse, Schlüssel und Modell für „Prompt verbessern“.</summary>
    public async Task ShowModelSetupAsync()
    {
        var s = S.Llm; var key = new TextBox { PasswordChar = '•', PlaceholderText = "API-Schlüssel", MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center }; Avalonia.Automation.AutomationProperties.SetName(key, "API-Schlüssel");
        var state = Kit.Text("", "dim"); var status = Kit.Text(""); var models = new List<string>(); Group g = null!;
        async Task SaveKeyAsync() { if (string.IsNullOrWhiteSpace(key.Text)) return; await LlmKeys.Save(s.KeyName, key.Text); key.Text = ""; await StateAsync(); }
        async Task StateAsync()
        {
            bool has = !string.IsNullOrEmpty(await LlmKeys.Load(s.KeyName));
            state.Text = (has ? "Ein Schlüssel ist auf diesem Gerät verschlüsselt gespeichert. " : s.Local ? "Ein Schlüssel ist meist nicht nötig. " : "Schlüssel gibt es unter platform.openai.com → API keys. Das Guthaben dafür ist unabhängig vom ChatGPT-Abo. ")
                + (s.Local ? "" : "Prompt, Charakter, Stil, Anweisung und gewählte Bilder gehen an OpenAI.");
        }
        async Task ModelsAsync()
        {
            await SaveKeyAsync(); status.Text = "Lade Modelle …";
            try { using var c = new LlmClient(s, await LlmKeys.Load(s.KeyName)); models = await c.ModelsAsync(); status.Text = $"Verbunden, {models.Count} Modelle."; if (s.Local && s.LocalModel == "" && models.Count > 0) s.LocalModel = models[0]; Set(() => { }); g.Bind.Refresh(); }
            catch (LlmException ex) { status.Text = ex.Message; }
        }
        g = new Group(() => new Binder(_host, null), g =>
        {
            g.Add(g.Bind.Chips("Anbieter", ["OpenAI", "Eigener Server"], 2, () => s.Local ? 1 : 0, i => _host.Run(async () => { await SaveKeyAsync(); Set(() => s.Local = i == 1); models = []; status.Text = ""; g.Bind.Refresh(); await StateAsync(); })),
                g.Bind.When(Kit.Labeled("Adresse (Ollama, LM Studio …)", g.Bind.Text("Adresse des Sprachmodells", () => s.LocalUrl, v => Set(() => s.LocalUrl = v.Trim()), 1, "z. B. 192.168.x.x")), () => s.Local),
                Kit.Labeled("Schlüssel", key), state, Kit.Button("Gespeicherten Schlüssel löschen", () => _host.Run(async () => { key.Text = ""; await LlmKeys.Save(s.KeyName, null); await StateAsync(); })),
                Kit.Labeled("Modell", g.Bind.Pick("Sprachmodell", () => models, () => s.Model, v => Set(() => s.Model = v), "Noch keins gewählt")), Kit.Button("Modelle laden", () => _host.Run(ModelsAsync)), status);
            g.Bind.Refresh();
        });
        g.Rebuild(); await StateAsync(); await _host.ShowAsync("Sprachmodell", g.Panel, false, ("Fertig", true)); await SaveKeyAsync();
    }
}
