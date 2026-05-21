namespace Revbro.Theme;

public struct Themes
{
    public static readonly DecompilerTheme GitHubDark = new()
    {
        Default = "#e6edf3",
        FunctionCalls = "#d2a8ff",
        Signatures = "#d2a8ff",
        Keywords = "#ff7b72",
        Types = "#79c0ff",
        Numbers = "#79c0ff",
        Strings = "#a5d6ff",
        Comments = "#7d8590",
        Labels = "#ffe8ab",
        Variables = "#e6edf3",
        Segments = "#ffb8f8"
    };

    public static readonly DecompilerTheme HelloKitty = new()
    {
        Default = "#ffffff",
        FunctionCalls = "#ff69b4",
        Signatures = "#ff69b4",

        Keywords = "#ffe8ab",
        Types = "#ffa8f1",
        Numbers = "#ffa8f1",
        Strings = "#ffa5cb",
        Comments = "#7d8590",
        Labels = "#d569ff",
        Variables = "#ffffff",
        Segments = "#ff7b72"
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