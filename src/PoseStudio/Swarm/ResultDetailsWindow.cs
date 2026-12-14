using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PoseStudio.Swarm;

/// <summary>Details zu einem Ergebnis: Modell, LoRAs, Prompts (je Refiner getrennt), Seed, Einstellungen.
/// Texte sind markierbar; Prompts haben einen Kopieren-Knopf, unten „Alles kopieren“.</summary>
public sealed class ResultDetailsWindow : Window
{
    internal List<ResultDetails.Row> Rows { get; }

    public ResultDetailsWindow(SwarmResultItem item)
    {
        Title = "Details – " + (item.LocalPath != null ? Path.GetFileName(item.LocalPath) : "Ergebnis");
        Width = 760; Height = 720; MinWidth = 480; MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBg"); SetResourceReference(ForegroundProperty, "WindowFg");
        FontSize = 12;

        JsonObject? p = item.Sent;
        bool fromImage = false;
        if (p == null && item.LocalPath != null && File.Exists(item.LocalPath))
        {
            try { p = ImageMeta.Read(File.ReadAllBytes(item.LocalPath)); fromImage = p != null; } catch { }
        }
        Rows = ResultDetails.Rows(p, item.Seed);

        var root = new DockPanel { Margin = new Thickness(10) };

        // Kopf: kleines Bild + Beschriftung
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (item.Image != null)
        {
            var box = new Border { Width = 96, Height = 96, Margin = new Thickness(0, 0, 10, 0), Child = new Image { Source = item.Image, Stretch = Stretch.Uniform } };
            box.SetResourceReference(Border.BackgroundProperty, "TileBg");
            DockPanel.SetDock(box, Dock.Left);
            head.Children.Add(box);
        }
        var caption = new TextBlock { Text = item.Caption, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "StatusText");
        var headText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        headText.Children.Add(caption);
        if (fromImage || p == null)
        {
            var hint = new TextBlock { Text = p == null ? "Zu diesem Bild sind keine Parameter gespeichert." : "Angaben aus den SwarmUI-Daten im Bild.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), FontSize = 11 };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedText");
            headText.Children.Add(hint);
        }
        head.Children.Add(headText);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        // Fuß: Alles kopieren, Schließen
        var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var copyAll = new Button { Content = "Alles kopieren", Padding = new Thickness(12, 4, 12, 4), IsEnabled = Rows.Count > 0 };
        copyAll.Click += (_, _) => Copy(ResultDetails.AsText(Rows), copyAll);
        var close = new Button { Content = "Schließen", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(6, 0, 0, 0), IsCancel = true };
        close.Click += (_, _) => Close();
        foot.Children.Add(copyAll); foot.Children.Add(close);
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);

        // Zeilen
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int r = 0;
        foreach (var row in Rows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = row.Label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 12, 4), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetRow(label, r); grid.Children.Add(label);

            var value = new TextBox
            {
                Text = row.Value, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(row.Long ? 1 : 0),
                Background = Brushes.Transparent, Padding = new Thickness(row.Long ? 3 : 0), Margin = new Thickness(0, 3, 0, 3),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 220,
            };
            value.SetResourceReference(TextBox.ForegroundProperty, "WindowFg");
            FrameworkElement cell = value;
            if (row.Long)
            {
                var copy = new Button { Content = "Kopieren", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(6, 3, 0, 0), VerticalAlignment = VerticalAlignment.Top };
                copy.Click += (_, _) => Copy(row.Value, copy);
                var dp = new DockPanel();
                DockPanel.SetDock(copy, Dock.Right);
                dp.Children.Add(copy); dp.Children.Add(value);
                cell = dp;
            }
            Grid.SetRow(cell, r); Grid.SetColumn(cell, 1); grid.Children.Add(cell);
            r++;
        }
        root.Children.Add(new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = root;
    }

    private static void Copy(string text, Button b)
    {
        try { Clipboard.SetText(text); } catch { return; }
        object old = b.Content;
        b.Content = "✓ Kopiert";
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        t.Tick += (_, _) => { t.Stop(); b.Content = old; };
        t.Start();
    }
}
