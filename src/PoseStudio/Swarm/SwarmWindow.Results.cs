using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows;

namespace PoseStudio.Swarm;

/// <summary>Ergebnisliste seitenweise: angezeigt werden die neuesten Ergebnisse (anfangs 48), darunter „Weitere anzeigen“.
/// Alle Kacheln auf einmal anzulegen (mit großen Vorschaubildern) ließ das Fenster bei Hunderten Bildern sekundenlang hängen.
/// Vorschaubilder werden erst geladen, wenn eine Kachel gezeigt wird.</summary>
public partial class SwarmWindow
{
    private const int ResultPage = 48;
    private readonly ObservableCollection<SwarmResultItem> _shown = new();
    private int _shownLimit = ResultPage;

    internal int ShownCount => _shown.Count;

    private const string SameModel = "(wie das Bild)";

    /// <summary>Auswahl „Modell“ beim Nachbessern: „wie das Bild“ + alle Modelle des Servers; ein gespeichertes Modell bleibt wählbar,
    /// auch wenn der Server (noch) nicht verbunden ist.</summary>
    private void FillRefModelCombo()
    {
        string cur = RefModelCombo.SelectedIndex > 0 && RefModelCombo.SelectedItem is string s ? s : _s.RefinerModel;
        var items = new List<string> { SameModel };
        items.AddRange(_models.Where(m => VideoModels.FamilyOf(m) == null).Select(m => m.Id).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        if (cur != "" && !items.Contains(cur)) items.Add(cur);
        RefModelCombo.ItemsSource = items;
        RefModelCombo.SelectedIndex = cur == "" ? 0 : items.IndexOf(cur);
    }

    /// <summary>Modellfamilie zu einer Modell-Id (null, wenn der Server das Modell nicht kennt).</summary>
    private string? FamilyOf(string id) => _models.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || m.Name.Equals(id, StringComparison.OrdinalIgnoreCase))?.Family;
    internal void HideProgressForTest() => Progress.Visibility = Visibility.Collapsed;
    internal string ResultSentPrompt(int index) => _results[index].Sent?["prompt"]?.ToString() ?? "-";

    private void SyncShown(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewItems != null:
                for (int k = 0; k < e.NewItems.Count; k++)
                {
                    int i = e.NewStartingIndex + k;
                    if (i < 0 || i >= _shownLimit || i > _shown.Count) continue;
                    var it = (SwarmResultItem)e.NewItems[k]!;
                    _shown.Insert(i, it);
                    EnsureImage(it);
                    if (_shown.Count > _shownLimit) _shown.RemoveAt(_shown.Count - 1);
                }
                break;
            case NotifyCollectionChangedAction.Remove when e.OldItems != null:
                foreach (SwarmResultItem it in e.OldItems) _shown.Remove(it);
                FillShown();
                break;
            default:
                _shown.Clear();
                FillShown();
                break;
        }
        UpdateMoreButton();
    }

    /// <summary>Angezeigte Liste bis zur Grenze auffüllen (nach Entfernen oder „Weitere anzeigen“).</summary>
    private void FillShown()
    {
        // Angezeigt wird immer der Anfang der Gesamtliste; passt das nicht mehr (Sonderfall), neu aufbauen
        if (!_shown.SequenceEqual(_results.Take(_shown.Count))) _shown.Clear();
        while (_shown.Count < _shownLimit && _shown.Count < _results.Count)
        {
            var it = _results[_shown.Count];
            _shown.Add(it);
            EnsureImage(it);
        }
        UpdateMoreButton();
    }

    private void UpdateMoreButton()
    {
        int rest = _results.Count - _shown.Count;
        MoreResultsButton.Visibility = rest > 0 ? Visibility.Visible : Visibility.Collapsed;
        MoreResultsButton.Content = $"Weitere {Math.Min(rest, ResultPage)} anzeigen ({rest} ältere)";
    }

    private void MoreResults_Click(object sender, RoutedEventArgs e)
    {
        _shownLimit += ResultPage;
        FillShown();
    }

    /// <summary>Vorschaubild einer gezeigten Kachel im Hintergrund laden (falls noch keins da ist).</summary>
    private static async void EnsureImage(SwarmResultItem it)
    {
        if (it.Image != null || it.LocalPath == null || !it.Done || it.ImageRequested) return;
        it.ImageRequested = true;
        string path = it.IsVideo ? ResultStore.PosterOf(it.LocalPath) : it.LocalPath;
        try { if (File.Exists(path)) it.Image = await Task.Run(() => ThumbCache.Decode(File.ReadAllBytes(path), 600)); } catch { }
    }
}
