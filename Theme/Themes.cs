using System.Collections.Generic;

namespace RevZ.Theme;

public static class Themes
{
    public static IReadOnlyList<ThemeDefinition> All { get; private set; } = [];

    internal static void ReplaceAll(IEnumerable<ThemeDefinition> themes)
        => All = [.. themes];
}

public sealed class ThemeDefinition(string id, string name)
{
    public string Id { get; init; } = id;
    public string Name { get; init; } = name;
    public ThemePalette Colors { get; init; } = new();
    public SyntaxPalette Syntax { get; init; } = new();

    public string Default => Syntax.Default;
    public string FunctionCalls => Syntax.FunctionCalls;
    public string Signatures => Syntax.Signatures;
    public string Keywords => Syntax.Keywords;
    public string Types => Syntax.Types;
    public string Numbers => Syntax.Numbers;
    public string Strings => Syntax.Strings;
    public string Comments => Syntax.Comments;
    public string Labels => Syntax.Labels;
    public string Variables => Syntax.Variables;
    public string Segments => Syntax.Segments;
}

public sealed class ThemePalette
{
    private string? _icons;

    public string Background { get; set; } = "#0D1117";
    public string Surface { get; set; } = "#161B22";
    public string SurfaceElevated { get; set; } = "#1C2128";
    public string SurfaceHover { get; set; } = "#252B35";
    public string SurfaceSelected { get; set; } = "#30363D";
    public string Border { get; set; } = "#30363D";
    public string TextPrimary { get; set; } = "#D4D4D4";
    public string TextSecondary { get; set; } = "#9A9A9A";
    public string TextMuted { get; set; } = "#6B7280";
    public string Icons
    {
        get => _icons ?? TextPrimary;
        set => _icons = value;
    }
    public string Accent { get; set; } = "#58A6FF";
    public string Success { get; set; } = "#3FB950";
    public string Warning { get; set; } = "#D29922";
    public string Danger { get; set; } = "#F85149";
    public string SelectionUser { get; set; } = "#55FFFFFF";
    public string SelectionAssistant { get; set; } = "#553B82F6";
    public string HighlightSubtle { get; set; } = "#14FFFFFF";
    public string Highlight { get; set; } = "#24FFFFFF";
}

public sealed class SyntaxPalette
{
    public string Default { get; set; } = "#E6EDF3";
    public string FunctionCalls { get; set; } = "#D2A8FF";
    public string Signatures { get; set; } = "#D2A8FF";
    public string Keywords { get; set; } = "#FF7B72";
    public string Types { get; set; } = "#79C0FF";
    public string Numbers { get; set; } = "#79C0FF";
    public string Strings { get; set; } = "#A5D6FF";
    public string Comments { get; set; } = "#7D8590";
    public string Labels { get; set; } = "#FFE8AB";
    public string Variables { get; set; } = "#E6EDF3";
    public string Segments { get; set; } = "#FFB8F8";
}
