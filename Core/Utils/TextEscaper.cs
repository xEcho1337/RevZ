using System.Text;

namespace Revbro.Core.Utils;

public static class TextEscaper
{
    public static string CharLiteral(char c, bool isString)
    {
        return c switch
        {
            '\\' => @"\\",
            '"' => isString ? "\\\"" : "\"",
            '\'' => isString ? "'" : "\\'",
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",
            '\0' => "\\0",
            _ when char.IsControl(c) => $"\\x{(int)c:X2}",

            _ => c.ToString(),
        };
    }

    public static string StringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
            sb.Append(CharLiteral(c, true));

        return sb.ToString();
    }
}

