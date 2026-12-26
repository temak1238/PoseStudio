using Avalonia.Controls;

namespace PoseStudio.App;

/// <summary>Bereich „Generieren“: bisher nur die Aufteilung, der Inhalt folgt in Stufe 3.</summary>
internal sealed class GeneratePage : AreaPage
{
    private readonly TabPanel _side;

    public GeneratePage(Settings s)
    {
        Control[] Part(string text) => [Kit.Text(text, "dim")];
        _side = new TabPanel("Einstellungen zum Generieren", 2, s.GenerateTab, t => s.GenerateTab = t,
            ("Prompt", Part("Hier kommen Prompt, Charakter, Stil, Negativ-Prompt und „Verbessern“ hin.")),
            ("Modell", Part("Hier kommen Modell, LoRAs mit ihren Trigger-Wörtern und die Generierungswerte hin.")),
            ("Vorlage", Part("Hier kommen Init-Bild, ControlNet und die Regionen je Figur hin.")),
            ("Feinschliff", Part("Hier kommen die Refiner für Gesicht und Hände und die Einstellungen zum Nachbessern hin.")));
    }

    public override Control Main { get; } = Later("Generieren folgt in Stufe 3", "Bis dahin erzeugst du Bilder wie gewohnt in den heutigen Apps.");
    public override Control Side => _side;
    public override void Arrange(bool portrait, double width) => _side.Arrange(width);
}

/// <summary>Bereich „Ergebnisse“: folgt in Stufe 3.</summary>
internal sealed class ResultsPage : AreaPage
{
    public override Control Main { get; } = Later("Ergebnisse folgen in Stufe 3", "Hier erscheinen deine Bilder als Kacheln, zum Vergrößern, Bearbeiten und Nachbessern.");
    public override Control Side { get; } = new Border { Padding = new Avalonia.Thickness(18), Child = Kit.Text("Hier stehen später die Aktionen und Angaben zum gewählten Bild.", "dim") };
}
