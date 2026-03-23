namespace Disassembler.Core.Decompilation;

public class CodeWriter
{
    private int _indent = 0;
    private string _text = string.Empty;
    public string Text => _text;
    
    public void WriteLine(string line)
    {
        _text += new string(' ', _indent * 4) + line + "\n";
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