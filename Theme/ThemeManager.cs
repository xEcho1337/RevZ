using System;

namespace RevZ.Theme;

public static class ThemeManager
{
    public static DecompilerTheme Current { get; private set; } = Themes.GitHubDark;

    public static event Action? ThemeChanged;

    public static void SetTheme(DecompilerTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        if (ReferenceEquals(Current, theme) || Current.Name == theme.Name)
            return;

        Current = theme;
        ThemeChanged?.Invoke();
    }
}
