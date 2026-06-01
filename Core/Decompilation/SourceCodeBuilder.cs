using System;
using System.Linq;
using System.Text;
using Revbro.Core.AST;

namespace Revbro.Core.Decompilation;

public class SourceCodeBuilder
{
    private readonly StringBuilder _buf = new();

    private static string EscapeCharLiteral(byte c, bool is_string)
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

    private static string EscapeStringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
            sb.Append(EscapeCharLiteral((byte)c, true));

        return sb.ToString();
    }

    private void Write(string text, int indent)
    {
        _buf.Append(new string(' ', indent * 4));
        _buf.Append(text);
    }

    private void WriteLine(string text, int indent)
    {
        Write(text + '\n', indent);
    }

    private void WriteLine(char c, int indent)
    {
        Write(c.ToString() + '\n', indent);
    }

    private void Print(Node node, int indent, bool inline)
    {
        var i = inline ? 0 : indent;

        switch (node)
        {
            case Block v:
                WriteLine('{', i);
                foreach (var n in v.Nodes)
                    Print(n, indent + 1, false);
                WriteLine('}', i);
                break;
            case AST.Function v:
                Write($"{v.Symbol.Type} {v.Symbol.Name}({string.Join(", ", v.Parameters.Select(p => $"{p.Item1} {p.Item2}"))}) ", i);
                Print(v.Body, i, false);
                break;

            case Identifier v:
                Write(v.Symbol.Name, i);
                break;

            case Condition v:
                Print(v.LHS, i, false);
                Write($" {IR.Comparison.GetOpChars(v.Op)} ", 0);
                Print(v.RHS, i, true);
                break;
            case BinaryOperation v:
                Print(v.LHS, i, false);
                Write($" {IR.BinaryOperation.GetOpChars(v.Op)} ", 0);
                Print(v.RHS, i, true);
                break;

            case VarDecl v:
                Write($"{(v.Constant ? "const " : "")}{v.Symbol.Type} {v.Symbol.Name} = ", i);
                Print(v.Value, i, true);
                WriteLine(';', 0);
                break;
            case Assign v:
                Print(v.LHS, i, false);
                Write(" = ", 0);
                Print(v.RHS, i, true);
                WriteLine(";", 0);
                break;

            case IfStmt v:
                Write("if (", i);
                Print(v.Condition, i, true);
                WriteLine(") ", 0);
                if (v.True is Identifier)
                {
                    Write("goto ", i + 1);
                    Print(v.True, i + 1, true);
                    WriteLine(";", 0);
                }
                else
                {
                    Print(v.True, i + 1, false);
                }

                if (v.False != null)
                {
                    WriteLine("else ", i);
                    if (v.False is Identifier)
                    {
                        Write("goto ", i + 1);
                        Print(v.False, i + 1, true);
                        WriteLine(";", 0);
                    }
                    else
                    {
                        Print(v.False, i + 1, false);
                    }
                }
                break;

            case CallFunction v:
                if (v.Symbol != null)
                {
                    WriteLine($"{v.Symbol.Name}();", i);
                }
                else
                {
                    Print(v.Node, i, false);
                    WriteLine("();", 0);
                }
                break;
            case Return v:
                if (v.Value != null)
                {
                    Write("return ", i);
                    Print(v.Value, i, true);
                    WriteLine(";", 0);
                }
                else
                {
                    WriteLine("return;", i);
                }
                break;

            case Label v:
                WriteLine($"{v.Symbol.Name}:", 0 /* function base indentation */);
                break;
            case Goto v:
                Write("goto ", i);
                Print(v.Node, i, true);
                WriteLine(";", 0);
                break;

            case MemAddress v:
                if (v.Value is NumberLiteral l)
                {
                    Write($"*0x{l.Number:X}", i);
                    break;
                }
                Print(v.Value, i, inline);
                break;

            case StringLiteral v:
                Write(EscapeStringLiteral(v.String), i);
                break;
            case CharLiteral v:
                Write(EscapeCharLiteral(v.Char, false), i);
                break;
            case NumberLiteral v:
                if (v.Number > 1024)
                    Write($"0x{v.Number:X}", i);
                else
                    Write($"{v.Number}", i);
                break;
            case BooleanLiteral v:
                Write($"{v.Boolean}", i);
                break;

            default:
                throw new NotImplementedException($"{node.GetType().Name}");
        }
    }

    public string Build(AST.AST ast)
    {
        foreach (var node in ast.RootNodes)
            Print(node, 0, false);

        return _buf.ToString();
    }
}
