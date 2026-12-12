using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PoseStudio.Model;

namespace PoseStudio;

/// <summary>Design-Erneuerung: Bereichsleiste, Darstellungs-Umschalter, Figuren-Chips, einklappbarer Inspektor.</summary>
public partial class MainWindow
{
    private sealed record FigureChip(string Name, Brush Swatch, int Index, Brush Border);

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (AreaPose == null || sender is not RadioButton rb) return;   // feuert schon im InitializeComponent
        var areas = new (RadioButton Nav, FrameworkElement Area)[]
        {
            (NavPose, AreaPose), (NavFigur, AreaFigur), (NavKleidung, AreaKleidung), (NavHaare, AreaHaare),
            (NavSzene, AreaSzene), (NavKamera, AreaKamera), (NavAusgabe, AreaAusgabe),
        };
        foreach (var (nav, area) in areas)
            if (area != null) area.Visibility = ReferenceEquals(nav, rb) ? Visibility.Visible : Visibility.Collapsed;
        AreaTitle.Text = rb.Content as string ?? "";
        AreaScroll?.ScrollToTop();
    }

    private void LookSeg_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string t } && int.TryParse(t, out int i)) LookCombo.SelectedIndex = i;
    }

    /// <summary>Umschalter oben an die Auswahl „Darstellung“ angleichen.</summary>
    private void SyncLookSegments()
    {
        if (LookSeg0 == null) return;
        var segs = new[] { LookSeg0, LookSeg1, LookSeg2, LookSeg3 };
        for (int i = 0; i < segs.Length; i++) segs[i].IsChecked = i == LookCombo.SelectedIndex;
    }

    private void InspectorToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = InspectorOpen.Visibility != Visibility.Visible;
        InspectorOpen.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        InspectorClosed.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        Inspector.Width = open ? 330 : 48;
    }

    private void FigureChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: int i } && i >= 0 && i < FigureList.Items.Count) FigureList.SelectedIndex = i;
    }

    /// <summary>Figuren-Chips in der Ansicht aus der Figurenliste füllen.</summary>
    private void RefreshFigureChips()
    {
        if (FigureChips == null || FigureList.ItemsSource is not IEnumerable<FigureItem> items) return;
        var accent = TryFindResource("AccentBrush") as Brush ?? Brushes.RoyalBlue;
        var line = TryFindResource("LineBrush") as Brush ?? Brushes.Gray;
        FigureChips.ItemsSource = items.Select((f, i) =>
        {
            string name = f.Name.Replace("Figur ", "Figur ").Replace(" – ", " · ");
            return new FigureChip(name, f.Swatch, i, i == FigureList.SelectedIndex ? accent : line);
        }).ToList();
    }
}

public partial class MainWindow
{
    private void PickJoint_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id } && _figure.Joints.FirstOrDefault(j => j.Id == id) is { } joint)
            SelectJoint(joint);
    }

    /// <summary>Körperkarte markieren und bei gewählter Hand (oder Finger) deren Haltung und Finger zeigen.</summary>
    private void ShowJointContext(Joint? j)
    {
        if (JointMap == null) return;
        string? id = j?.Id;
        // Finger gehören zur Hand ihrer Seite
        if (j is { IsFinger: true }) id = j.Id.EndsWith("_l") ? "wrist_l" : "wrist_r";
        var accent = TryFindResource("AccentSoftBg") as Brush;
        foreach (var b in JointMap.Children.OfType<Button>())
        {
            bool on = (b.Tag as string) == id;
            if (on && accent != null) b.Background = accent; else b.ClearValue(BackgroundProperty);
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        int side = id switch { "wrist_l" => 1, "wrist_r" => -1, _ => 0 };
        HandGroup.Visibility = side == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (side == 0) return;
        HandGroup.Header = side > 0 ? "Linke Hand – Haltung und Finger" : "Rechte Hand – Haltung und Finger";
        GestureLeftRow.Visibility = side > 0 ? Visibility.Visible : Visibility.Collapsed;
        GestureRightRow.Visibility = side < 0 ? Visibility.Visible : Visibility.Collapsed;
        if (side > 0) FingerLeftRadio.IsChecked = true;
        else foreach (var rb in ((Panel)FingerLeftRadio.Parent).Children.OfType<RadioButton>()) if (!ReferenceEquals(rb, FingerLeftRadio)) rb.IsChecked = true;
    }
}
