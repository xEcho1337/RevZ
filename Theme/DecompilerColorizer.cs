namespace Revbro.Theme;

using AvaloniaEdit.Rendering;
using AvaloniaEdit.Document;
using Avalonia.Media;
using System.Text.RegularExpressions;

public class DecompilerColorizer : DocumentColorizingTransformer
{
    private DecompilerTheme Theme => ThemeManager.Current;
    
    protected override void ColorizeLine(DocumentLine line)
    {
        var lineStart = line.Offset;
        var text = CurrentContext.Document.GetText(line);

        // Default foreground
        Match(lineStart, text,
            "([a-zA-Z0-9_]*)",
            Theme.Default);
        // Comments
        Match(lineStart, text,
            @"//.*|/\*[\s\S]*?\*/",
            Theme.Comments);

        // Segments
        Match(lineStart, text,
            "(fs|gs|cs|ss|ds|es)",
            Theme.Segments,
            groupIndex: 0);

        // Variable declarations
        Match(lineStart, text,
            @"\b(?:undefined|stdin|stdout|stderr|int|void|char|short|long|float|double|unsigned|signed|bool|uint\d+_t|int\d+_t|size_t|uintptr_t)\s+([a-zA-Z_][a-zA-Z0-9_]*)\b",
            Theme.Variables,
            groupIndex: 1);
        
        // Variable assignments
        Match(lineStart, text,
            @"\b([a-zA-Z_][a-zA-Z0-9_]*)\b\s*=",
            Theme.Variables,
            groupIndex: 1);

        // Numbers
        Match(lineStart, text,
            @"\b(0x[0-9a-fA-F]+|\d+)\b",
            Theme.Numbers);

        // Labels
        Match(lineStart, text,
            @"\b(LABEL_[a-zA-Z0-9_]+)\b",
            Theme.Labels);

        // Function signatures
        Match(lineStart, text,
            @"^\s*[a-zA-Z_][a-zA-Z0-9_\s\*]*\s+([a-zA-Z_][a-zA-Z0-9_]*)\s*\([^)]*\)",
            Theme.Signatures,
            groupIndex: 1);

        // Function calls
        Match(lineStart, text,
            @"\b([a-zA-Z_][a-zA-Z0-9_]*)\s*(?=\()",
            Theme.FunctionCalls,
            groupIndex: 1);
        
        
        // Primitive types
        Match(lineStart, text,
            @"\b(undefined|stdin|stdout|stderr|int|void|char|short|long|float|double|unsigned|signed|bool|uint\d+_t|int\d+_t|size_t|uintptr_t)\b",
            Theme.Types);
        
        // Keywords
        Match(lineStart, text,
            @"\b(return|if|else|for|while|do|goto|switch|case|default|break|continue|struct|enum|typedef|sizeof)\b",
            Theme.Keywords);
        
        // Strings / chars
        Match(lineStart, text,
            @"""(\\""|[^""])*""|'(\\'|[^'])*'",
            Theme.Strings);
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