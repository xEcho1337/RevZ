using System.Text;

namespace Revbro.Core.Utils;

public static class TextEscaper
{
    public static string CharLiteral(char c, bool is_string)
    {
        return c switch
        {
            '\\' => @"\\",
            '"' => is_string ? "\\\"" : "\"",
            '\'' => is_string ? "'" : "\\'",
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",
            '\0' => "\\0",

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

