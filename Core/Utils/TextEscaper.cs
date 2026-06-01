using System.Text;

namespace Revbro.Core.Utils;

public static class TextEscaper
{
    public static string CharLiteral(byte c, bool is_string)
    {
        return c switch
        {
            (byte)'\\' => @"\\",
            (byte)'"' => is_string ? "\\\"" : "\"",
            (byte)'\'' => is_string ? "'" : "\\'",
            (byte)'\n' => "\\n",
            (byte)'\r' => "\\r",
            (byte)'\t' => "\\t",
            (byte)'\0' => "\\0",

            _ => c.ToString(),
        };
    }

    public static string StringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
            sb.Append(CharLiteral((byte)c, true));

        return sb.ToString();
    }
}

