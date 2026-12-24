using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Avalonia.Utilities;

namespace RevZ.Theme;

/// <summary>Produces theme color runs independently of the code editor's rendering.</summary>
public sealed class DecompilerColorizer
{
    private IBrush[] _colors = [];
    private readonly Dictionary<string, IBrush> _brushes = [];

    public IReadOnlyList<ValueSpan<IBrush>> Colorize(string source)
    {
        _colors = new IBrush[source.Length];
        Array.Fill(_colors, UiBrushes.Get("TextPrimary"));
        var start = 0;
        while (start < source.Length)
        {
            var newline = source.AsSpan(start).IndexOfAny('\r', '\n');
            var end = newline < 0 ? source.Length : start + newline;
            ColorizeLine(start, source[start..end]);
            start = end + 1;
            if (end < source.Length && source[end] == '\r' && start < source.Length && source[start] == '\n')
                start++;
        }
        var spans = new List<ValueSpan<IBrush>>();
        for (var index = 0; index < _colors.Length;)
        {
            var first = index++;
            while (index < _colors.Length && ReferenceEquals(_colors[first], _colors[index])) index++;
            spans.Add(new ValueSpan<IBrush>(first, index - first, _colors[first]));
        }
        return spans;
    }

    private void ColorizeLine(int lineStart, string text)
    {
        var theme = ThemeManager.Current;
        // Default foreground
        Match(lineStart, text,
            "([a-zA-Z0-9_]*)",
            theme.Default);

        // Segments
        Match(lineStart, text,
            "(fs|gs|cs|ss|ds|es|__stack_chk_guard)",
            theme.Segments,
            groupIndex: 0);

        // Variable declarations
        Match(lineStart, text,
            @"\b(?:undefined|stdin|stdout|stderr|int|void|char|short|long|float|double|unsigned|signed|bool|uint\d+_t|int\d+_t|size_t|uintptr_t)\s+([a-zA-Z_][a-zA-Z0-9_]*)\b",
            theme.Variables,
            groupIndex: 1);
        
        // Variable assignments
        Match(lineStart, text,
            @"\b([a-zA-Z_][a-zA-Z0-9_]*)\b\s*=",
            theme.Variables,
            groupIndex: 1);

        // Numbers
        Match(lineStart, text,
            @"\b(0x[0-9a-fA-F]+|\d+)\b",
            theme.Numbers);

        // Labels
        Match(lineStart, text,
            @"\b(LABEL_[a-zA-Z0-9_]+)\b",
            theme.Labels);

        // Function signatures
        Match(lineStart, text,
            @"^\s*[a-zA-Z_][a-zA-Z0-9_\s\*]*\s+([a-zA-Z_][a-zA-Z0-9_]*)\s*\([^)]*\)",
            theme.Signatures,
            groupIndex: 1);

        // Function calls
        Match(lineStart, text,
            @"\b([a-zA-Z_][a-zA-Z0-9_]*)\s*(?=\()",
            theme.FunctionCalls,
            groupIndex: 1);
        
        
        // Primitive types
        Match(lineStart, text,
            @"\b(const|undefined|stdin|stdout|stderr|int|void|char|short|long|float|double|unsigned|signed|bool|uint\d+_t|int\d+_t|size_t|uintptr_t)\b",
            theme.Types);
        
        // Keywords
        Match(lineStart, text,
            @"\b(true|false|return|if|else|for|while|do|goto|switch|case|default|break|continue|struct|enum|typedef|sizeof)\b",
            theme.Keywords);
        
        // Comments
        Match(lineStart, text,
            @"//.*|/\*[\s\S]*?\*/",
            theme.Comments);

        // Strings / chars
        Match(lineStart, text,
            @"""(\\""|[^""])*""|'(\\'|[^'])*'",
            theme.Strings);
    }

    private void Match(int lineStart, string text, string pattern, string hexColor, int groupIndex = 0)
    {
        if (!_brushes.TryGetValue(hexColor, out var brush))
            _brushes[hexColor] = brush = Brush.Parse(hexColor);
        foreach (Match match in Regex.Matches(text, pattern))
        {
            var group = match.Groups[groupIndex];
            if (group.Success && group.Length > 0)
                Array.Fill(_colors, brush, lineStart + group.Index, group.Length);
        }
    }
}
