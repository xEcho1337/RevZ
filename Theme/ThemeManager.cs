using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace RevZ.Theme;

public static class ThemeManager
{
    private static readonly Dictionary<string, string> PaletteAliases = new(StringComparer.Ordinal)
    {
        ["AppBackground"] = nameof(ThemePalette.Background), ["Secondary"] = nameof(ThemePalette.Surface),
        ["Third"] = nameof(ThemePalette.Background), ["Surface"] = nameof(ThemePalette.Surface),
        ["SurfaceElevated"] = nameof(ThemePalette.SurfaceElevated), ["SurfaceControl"] = nameof(ThemePalette.SurfaceElevated),
        ["SurfaceModel"] = nameof(ThemePalette.SurfaceElevated), ["SurfaceHover"] = nameof(ThemePalette.SurfaceHover),
        ["SurfaceSelected"] = nameof(ThemePalette.SurfaceSelected), ["SurfaceHoverStrong"] = nameof(ThemePalette.SurfaceHover),
        ["SurfacePressed"] = nameof(ThemePalette.SurfaceSelected), ["SurfaceCloseHover"] = nameof(ThemePalette.SurfaceHover),
        ["TextPrimary"] = nameof(ThemePalette.TextPrimary), ["TextSecondary"] = nameof(ThemePalette.TextSecondary),
        ["TextMuted"] = nameof(ThemePalette.TextMuted), ["TextTertiary"] = nameof(ThemePalette.TextSecondary),
        ["TextModel"] = nameof(ThemePalette.TextPrimary), ["TextTool"] = nameof(ThemePalette.TextSecondary),
        ["TextLight"] = nameof(ThemePalette.TextPrimary), ["TextAccent"] = nameof(ThemePalette.Accent),
        ["TextPlaceholder"] = nameof(ThemePalette.TextMuted), ["TextKeyboard"] = nameof(ThemePalette.TextMuted),
        ["BorderWindow"] = nameof(ThemePalette.Border), ["BorderSubtle"] = nameof(ThemePalette.Border),
        ["BorderTab"] = nameof(ThemePalette.Border), ["BorderModel"] = nameof(ThemePalette.Border),
        ["BorderTool"] = nameof(ThemePalette.Border), ["BorderGuide"] = nameof(ThemePalette.Border),
        ["Accent"] = nameof(ThemePalette.Accent), ["AccentOpenFile"] = nameof(ThemePalette.Accent),
        ["Success"] = nameof(ThemePalette.Success), ["SuccessBorder"] = nameof(ThemePalette.Success),
        ["Warning"] = nameof(ThemePalette.Warning),
        ["Danger"] = nameof(ThemePalette.Danger), ["DangerHover"] = nameof(ThemePalette.Danger),
        ["TabInactiveBg"] = nameof(ThemePalette.Surface), ["TabBorder"] = nameof(ThemePalette.Border),
        ["TabHoverBg"] = nameof(ThemePalette.SurfaceHover), ["SelectionUser"] = nameof(ThemePalette.SelectionUser),
        ["SelectionAssistant"] = nameof(ThemePalette.SelectionAssistant), ["HighlightSubtle"] = nameof(ThemePalette.HighlightSubtle),
        ["Highlight"] = nameof(ThemePalette.Highlight),
        ["MenuFlyoutPresenterBackground"] = nameof(ThemePalette.SurfaceElevated),
        ["MenuFlyoutPresenterBorderBrush"] = nameof(ThemePalette.Border),
        ["MenuFlyoutItemForeground"] = nameof(ThemePalette.TextPrimary),
        ["MenuFlyoutItemBackgroundPointerOver"] = nameof(ThemePalette.SurfaceHover),
        ["MenuFlyoutItemForegroundPointerOver"] = nameof(ThemePalette.TextPrimary),
        ["MenuFlyoutItemBackgroundPressed"] = nameof(ThemePalette.SurfaceSelected),
        ["MenuFlyoutItemForegroundPressed"] = nameof(ThemePalette.TextPrimary),
        ["MenuFlyoutItemKeyboardAcceleratorTextForeground"] = nameof(ThemePalette.TextMuted),
        ["MenuFlyoutItemKeyboardAcceleratorTextForegroundPointerOver"] = nameof(ThemePalette.TextSecondary),
        ["MenuFlyoutSubItemChevron"] = nameof(ThemePalette.TextSecondary),
        ["MenuFlyoutSubItemChevronPointerOver"] = nameof(ThemePalette.TextPrimary)
    };

    private static readonly Dictionary<string, string> SyntaxAliases = new(StringComparer.Ordinal)
    {
        ["CodeComment"] = nameof(SyntaxPalette.Comments), ["CodeType"] = nameof(SyntaxPalette.Types),
        ["CodeFunc"] = nameof(SyntaxPalette.Signatures), ["CodeBraces"] = nameof(SyntaxPalette.Keywords),
        ["CodeCall"] = nameof(SyntaxPalette.FunctionCalls), ["CodeRegister"] = nameof(SyntaxPalette.Variables),
        ["CodeImmediate"] = nameof(SyntaxPalette.Numbers), ["CodeAddress"] = nameof(SyntaxPalette.Default),
        ["CodeLabel"] = nameof(SyntaxPalette.Labels), ["CodeBranch"] = nameof(SyntaxPalette.Keywords),
        ["CodeDim"] = nameof(SyntaxPalette.Comments), ["CodeInline"] = nameof(SyntaxPalette.Default)
    };

    private static readonly ThemeDefinition DefaultTheme = new("github-dark", "GitHub Dark");

    public static ThemeDefinition UiTheme { get; private set; } = DefaultTheme;
    public static ThemeDefinition SyntaxTheme { get; private set; } = DefaultTheme;
    public static ThemeDefinition Current => SyntaxTheme;
    public static event Action? ThemeChanged;
    public static event Action? UiThemeChanged;
    public static event Action? SyntaxThemeChanged;

    public static void Initialize(ThemeDefinition uiTheme, ThemeDefinition syntaxTheme)
    {
        UiTheme = uiTheme;
        SyntaxTheme = syntaxTheme;
        ApplyPalette(uiTheme.Colors);
        ApplySyntax(syntaxTheme.Syntax);
    }

    public static void SetUiTheme(ThemeDefinition theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (ReferenceEquals(UiTheme, theme))
            return;

        UiTheme = theme;
        ApplyPalette(theme.Colors);
        UiThemeChanged?.Invoke();
        ThemeChanged?.Invoke();
    }

    public static void SetSyntaxTheme(ThemeDefinition theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (ReferenceEquals(SyntaxTheme, theme))
            return;

        SyntaxTheme = theme;
        ApplySyntax(theme.Syntax);
        SyntaxThemeChanged?.Invoke();
        ThemeChanged?.Invoke();
    }

    public static void SetTheme(ThemeDefinition theme)
    {
        SetUiTheme(theme);
        SetSyntaxTheme(theme);
    }

    private static void ApplyPalette(ThemePalette palette)
    {
        if (Application.Current is null)
            return;

        foreach (var (resourceKey, propertyName) in PaletteAliases)
            ApplyBrush(resourceKey, typeof(ThemePalette), propertyName, palette);

        Application.Current.Resources["IconColor"] = Color.Parse(palette.TextPrimary);
    }

    private static void ApplySyntax(SyntaxPalette palette)
    {
        if (Application.Current is null)
            return;

        foreach (var (resourceKey, propertyName) in SyntaxAliases)
            ApplyBrush(resourceKey, typeof(SyntaxPalette), propertyName, palette);
    }

    private static void ApplyBrush(string resourceKey, Type paletteType, string propertyName, object palette)
    {
        if (Application.Current is null ||
            !Application.Current.TryGetResource(resourceKey, ThemeVariant.Default, out var resource) ||
            resource is not SolidColorBrush brush)
            return;

        var color = (string)paletteType.GetProperty(propertyName)!.GetValue(palette)!;
        brush.Color = Color.Parse(color);
    }
}
