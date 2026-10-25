using System;

namespace Revbro.Theme;

public static class ThemeManager
{
    private static DecompilerTheme _current = Themes.GitHubDark;

    public static DecompilerTheme Current => _current;

    public static event Action? ThemeChanged;

    public static void SetTheme(DecompilerTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        if (ReferenceEquals(_current, theme) || _current.Name == theme.Name)
            return;

        _current = theme;
        ThemeChanged?.Invoke();
    }
}
