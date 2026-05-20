namespace Revbrrr.Theme;

public struct Themes
{
    public static readonly DecompilerTheme GitHubDark = new()
    {
        Default = "#E6EDF3",
        FunctionCalls = "#D2A8FF",
        Signatures = "#D2A8FF",
        Keywords = "#FF7B72",
        Types = "#79C0FF",
        Numbers = "#79C0FF",
        Strings = "#A5D6FF",
        Comments = "#8B949E",
        Labels = "#E3B341",
        Variables = "#FFA657",
        Segments = "#ffb8f8"
    };
    
    public static readonly DecompilerTheme VsCodeDark = new()
    {
        Default = "#d4d4d4",
        FunctionCalls = "#dcdcaa",
        Signatures = "#dcdcaa",

        Keywords = "#569cd6",
        Types = "#4ec9b0",
        Numbers = "#b5cea8",
        Strings = "#ce9178",
        Comments = "#6a9955",
        Labels = "#c586c0",
        Variables = "#9CDCFE",
        Segments = "#ffb8f8"
    };
    
    public static readonly DecompilerTheme Ocean = new()
    {
        Default = "#b8deff",
        FunctionCalls = "#5acca6",
        Signatures = "#5acca6",

        Keywords = "#ff7b72",
        Types = "#79c0ff",
        Numbers = "#79c0ff",
        Strings = "#a5d6ff",
        Comments = "#7d8590",
        Labels = "#ffe8ab",
        Variables = "#b8deff",
        Segments = "#ffb8f8"
    };
}

public sealed class DecompilerTheme
{
    public required string Default { get; init; }
    public required string FunctionCalls { get; init; }
    public required string Signatures { get; init; }
    public required string Keywords { get; init; }
    public required string Types { get; init; }
    public required string Numbers { get; init; }
    public required string Strings { get; init; }
    public required string Comments { get; init; }
    public required string Labels { get; init; }
    public required string Variables { get; init; }
    public required string Segments { get; init; }
}