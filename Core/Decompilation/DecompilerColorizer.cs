namespace Disassembler.Core.Decompilation;

using AvaloniaEdit.Rendering;
using AvaloniaEdit.Document;
using Avalonia.Media;
using System.Text.RegularExpressions;

public class DecompilerColorizer : DocumentColorizingTransformer
{
    protected override void ColorizeLine(DocumentLine line)
    {
        var lineStart = line.Offset;
        var text = CurrentContext.Document.GetText(line);

        // keywords: #ff7b72 (red)
        MatchKeywords(lineStart, text, @"\b(return|if|else|for|while|do|goto|switch|case|default|break|continue|struct|enum|typedef|sizeof)\b", "#ff7b72");
        
        // data types: #79c0ff (blue)
        MatchKeywords(lineStart, text, @"\b(int|void|char|short|long|float|double|unsigned|signed|bool|uint\d+_t|int\d+_t|size_t|uintptr_t)\b", "#79c0ff");
        
        // numbers: #79c0ff
        MatchKeywords(lineStart, text, @"\b(0x[0-9a-fA-F]+|\d+)\b", "#79c0ff");

        // strings and chars: #a5d6ff
        MatchKeywords(lineStart, text, @"""(\\""|[^""])*""|'(\\'|[^'])*'", "#a5d6ff");

        // function names: #d2a8ff (purple)
        MatchKeywords(lineStart, text, @"\b[a-zA-Z_][a-zA-Z0-9_]*(?=\s*\()", "#d2a8ff");

        // comments: #8b949e (gray)
        MatchKeywords(lineStart, text, @"//.*|/\*[\s\S]*?\*/", "#8b949e");
    }

    private void MatchKeywords(int lineStart, string text, string pattern, string hexColor)
    {
        foreach (Match m in Regex.Matches(text, pattern))
        {
            ChangeLinePart(lineStart + m.Index, lineStart + m.Index + m.Length, element => {
                element.TextRunProperties.SetForegroundBrush(Brush.Parse(hexColor));
            });
        }
    }
}