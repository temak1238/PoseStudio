using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>„Liste leeren“: auswählen, was bleibt – Bilder der letzten N Tage und/oder alle mit Stern. Öffnet sofort; die Bilddateien
/// (über SMB langsam) werden im Hintergrund gelesen, „Aufräumen“ geht erst danach.</summary>
public sealed class ClearResultsPage : ContentPage
{
    private readonly TaskCompletionSource<(int Days, bool Starred)?> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Entry _days = new() { Keyboard = Keyboard.Numeric, WidthRequest = 70, HorizontalTextAlignment = TextAlignment.End, BackgroundColor = Ui.Panel, TextColor = Colors.White };
    private readonly Switch _star = new() { OnColor = Ui.Accent, VerticalOptions = LayoutOptions.Center };
    private readonly Label _hint = new() { TextColor = Ui.Muted, FontSize = 13 };

    private readonly ActivityIndicator _busy = new() { Color = Ui.Accent, IsRunning = true, WidthRequest = 22, HeightRequest = 22, VerticalOptions = LayoutOptions.Center };
    private readonly Label _busyText = new() { Text = "Bilddateien werden gelesen … (über SMB kann das eine Weile dauern)", TextColor = Ui.Muted, FontSize = 13, VerticalOptions = LayoutOptions.Center };

    private ClearResultsPage(SwarmSettings s, IReadOnlyList<(DateTime Date, bool Starred)> items, Task<IReadOnlyList<(DateTime Date, bool Starred, bool Listed)>> filesTask, string where)
    {
        IReadOnlyList<(DateTime Date, bool Starred, bool Listed)>? files = null;
        string? readError = null;
        Button go = null!;
        BackgroundColor = Ui.Page;
        _days.Text = s.ClearKeepDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _star.IsToggled = s.ClearKeepStarred;
        void Update()
        {
            int d = Days(), keep = items.Count(x => ResultPrune.Keep(x.Date, x.Starred, d, _star.IsToggled, DateTime.Now));
            string fileLine = readError != null ? $"Dateien {where}: nicht lesbar ({readError})."
                : files == null ? $"Dateien {where}: werden noch gelesen …"
                : $"Dateien {where}: {files.Count(x => !ResultPrune.Keep(x.Date, x.Starred, d, _star.IsToggled, DateTime.Now))} von {files.Count} Bildern werden endgültig gelöscht – auch ältere, die nicht mehr in der Liste stehen.";
            _hint.Text = $"{ResultPrune.Describe(d, _star.IsToggled)}.\n\nListe: {items.Count - keep} von {items.Count} Einträgen werden entfernt (laufende und wartende Aufträge bleiben).\n"
                       + fileLine + "\n\nDie Bilder auf dem SwarmUI-Server werden nicht angefasst.";
        }
        _days.TextChanged += (_, _) => Update();
        _star.Toggled += (_, _) => Update();

        Button B(string text, bool accent, Action act)
        {
            var b = new Button { Text = text, BackgroundColor = accent ? Ui.Accent : Ui.PanelLight, TextColor = Colors.White, Padding = new Thickness(16, 0), MinimumWidthRequest = 120 };
            b.Clicked += (_, _) => act();
            return b;
        }
        go = B("Aufräumen", true, () => _ = CloseAsync((Days(), _star.IsToggled)));
        go.IsEnabled = false; go.Opacity = 0.5;
        Label T(string t) => new() { Text = t, TextColor = Colors.White, FontSize = 15, VerticalOptions = LayoutOptions.Center };
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 16, Spacing = 14,
                Children =
                {
                    new Label { Text = "Aufräumen – was soll bleiben?", TextColor = Colors.White, FontSize = 18 },
                    new HorizontalStackLayout { Spacing = 8, Children = { T("Bilder der letzten"), _days, T("Tage behalten (0 = keine)") } },
                    new HorizontalStackLayout { Spacing = 8, Children = { _star, T("Bilder mit Stern immer behalten") } },
                    new HorizontalStackLayout { Spacing = 10, Children = { _busy, _busyText } },
                    _hint,
                    new HorizontalStackLayout { Spacing = 10, HorizontalOptions = LayoutOptions.End,
                        Children = { B("Abbrechen", false, () => _ = CloseAsync(null)), go } },
                },
            },
        };
        Update();
        _ = WaitFilesAsync();

        async Task WaitFilesAsync()
        {
            try { files = await filesTask; }
            catch (Exception ex) { readError = ex.InnerException?.Message ?? ex.Message; }
            _busy.IsRunning = _busy.IsVisible = false;
            _busyText.IsVisible = false;
            go.IsEnabled = readError == null; go.Opacity = readError == null ? 1 : 0.5;
            Update();
        }
    }

    private int Days() => int.TryParse((_days.Text ?? "").Trim(), out var d) ? Math.Clamp(d, 0, 3650) : 0;

    private bool _closing;

    /// <summary>Erst schließen, dann das Ergebnis melden (sonst läuft das Aufräumen, während die Seite noch offen ist).</summary>
    private async Task CloseAsync((int, bool)? result)
    {
        if (_closing) return;
        _closing = true;
        try { await Navigation.PopModalAsync(); }
        finally { _done.TrySetResult(result); }
    }

    protected override bool OnBackButtonPressed() { _ = CloseAsync(null); return true; }

    public static async Task<(int Days, bool Starred)?> ShowAsync(INavigation nav, SwarmSettings s, IReadOnlyList<(DateTime Date, bool Starred)> items,
                                                                   Task<IReadOnlyList<(DateTime Date, bool Starred, bool Listed)>> files, string where)
    {
        var p = new ClearResultsPage(s, items, files, where);
        await nav.PushModalAsync(p);
        return await p._done.Task;
    }
}
