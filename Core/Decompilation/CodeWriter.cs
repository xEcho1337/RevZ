using System;

namespace Disassembler.Core.Decompilation;

public class CodeWriter
{
    private int _indent = 0;
    private string _text = string.Empty;
    public string Text => _text;
    
    public void WriteLine(string line)
    {
        Write(line + Environment.NewLine);
    }

    public void Write(string text)
    {
        _text += new string(' ', _indent * 4) + text;
    }
    
    public void OpenBracket()
    {
        WriteLine("{");
        Indent();
    }

    public void CloseBracket()
    {
        Unindent();
        WriteLine("}");
    }
    
    public void Indent()
    {
        _indent++;
    }

    public void Unindent()
    {
        _indent--;
    }
}