using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>„✨ Verbessern …“: Prompt mit einem Sprachmodell überarbeiten (wie das Fenster in Pose Studio). Alt und Neu untereinander bzw.
/// nebeneinander; übernommen wird erst mit „Übernehmen“.</summary>
public sealed class PromptAssistPage : ContentPage
{
    private readonly TaskCompletionSource<string?> _done = new();
    private readonly LlmSettings _s;
    private readonly AssistRequest _request;
    private CancellationTokenSource? _cts;
    private AssistResult? _result;
    private bool _filling;
    private static string? s_previous;   // vor der letzten Übernahme

    private readonly Picker _mode = new() { ItemsSource = PromptAssist.Modes, TextColor = Colors.White };
    private readonly Entry _instruction = new() { Placeholder = "Anweisung (optional, auch deutsch)", TextColor = Colors.White, PlaceholderColor = Ui.Muted };
    private readonly Editor _new = new() { Placeholder = "Hier erscheint der Vorschlag", FontSize = 15, BackgroundColor = Ui.Panel, TextColor = Colors.White, PlaceholderColor = Ui.Muted };
    private readonly Label _changes = new() { TextColor = Ui.Muted, FontSize = 13, IsVisible = false };
    private readonly Label _status = new() { TextColor = Ui.TextSoft, FontSize = 13, VerticalOptions = LayoutOptions.Center };
    private readonly Button _run, _take, _drop;

    private readonly Picker _provider = new() { ItemsSource = new[] { "OpenAI (API)", "Eigener Server (Ollama, LM Studio …)" }, TextColor = Colors.White };
    private readonly Entry _url = new() { Placeholder = "Adresse, z. B. 192.168.188.2", TextColor = Colors.White, PlaceholderColor = Ui.Muted, Keyboard = Keyboard.Url };
    private readonly Entry _key = new() { Placeholder = "API-Schlüssel", IsPassword = true, TextColor = Colors.White, PlaceholderColor = Ui.Muted };
    private readonly Entry _model = new() { Placeholder = "Modell", TextColor = Colors.White, PlaceholderColor = Ui.Muted };
    private readonly Label _keyState = new() { TextColor = Ui.Muted, FontSize = 12 };
    private readonly VerticalStackLayout _setup;

    private PromptAssistPage(LlmSettings settings, AssistRequest request)
    {
        _s = settings; _request = request;
        BackgroundColor = Ui.Page;
        Button B(string text, bool accent, Func<Task> act)
        {
            var b = new Button { Text = text, BackgroundColor = accent ? Ui.Accent : Ui.PanelLight, TextColor = Colors.White, Padding = new Thickness(14, 0) };
            b.Clicked += async (_, _) => { try { await act(); } catch (Exception ex) { _status.Text = "Fehler: " + ex.Message; } };
            return b;
        }
        Label L(string t) => new() { Text = t, TextColor = Ui.Muted, FontSize = 13 };
        _run = B("Vorschlag holen", true, async () => { if (_cts != null) _cts.Cancel(); else await RunAsync(); });
        _take = B("Übernehmen", true, () => { s_previous = _request.Prompt; return CloseAsync(_new.Text); });
        _take.IsEnabled = false;
        _drop = B("Unbekannte entfernen", false, () =>
        {
            if (_result == null) return Task.CompletedTask;
            _new.Text = PromptAssist.Without(_new.Text ?? "", _result.Unknown);
            _result = _result with { Added = _result.Added.Except(_result.Unknown).ToList(), Unknown = new() };
            ShowChanges();
            return Task.CompletedTask;
        });
        _drop.IsVisible = false; _drop.HorizontalOptions = LayoutOptions.Start;
        _new.TextChanged += (_, _) => _take.IsEnabled = !string.IsNullOrWhiteSpace(_new.Text);

        var head = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 8 };
        head.Add(new Label { Text = "Prompt verbessern", TextColor = Colors.White, FontSize = 18, VerticalOptions = LayoutOptions.Center }, 0);
        if (s_previous != null) head.Add(B("Vorheriger Prompt", false, () => { var p = s_previous; s_previous = null; return CloseAsync(p); }), 1);
        head.Add(B("Abbrechen", false, () => CloseAsync(null)), 2);
        head.Add(_take, 3);

        var ask = new Grid { ColumnDefinitions = { new(new GridLength(210)), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        ask.Add(_mode, 0); ask.Add(_instruction, 1); ask.Add(_run, 2);

        var old = new ScrollView { BackgroundColor = Ui.Panel, Content = new Label { Text = request.Prompt == "" ? "(leer)" : request.Prompt, TextColor = Ui.TextSoft, FontSize = 15, Margin = 10 } };
        var texts = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, RowDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 10, RowSpacing = 4 };
        texts.Add(L("Bisher"), 0, 0); texts.Add(L("Vorschlag (änderbar)"), 1, 0); texts.Add(old, 0, 1); texts.Add(_new, 1, 1);

        var keyRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        keyRow.Add(_key, 0); keyRow.Add(B("Löschen", false, async () => { _key.Text = ""; await LlmKeys.Save(_s.KeyName, null); await ShowKeyStateAsync(); }), 1);
        var modelRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        modelRow.Add(_model, 0); modelRow.Add(B("Modelle laden …", false, PickModelAsync), 1);
        _setup = new VerticalStackLayout { Spacing = 6, IsVisible = false, Children = { _provider, _url, keyRow, modelRow, _keyState } };
        var foot = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        foot.Add(_status, 0); foot.Add(B("Anbindung …", false, () => { _setup.IsVisible = !_setup.IsVisible; return Task.CompletedTask; }), 1);

        var g = new Grid { Padding = 12, RowSpacing = 8, RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) } };
        g.Add(head, 0, 0); g.Add(ask, 0, 1); g.Add(texts, 0, 2); g.Add(_changes, 0, 3); g.Add(_drop, 0, 4); g.Add(foot, 0, 5); g.Add(_setup, 0, 6);
        Content = g;

        _mode.SelectedIndex = Math.Clamp((int)_s.Mode, 0, PromptAssist.Modes.Length - 1);
        _instruction.Text = _s.Instruction;
        _provider.SelectedIndex = _s.Local ? 1 : 0;
        _provider.SelectedIndexChanged += async (_, _) =>
        {
            if (_filling) return;
            try
            {
                await SaveKeyAsync();   // noch für die bisherige Anbindung
                ReadUi();
                _s.Local = _provider.SelectedIndex == 1;
                await ShowProviderAsync(false);
            }
            catch (Exception ex) { _status.Text = "Fehler: " + ex.Message; }
        };
        Loaded += async (_, _) => { try { await ShowProviderAsync(true); } catch (Exception ex) { _status.Text = "Fehler: " + ex.Message; } };
    }

    private void ReadUi()
    {
        _s.Mode = (AssistMode)Math.Max(0, _mode.SelectedIndex);
        _s.Instruction = (_instruction.Text ?? "").Trim();
        _s.LocalUrl = (_url.Text ?? "").Trim();
        _s.Model = (_model.Text ?? "").Trim();
    }

    private async Task RunAsync()
    {
        ReadUi();
        await SaveKeyAsync();
        _result = null; _new.Text = ""; ShowChanges();
        var cts = _cts = new CancellationTokenSource();
        _run.Text = "Stopp";
        _status.Text = $"{_s.Model} schreibt …";
        try
        {
            var res = await PromptAssist.RunAsync(_s, _request with { Mode = _s.Mode, Instruction = _s.Instruction }, cts.Token);
            _result = res;
            _new.Text = res.Prompt;
            _status.Text = res.Notes == "" ? "Fertig." : res.Notes;
            ShowChanges();
        }
        catch (OperationCanceledException) { _status.Text = "Abgebrochen."; }
        catch (LlmException ex) { _status.Text = ex.Message; }
        finally { cts.Dispose(); _cts = null; _run.Text = "Vorschlag holen"; }
    }

    private void ShowChanges()
    {
        var l = new List<string>();
        if (_result is { } r)
        {
            if (r.Added.Except(r.Unknown).ToList() is { Count: > 0 } add) l.Add("Neu: " + string.Join(", ", add));
            if (r.Removed.Count > 0) l.Add("Entfallen: " + string.Join(", ", r.Removed));
            if (r.Unknown.Count > 0) l.Add("⚠ Keine Danbooru-Tags: " + string.Join(", ", r.Unknown));
        }
        _changes.Text = string.Join("\n", l);
        _changes.IsVisible = l.Count > 0;
        _drop.IsVisible = _result is { Unknown.Count: > 0 };
    }

    private async Task ShowProviderAsync(bool first)
    {
        _filling = true;
        _url.Text = _s.LocalUrl; _url.IsVisible = _s.Local;
        _model.Text = _s.Model;
        _key.Text = "";
        _filling = false;
        bool hasKey = await ShowKeyStateAsync();
        if (first && (_s.Local ? _s.LocalModel == "" : !hasKey)) _setup.IsVisible = true;   // noch nicht eingerichtet
    }

    private async Task<bool> ShowKeyStateAsync()
    {
        bool has = !string.IsNullOrEmpty(await LlmKeys.Load(_s.KeyName));
        _keyState.Text = (has ? "Schlüssel ist auf diesem Gerät verschlüsselt gespeichert. " : _s.Local ? "Ein Schlüssel ist meist nicht nötig. " : "Schlüssel unter platform.openai.com → API keys anlegen; das Guthaben dafür ist unabhängig vom ChatGPT-Abo. ")
                       + (_s.Local ? "" : "Prompt, Charakter, Stil und Anweisung werden an OpenAI geschickt.");
        return has;
    }

    private async Task SaveKeyAsync()
    {
        if (string.IsNullOrWhiteSpace(_key.Text)) return;
        await LlmKeys.Save(_s.KeyName, _key.Text);
        _key.Text = "";
        await ShowKeyStateAsync();
    }

    private async Task PickModelAsync()
    {
        ReadUi();
        await SaveKeyAsync();
        _status.Text = "Lade Modelle …";
        try
        {
            using var c = new LlmClient(_s, await LlmKeys.Load(_s.KeyName));
            var list = await c.ModelsAsync();
            _status.Text = $"Verbunden, {list.Count} Modelle.";
            if (list.Count > 0 && await DisplayActionSheetAsync("Modell", "Abbrechen", null, list.ToArray()) is { } m && list.Contains(m)) { _model.Text = m; ReadUi(); }
        }
        catch (LlmException ex) { _status.Text = ex.Message; }
    }

    private async Task CloseAsync(string? result)
    {
        if (_done.Task.IsCompleted) return;
        _cts?.Cancel();
        ReadUi();
        _done.TrySetResult(result);
        await Navigation.PopModalAsync();
    }

    protected override bool OnBackButtonPressed() { _ = CloseAsync(null); return true; }

    /// <summary>Neuer Prompt oder null (abgebrochen).</summary>
    public static async Task<string?> ShowAsync(INavigation nav, LlmSettings s, AssistRequest request)
    {
        var p = new PromptAssistPage(s, request);
        await nav.PushModalAsync(p);
        return await p._done.Task;
    }

    /// <summary>Schlüssel im sicheren Speicher von Android ablegen (nicht in settings.json und nicht in der Sicherung).</summary>
    public static void RegisterKeys()
    {
        LlmKeys.Load = async name =>
        {
            // nach einer Wiederherstellung auf einem anderen Gerät ist der Eintrag nicht lesbar
            try { return await SecureStorage.Default.GetAsync("llm-" + name); } catch { return null; }
        };
        LlmKeys.Save = async (name, key) =>
        {
            if (string.IsNullOrWhiteSpace(key)) SecureStorage.Default.Remove("llm-" + name);
            else await SecureStorage.Default.SetAsync("llm-" + name, key.Trim());
        };
    }
}
