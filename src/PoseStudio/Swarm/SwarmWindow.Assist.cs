using System.Windows;

namespace PoseStudio.Swarm;

/// <summary>„✨ Verbessern …“: Prompt mit einem Sprachmodell überarbeiten.</summary>
public partial class SwarmWindow
{
    private PromptAssistWindow? _assist;
    private UndoButtons _promptUndo = null!;   // Zurück/Vor am Prompt

    private void Assist_Click(object sender, RoutedEventArgs e) => OpenAssist().OpenText();
    private void AssistImage_Click(object sender, RoutedEventArgs e) => OpenAssist().OpenImage(null);

    /// <summary>Knopf „→ Prompt“ unter einem Ergebnis.</summary>
    private void ResultToPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (((System.Windows.Controls.Button)sender).Tag is SwarmResultItem { LocalPath: { } path, IsVideo: false } && System.IO.File.Exists(path)) OpenAssist().OpenImage(path);
    }

    internal PromptAssistWindow OpenAssist()
    {
        if (_assist is { IsLoaded: true }) { _assist.Activate(); return _assist; }
        _assist = new PromptAssistWindow(_s.Llm, AssistRequestOf, SetPrompt);
        _assist.ShowFree(this);
        return _assist;
    }

    private AssistRequest AssistRequestOf(AssistMode mode, string instruction)
    {
        ReadUi();
        string family = _client?.FamilyOf(_s.Model) ?? "";
        return new(mode, _s.Prompt, instruction, family, _s.Character, _s.Style, _s.UseInitImage || _s.UseControlNet, _s.MainTriggerTags());
    }

    /// <summary>Prompt ersetzen (zurück geht es über die Knöpfe am Prompt oder Strg+Z).</summary>
    private void SetPrompt(string text)
    {
        PromptBox.Text = text;
        PromptBox.CaretIndex = text.Length;
        _promptSuggest?.Hide();
        _s.Prompt = PromptBox.Text;
    }

    /// <summary>Für den Fenstertest: Knopf drücken, Fenster fotografieren, Prompt ersetzen und mit Rückgängig zurückholen (nur im Speicher, ohne Anfrage).</summary>
    internal async Task<string> AssistForShotAsync(string png)
    {
        PromptBox.Text = "1girl, red dress";
        Assist_Click(this, new RoutedEventArgs());
        _assist!.Left = -20000;
        await Task.Delay(1000);
        MainWindow.SaveWindowShot(_assist, png);
        AssistImage_Click(this, new RoutedEventArgs());
        await Task.Delay(500);
        MainWindow.SaveWindowShot(_assist, png.Replace(".png", "-bild.png"));
        var r = AssistRequestOf(AssistMode.Improve, "x");
        SetPrompt("1girl, night");
        string after = PromptBox.Text;
        _promptUndo.Undo();
        string back = PromptBox.Text;
        _promptUndo.Redo();
        MainWindow.SaveWindowShot(this, png.Replace(".png", "-knoepfe.png"));
        _assist.Close();
        return $"Familie „{r.Family}“, Pose aus Szene {r.PoseFromScene}, Trigger {r.Triggers?.Count}; {r.Prompt} → {after} → Zurück: {back} → Vor: {PromptBox.Text}";
    }
}
