using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Revbro.Core.IR;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.AST;

// TODO: when C# 15 will be released use a union
public abstract record Node();

public record Block(ImmutableArray<Node> Nodes) : Node;
public record Function(string Name, TypeInfo Type, ImmutableArray<(TypeInfo, string)> Parameters, CallingConvention CallConv, Block Body) : Node;
public record VarDecl(bool Constant, Node Value) : Node;
public record IfStmt(Node Condition, Block True, Block False) : Node;
public record Return(Node? Value) : Node;

public abstract record Literal() : Node;
public record StringLiteral(string String) : Literal;
public record CharLiteral(char Char) : Literal;
public record NumberLiteral(long Number) : Literal;
public record BooleanLiteral(bool Boolean) : Literal;

public class AST
{
    public List<Node> Nodes = [];
    public List<Node> RootNodes = [];

    private static void PrintIndent(string s, int indent)
    {
        var i = indent;
        while (i > 0)
        {
            Console.Write("  ");
            i--;
        }

        Console.WriteLine(s);
    }

    private static void PrintNode(Node n, int indent)
    {
        PrintIndent($"NODE: {n.GetType().Name}", indent);
        var i = indent + 1;

        switch (n)
        {
            case Function v:
                PrintIndent($"|> name: {v.Name}", i);
                PrintIndent($"|  type: {v.Type}", i);
                PrintIndent($"|  parameters {v.Parameters.Length}: {string.Join(", ", v.Parameters.Select(p => $"{p.Item1} {p.Item2}"))}", i);
                PrintIndent("|  body:", i);
                PrintNode(v.Body, i);
                break;
            case Block v:
                PrintIndent($"|> nodes {v.Nodes.Length}", i);
                foreach (var bn in v.Nodes)
                    PrintNode(bn, i);
                break;
            case IfStmt v:
                PrintIndent("|> condition:", i);
                PrintNode(v.Condition, i);
                PrintIndent("|  true branch:", i);
                PrintNode(v.True, i);
                PrintIndent("|  false branch:", i);
                PrintNode(v.False, i);
                break;
            case Return v:
                if (v.Value != null)
                {
                    PrintIndent("|> value:", i);
                    PrintNode(v.Value, i);
                }
                break;

            case StringLiteral l:
                PrintIndent($"\"{l.String}\"", i);
                break;
            case CharLiteral l:
                PrintIndent($"'{l.Char}'", i);
                break;
            case NumberLiteral l:
                PrintIndent($"{l.Number}", i);
                break;
            case BooleanLiteral l:
                PrintIndent($"{l.Boolean}", i);
                break;

            default:
                throw new NotImplementedException(n.ToString());
        }
    }

    public void Print()
    {
        foreach (var node in RootNodes)
            PrintNode(node, 0);
    }
}
