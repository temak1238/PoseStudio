using System.Windows;

namespace PoseStudio.Swarm;

/// <summary>„✨ Verbessern …“: Prompt mit einem Sprachmodell überarbeiten.</summary>
public partial class SwarmWindow
{
    private PromptAssistWindow? _assist;

    private void Assist_Click(object sender, RoutedEventArgs e) => OpenAssist();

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

    /// <summary>Prompt ersetzen, sodass Strg+Z ihn zurückholt.</summary>
    private void SetPrompt(string text)
    {
        PromptBox.SelectAll();
        PromptBox.SelectedText = text;
        PromptBox.Select(text.Length, 0);
        _promptSuggest?.Hide();
        _s.Prompt = PromptBox.Text;
    }

    internal string TestPromptText { get => PromptBox.Text; set => PromptBox.Text = value; }
}
