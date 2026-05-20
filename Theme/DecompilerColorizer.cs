namespace Revbrrr.Theme;

using AvaloniaEdit.Rendering;
using AvaloniaEdit.Document;
using Avalonia.Media;
using System.Text.RegularExpressions;

public class DecompilerColorizer : DocumentColorizingTransformer
{
    private readonly DecompilerTheme _theme = Themes.Ocean;
    
    protected override void ColorizeLine(DocumentLine line)
    {
        var lineStart = line.Offset;
        var lineEnd = line.EndOffset;

        var text = CurrentContext.Document.GetText(line);

        // Default foreground
        ChangeLinePart(lineStart, lineEnd, element =>
        {
            element.TextRunProperties.SetForegroundBrush(
                Brush.Parse(_theme.Default));
        });

        // Comments
        Match(lineStart, text,
            @"//.*|/\*[\s\S]*?\*/",
            _theme.Comments);

        // Strings / chars
        Match(lineStart, text,
            @"""(\\""|[^""])*""|'(\\'|[^'])*'",
            _theme.Strings);

        // Keywords
        Match(lineStart, text,
            @"\b(return|if|else|for|while|do|goto|switch|case|default|break|continue|struct|enum|typedef|sizeof)\b",
            _theme.Keywords);

        // Primitive types
        Match(lineStart, text,
            @"\b(int|void|char|short|long|float|double|unsigned|signed|bool|uint\d+_t|int\d+_t|size_t|uintptr_t)\b",
            _theme.Types);
        
        // Variable declarations
        Match(lineStart, text,
            @"\b(?:int|void|char|short|long|float|double|unsigned|signed|bool|uint\d+_t|int\d+_t|size_t|uintptr_t)\s+([a-zA-Z_][a-zA-Z0-9_]*)\b",
            _theme.Variables,
            groupIndex: 1);
        
        // Variable assignments
        Match(lineStart, text,
            @"\b([a-zA-Z_][a-zA-Z0-9_]*)\b\s*=",
            _theme.Variables,
            groupIndex: 1);

        // Numbers
        Match(lineStart, text,
            @"\b(0x[0-9a-fA-F]+|\d+)\b",
            _theme.Numbers);

        // Labels
        Match(lineStart, text,
            @"\b(LABEL_[a-zA-Z0-9_]+)\b",
            _theme.Labels);

        // Function signatures
        Match(lineStart, text,
            @"^\s*[a-zA-Z_][a-zA-Z0-9_\s\*]*\s+([a-zA-Z_][a-zA-Z0-9_]*)\s*\([^)]*\)",
            _theme.Signatures,
            groupIndex: 1);

        // Function calls
        Match(lineStart, text,
            @"\b([a-zA-Z_][a-zA-Z0-9_]*)\s*(?=\()",
            _theme.FunctionCalls,
            groupIndex: 1);
        
        // Segments
        Match(lineStart, text,
            @"(fs|gs|cs|ss|ds|es)",
            _theme.Segments,
            groupIndex: 0);
    }
    
    private void Match(int lineStart, string text, string pattern, string hexColor, int groupIndex = 0) 
    {
        foreach (Match match in Regex.Matches(text, pattern))
        {
            var group = match.Groups[groupIndex];

            if (!group.Success || group.Length == 0)
                continue;

            var start = lineStart + group.Index;
            var end = start + group.Length;

            ChangeLinePart(start, end, element =>
            {
                element.TextRunProperties.SetForegroundBrush(
                    Brush.Parse(hexColor));
            });
        }
    }
}