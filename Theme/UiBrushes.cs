using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace RevZ.Theme;

public static class UiBrushes
{
    public static IBrush Get(string key)
    {
        if (Application.Current is null ||
            !Application.Current.TryGetResource(key, ThemeVariant.Default, out var resource) ||
            resource is not IBrush brush)
            return Brushes.Transparent;

        return brush;
    }
}
