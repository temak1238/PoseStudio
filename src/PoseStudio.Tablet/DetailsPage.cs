using System.Text.Json.Nodes;
using PoseStudio.Swarm;

namespace PoseStudio.Tablet;

/// <summary>Details zu einem Ergebnis (wie am PC): Modell, LoRAs, Prompts je Refiner, Seed, Einstellungen.
/// Prompts einzeln kopierbar, dazu „Alles kopieren“. Die Parameter werden im Hintergrund gelesen (Begleitdatei liegt evtl. auf SMB).</summary>
public sealed class DetailsPage : ContentPage
{
    private readonly VerticalStackLayout _rows = new() { Spacing = 10 };
    private readonly Label _hint = new() { TextColor = Ui.Muted, FontSize = 13 };
    private readonly Button _copyAll;
    private List<ResultDetails.Row> _list = new();

    private DetailsPage(ResultItem item)
    {
        BackgroundColor = Ui.Page;
        _copyAll = Btn("Alles kopieren", true, async b => await CopyAsync(ResultDetails.AsText(_list), b));
        _copyAll.IsEnabled = false;
        var close = Btn("Schließen", false, async _ => await Navigation.PopModalAsync());

        var head = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 12 };
        if (item.Image != null)
            head.Add(new Border { Content = new Image { Source = item.Image, Aspect = Aspect.AspectFit, WidthRequest = 110, HeightRequest = 110 }, BackgroundColor = Ui.Viewport, StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 } }, 0);
        head.Add(new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center, Children =
        {
            new Label { Text = "Details", TextColor = Ui.Text, FontSize = 18, FontAttributes = FontAttributes.Bold },
            new Label { Text = item.Caption, TextColor = Ui.TextSoft, FontSize = 13 },
            _hint,
        } }, 1);
        _hint.Text = "Lese Parameter …";

        var foot = new HorizontalStackLayout { Spacing = 10, HorizontalOptions = LayoutOptions.End, Children = { _copyAll, close } };
        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, RowSpacing = 12, Padding = 16 };
        root.Add(head, 0, 0);
        root.Add(new ScrollView { Content = _rows }, 0, 1);
        root.Add(foot, 0, 2);
        Content = root;
        _ = LoadAsync(item);
    }

    private async Task LoadAsync(ResultItem item)
    {
        var (p, fromImage) = await Task.Run(() =>
        {
            JsonObject? sent = null;
            try { sent = item.Sent; } catch { }
            if (sent != null) return (sent, false);
            try { if (item.LocalPath != null && File.Exists(item.LocalPath)) { var m = ImageMeta.Read(File.ReadAllBytes(item.LocalPath)); return (m, m != null); } } catch { }
            return ((JsonObject?)null, false);
        });
        _list = ResultDetails.Rows(p, item.Seed);
        _hint.Text = p == null ? "Zu diesem Bild sind keine Parameter gespeichert." : fromImage ? "Angaben aus den SwarmUI-Daten im Bild." : "";
        _hint.IsVisible = _hint.Text != "";
        _copyAll.IsEnabled = _list.Count > 0;
        foreach (var row in _list)
        {
            var label = new Label { Text = row.Label, TextColor = Ui.Muted, FontSize = 13, FontAttributes = FontAttributes.Bold };
            var value = new Label { Text = row.Value, TextColor = Ui.Text, FontSize = 15 };
            if (!row.Long)
            {
                _rows.Add(new VerticalStackLayout { Spacing = 2, Children = { label, value } });
                continue;
            }
            var copy = Btn("Kopieren", false, async b => await CopyAsync(row.Value, b));
            copy.HeightRequest = 36; copy.MinimumHeightRequest = 36; copy.FontSize = 13; copy.Padding = new Thickness(12, 0);
            var top = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
            top.Add(label, 0); top.Add(copy, 1);
            label.VerticalOptions = LayoutOptions.Center;
            var box = new Border { Content = value, BackgroundColor = Ui.Panel, Stroke = Ui.Line, StrokeThickness = 1, Padding = new Thickness(10, 8),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 } };
            _rows.Add(new VerticalStackLayout { Spacing = 4, Children = { top, box } });
        }
    }

    private static Button Btn(string text, bool accent, Func<Button, Task> act)
    {
        var b = new Button { Text = text, BackgroundColor = accent ? Ui.Accent : Ui.PanelLight, TextColor = Colors.White, Padding = new Thickness(16, 0), CornerRadius = 10, HeightRequest = 44 };
        b.Clicked += async (_, _) => await act(b);
        return b;
    }

    private static async Task CopyAsync(string text, Button b)
    {
        try { await Clipboard.Default.SetTextAsync(text); } catch { return; }
        string old = b.Text;
        b.Text = "✓ Kopiert";
        await Task.Delay(1500);
        b.Text = old;
    }

    public static Task ShowAsync(INavigation nav, ResultItem item) => nav.PushModalAsync(new DetailsPage(item));
}
