using System;

namespace Revbro.Theme;

public static class ThemeManager
{
    public static DecompilerTheme Current => Themes.GitHubDark;

    public static event Action? ThemeChanged;
}
