using System.ComponentModel;

namespace RevZ.ViewModels.Panels.Hex;

public sealed class HexInspectorValue(string label) : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs ValueChanged = new(nameof(Value));
    private string _value = "—";

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Label { get; } = label;
    public string Value
    {
        get => _value;
        set
        {
            if (_value == value)
                return;
            _value = value;
            PropertyChanged?.Invoke(this, ValueChanged);
        }
    }
}
