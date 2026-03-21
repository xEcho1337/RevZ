using System.Collections.Generic;

namespace Disassembler.Core.Decompilation;

public sealed class CodeWriter
{
    private readonly List<string> _lines = [];
    private int _indent;
    private const int IndentSize = 4;

    public void WriteLine(string line)
    {
        _lines.Add($"{new string(' ', _indent * IndentSize)}{line}");
    }

    public void OpenBlock()
    {
        WriteLine("{");
        _indent++;
    }

    public void CloseBlock()
    {
        _indent--;
        WriteLine("}");
    }

    public void Indent()
    {
        _indent++;
    }

    public void Unindent()
    {
        if (_indent > 0)
            _indent--;
    }

    public override string ToString()
    {
        return string.Join("\n", _lines);
    }
}
