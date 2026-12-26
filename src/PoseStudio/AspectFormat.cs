using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PoseStudio;

public sealed class FormatOption : INotifyPropertyChanged
{
    private bool _isChecked;
    public required AspectFormat Format { get; init; }
    public bool IsFixed => Format.Fixed;
    public bool IsChecked
    {
        get => _isChecked;
        set { _isChecked = value; OnChanged(); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>Ein Regler für eine Gelenkachse im Panel "Ausgewähltes Gelenk".</summary>
public sealed class AxisViewModel : INotifyPropertyChanged
{
    private readonly Func<double> _get;
    private readonly Action<double> _set;

    public AxisViewModel(string label, double min, double max, Func<double> get, Action<double> set)
    {
        Label = label; Min = min; Max = max; _get = get; _set = set;
    }

    public string Label { get; }
    public double Min { get; }
    public double Max { get; }

    public double Value
    {
        get => _get();
        set
        {
            var v = Math.Clamp(Math.Round(value, 1), Min, Max);
            if (Math.Abs(v - _get()) < 1e-9) return;
            _set(v);
            OnChanged();
        }
    }

    public void Refresh() => OnChanged(nameof(Value));

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}
