using System;

namespace Revbro.Theme;

public static class ThemeManager
{
    private static DecompilerTheme _current = Themes.GitHubDark;

    public static DecompilerTheme Current
    {
        get => _current;
        set
        {
            _current = value;
            ThemeChanged?.Invoke();
        }
    }

    public static event Action? ThemeChanged;
}