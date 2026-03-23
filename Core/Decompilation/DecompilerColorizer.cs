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

        // function calls: purple
        MatchKeywords(lineStart, text, @"\b[a-zA-Z_][a-zA-Z0-9_]*(?=\s*\()", "#d2a8ff");

        // a line that ends with name(...) and does not end with ';' is treated as a definition/signature: yellow
        MatchKeywords(lineStart, text, @"\b([a-zA-Z_][a-zA-Z0-9_]*)\s*\([^;{}]*\)\s*$", "#ffd257", groupIndex: 1);

        // keywords: red
        MatchKeywords(lineStart, text, @"\b(return|if|else|for|while|do|goto|switch|case|default|break|continue|struct|enum|typedef|sizeof)\b", "#ff7b72");
        
        // data types: blue
        MatchKeywords(lineStart, text, @"\b(int|void|char|short|long|float|double|unsigned|signed|bool|uint\d+_t|int\d+_t|size_t|uintptr_t)\b", "#79c0ff");
        
        // numbers: blue
        MatchKeywords(lineStart, text, @"\b(0x[0-9a-fA-F]+|\d+)\b", "#79c0ff");

        // strings and chars: light blue
        MatchKeywords(lineStart, text, @"""(\\""|[^""])*""|'(\\'|[^'])*'", "#a5d6ff");

        // comments: gray
        MatchKeywords(lineStart, text, @"//.*|/\*[\s\S]*?\*/", "#8b949e");
    }
    
    private void MatchKeywords(int lineStart, string text, string pattern, string hexColor, int groupIndex = 0)
    {
        foreach (Match m in Regex.Matches(text, pattern))
        {
            var g = m.Groups[groupIndex];
            ChangeLinePart(lineStart + g.Index, lineStart + g.Index + g.Length, element => {
                element.TextRunProperties.SetForegroundBrush(Brush.Parse(hexColor));
            });
        }
    }
}