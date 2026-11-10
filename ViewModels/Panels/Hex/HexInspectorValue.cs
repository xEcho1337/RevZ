using System.ComponentModel;

namespace RevZ.ViewModels.Panels.Hex;

public sealed class HexInspectorValue(string label) : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs ValueChanged = new(nameof(Value));

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Label { get; } = label;

    public string Value
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            PropertyChanged?.Invoke(this, ValueChanged);
        }
    } = "—";
}
