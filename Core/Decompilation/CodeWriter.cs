using System;
using System.Text;

namespace Revbro.Core.Decompilation;

public class CodeWriter
{
    private int _indent = 0;
    private readonly StringBuilder _buffer = new();
    public string Text => _buffer.ToString();
    
    public void WriteLine(string line)
    {
        Write(line + Environment.NewLine);
    }
    
    public void Write(string text)
    {
        var tab = new string(' ', _indent * 4);
        _buffer.Append(tab);
        _buffer.Append(text);
    }

    public void WriteRaw(string text)
    {
        _buffer.Append(text);
    }

    public void OpenBracket(string preText)
    {
        WriteLine(preText + " {");
        Indent();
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
