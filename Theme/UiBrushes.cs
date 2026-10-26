using Avalonia;
using Avalonia.Media;

namespace RevZ.Theme;

public static class UiBrushes
{
    public static IBrush Get(string key)
        => Application.Current?.Resources[key] as IBrush ?? Brushes.Transparent;
}
