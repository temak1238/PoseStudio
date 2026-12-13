using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>„Liste leeren“: auswählen, was bleibt – Bilder der letzten N Tage und/oder alle mit Stern.</summary>
public sealed class ClearResultsPage : ContentPage
{
    private readonly TaskCompletionSource<(int Days, bool Starred)?> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Entry _days = new() { Keyboard = Keyboard.Numeric, WidthRequest = 70, HorizontalTextAlignment = TextAlignment.End, BackgroundColor = Ui.Panel, TextColor = Colors.White };
    private readonly Switch _star = new() { OnColor = Ui.Accent, VerticalOptions = LayoutOptions.Center };
    private readonly Label _hint = new() { TextColor = Ui.Muted, FontSize = 13 };

    private ClearResultsPage(SwarmSettings s, IReadOnlyList<(DateTime Date, bool Starred)> items, IReadOnlyList<(DateTime Date, bool Starred, bool Listed)> files, string where)
    {
        BackgroundColor = Ui.Page;
        _days.Text = s.ClearKeepDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _star.IsToggled = s.ClearKeepStarred;
        void Update()
        {
            int d = Days(), keep = items.Count(x => ResultPrune.Keep(x.Date, x.Starred, d, _star.IsToggled, DateTime.Now));
            int dropFiles = files.Count(x => !ResultPrune.Keep(x.Date, x.Starred, d, _star.IsToggled, DateTime.Now));
            _hint.Text = $"{ResultPrune.Describe(d, _star.IsToggled)}.\n\nListe: {items.Count - keep} von {items.Count} Einträgen werden entfernt (laufende und wartende Aufträge bleiben).\n"
                       + $"Dateien {where}: {dropFiles} von {files.Count} Bildern werden endgültig gelöscht – auch ältere, die nicht mehr in der Liste stehen.\n\n"
                       + "Die Bilder auf dem SwarmUI-Server werden nicht angefasst.";
        }
        _days.TextChanged += (_, _) => Update();
        _star.Toggled += (_, _) => Update();

        Button B(string text, bool accent, Action act)
        {
            var b = new Button { Text = text, BackgroundColor = accent ? Ui.Accent : Ui.PanelLight, TextColor = Colors.White, Padding = new Thickness(16, 0), MinimumWidthRequest = 120 };
            b.Clicked += (_, _) => act();
            return b;
        }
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
                    _hint,
                    new HorizontalStackLayout { Spacing = 10, HorizontalOptions = LayoutOptions.End,
                        Children = { B("Abbrechen", false, () => _ = CloseAsync(null)), B("Aufräumen", true, () => _ = CloseAsync((Days(), _star.IsToggled))) } },
                },
            },
        };
        Update();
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
                                                                   IReadOnlyList<(DateTime Date, bool Starred, bool Listed)> files, string where)
    {
        var p = new ClearResultsPage(s, items, files, where);
        await nav.PushModalAsync(p);
        return await p._done.Task;
    }
}
