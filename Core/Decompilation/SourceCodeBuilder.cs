using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using RevZ.Core.AST;
using RevZ.Core.IR;
using RevZ.Core.Utils;
using BinaryOperation = RevZ.Core.IR.BinaryOperation;
using Return = RevZ.Core.AST.Return;
using Unreachable = RevZ.Core.AST.Unreachable;

namespace RevZ.Core.Decompilation;

public class SourceCodeBuilderSettings
{
    public bool PreferStdintTypes { get; init; }
    public bool InvertConditionals { get; init; }
    public IReadOnlyDictionary<string, string>? StackRenames { get; init; }
}

public class SourceCodeBuilder
{
    public SourceCodeBuilderSettings Settings { get; init; } = new();

    public required ImmutableArray<string?> CIntTypes { get; init; }

    private readonly StringBuilder _buf = new();

    private string RenameStackName(string name)
        => Settings.StackRenames is not null && Settings.StackRenames.TryGetValue(name, out var replacement)
            ? replacement
            : name;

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

    private void PrintConditionOperand(Node node, int indent)
    {
        if (node is AST.BinaryOperation)
        {
            Write("(", 0);
            Print(node, indent, true);
            Write(")", 0);
            return;
        }

        Print(node, indent, true);
    }

    private string Stringify(TypeInfo type)
    {
        switch (type)
        {
            case UnknownType v:
                return $"_unknown{v.Size * 8}{(Settings.PreferStdintTypes ? "_t" : "")}";
            case VoidType:
                return "void";
            case IntType v:
                if (Settings.PreferStdintTypes)
                {
                    if (v.Signed != null)
                        return $"{(v.Signed.Value ? "" : "u")}int{v.Size * 8}_t";
                    return $"number{v.Size * 8}_t";
                }

                if (v.Signed != null)
                    return $"{(v.Signed.Value ? "" : "unsigned ") + CIntTypes[v.Size]}";
                
                return $"@{CIntTypes[v.Size]}";
            case BooleanType:
                return "bool";
            case PointerType v:
                return $"{Stringify(v.Inner)}*";

            default:
                throw new NotImplementedException();
        }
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
                Write($"{Stringify(v.Symbol.Type)} {v.Symbol.Name}({string.Join(", ", v.Parameters.Select(p => $"{Stringify(p.Item1)} {p.Item2}"))}) ", i);
                PrintFunctionBody(v.Body, i);
                break;

            case Identifier v:
                Write(v.Symbol.Name, i);
                break;

            case Condition v:
                PrintConditionOperand(v.Lhs, i);
                Write($" {Comparison.GetOpChars(v.Op)} ", 0);
                PrintConditionOperand(v.Rhs, i);
                break;
            case AST.BinaryOperation v:
                if (StackSlot.TryGetName(v, out var stackName))
                {
                    Write(RenameStackName(stackName), i);
                    break;
                }

                Print(v.Lhs, i, false);

                if (v.Rhs is NumberLiteral { Number: < 0 } negative
                    && (v.Op == BinaryOperation.Operator.Add || v.Op == BinaryOperation.Operator.Sub))
                {
                    var op = v.Op == BinaryOperation.Operator.Add
                        ? BinaryOperation.Operator.Sub
                        : BinaryOperation.Operator.Add;

                    Write($" {BinaryOperation.GetOpChars(op)} ", 0);
                    Write(FormatMagnitude(negative.Number), 0);
                }
                else
                {
                    Write($" {BinaryOperation.GetOpChars(v.Op)} ", 0);
                    Print(v.Rhs, i, true);
                }
                break;

            case VarDecl v:
                Write($"{(v.Constant ? "const " : "")}{Stringify(v.Symbol.Type)} {v.Symbol.Name} = ", i);
                Print(v.Value, i, true);
                WriteLine(';', 0);
                break;
            case Assign v:
                Print(v.Lhs, i, false);
                Write(" = ", 0);
                Print(v.Rhs, i, true);
                WriteLine(";", 0);
                break;

            case IfStmt v:
                if (Settings.InvertConditionals
                    && v.False != null
                    && EndsControlFlow(v.False)
                    && !EndsControlFlow(v.True))
                {
                    Write("if (", i);
                    Print(ConditionSimplification.SimplifyCondition(new LogicalNot(v.Condition)), i, true);
                    Write(") ", 0);
                    PrintConditionalBody(v.False, i);
                    PrintBodyWithoutBraces(v.True, i);
                    break;
                }

                Write("if (", i);
                var condition = v.Condition;

                // Converts if (a & a == b) to if (a == b)
                if (v.Condition is Condition sameCond 
                    && sameCond.Lhs is RevZ.Core.AST.BinaryOperation { Op: BinaryOperation.Operator.And } binaryOp
                    && binaryOp.Rhs == binaryOp.Lhs)
                {
                    condition = new Condition(sameCond.Op, binaryOp.Lhs, sameCond.Rhs);
                }

                condition = ConditionSimplification.SimplifyCondition(condition);
                
                Print(condition, i, true);
                Write(") ", 0);
                PrintConditionalBody(v.True, i);

                if (v.False != null)
                {
                    Write("else ", i);
                    PrintConditionalBody(v.False, i);
                }
                break;

            case WhileStmt v:
                Write("while (", i);
                if (v.Condition != null)
                    Print(v.Condition, i, true);
                else
                    Write("1", 0);
                Write(") ", 0);
                WriteLine('{', 0);
                foreach (var bodyNode in v.Body.Nodes)
                    Print(bodyNode, i + 1, false);
                WriteLine('}', i);
                break;

            case BreakStmt:
                WriteLine("break;", i);
                break;

            case LogicalNot v:
                Write("!", i);
                if (v.Value is Identifier)
                {
                    Print(v.Value, i, true);
                }
                else
                {
                    Write("(", 0);
                    Print(v.Value, i, true);
                    Write(")", 0);
                }
                break;

            case CallFunction v:
                if (v.Result != null)
                    Write($"{Stringify(v.Result.Type)} {v.Result.Name} = ", i);

                if (v.Symbol != null)
                    Write(v.Symbol.Name, v.Result != null ? 0 : i);
                else
                    Print(v.Node!, i, v.Result != null);

                Write("(", 0);

                for (var argIdx = 0; argIdx < v.Arguments.Length; argIdx++)
                {
                    if (argIdx > 0)
                        Write(", ", 0);

                    Print(v.Arguments[argIdx], i, true);
                }

                if (inline)
                    Write(")", 0);
                else
                    WriteLine(");", 0);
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
            case Unreachable:
                WriteLine("__unreachable();", i);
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
                if (StackSlot.TryGetIndexedName(v.Value, out var indexedStackName, out var index))
                {
                    Write(RenameStackName(indexedStackName), i);
                    Write("[", 0);
                    Print(index, 0, true);
                    Write("]", 0);
                    break;
                }

                if (StackSlot.TryGetName(v.Value, out var memStackSlotName))
                {
                    Write(RenameStackName(memStackSlotName), i);
                    break;
                }

                Write("*", i);
                var needsParentheses = v.Value is not Identifier and not NumberLiteral;
                if (needsParentheses)
                    Write("(", 0);
                Print(v.Value, 0, true);
                if (needsParentheses)
                    Write(")", 0);
                break;

            case SegmentMemory v:
                if (v.Segment == "fs" && v.Address is NumberLiteral { Number: 0x28 })
                {
                    Write("__stack_chk_guard", i);
                    break;
                }

                Write($"__segment_{v.Segment}[", i);
                Print(v.Address, 0, true);
                Write("]", 0);
                break;

            case StackSlot v:
                if (StackSlot.TryGetIndexedName(v.Address, out var indexedStackSlotName, out var stackIndex))
                {
                    Write(RenameStackName(indexedStackSlotName), i);
                    Write("[", 0);
                    Print(stackIndex, 0, true);
                    Write("]", 0);
                    break;
                }

                if (StackSlot.TryGetName(v.Address, out var stackSlotName))
                    Write(RenameStackName(stackSlotName), i);
                else
                    Print(v.Address, i, inline);
                break;

            case StringLiteral v:
                Write($"\"{TextEscaper.StringLiteral(v.String)}\"", i);
                break;
            case CharLiteral v:
                Write($"'{TextEscaper.CharLiteral((char)v.Char, false)}'", i);
                break;
            case NumberLiteral v:
                Write(FormatNumber(v.Number), i);
                break;
            case BooleanLiteral v:
                Write($"{v.Boolean}", i);
                break;

            default:
                throw new NotImplementedException($"{node.GetType().Name}");
        }
    }

    private void PrintFunctionBody(Block body, int indent)
    {
        WriteLine('{', indent);

        var lastNode = body.Nodes.Length - 1;
        if (lastNode >= 0 && body.Nodes[lastNode] is Return { Value: null })
            lastNode--;

        for (var index = 0; index <= lastNode; index++)
            Print(body.Nodes[index], indent + 1, false);

        WriteLine('}', indent);
    }

    private void PrintBodyWithoutBraces(Node node, int indent)
    {
        if (node is Block block)
        {
            foreach (var child in block.Nodes)
                Print(child, indent, false);
            return;
        }

        Print(node, indent, false);
    }

    private static bool EndsControlFlow(Node node)
        => node switch
        {
            Block block => block.Nodes.Length > 0 && EndsControlFlow(block.Nodes[^1]),
            Return or Unreachable or Goto or BreakStmt => true,
            IfStmt v => EndsControlFlow(v.True)
                && v.False != null
                && EndsControlFlow(v.False),
            CallFunction call => call.Symbol?.Name is "__stack_chk_fail" or "abort" or "exit" or "_exit" or "__assert_fail",
            _ => false,
        };

    private void PrintConditionalBody(Node node, int indent)
    {
        if (node is BreakStmt)
        {
            WriteLine("break;", 0);
            return;
        }

        if (node is Block block)
        {
            WriteLine("{", 0);
            foreach (var child in block.Nodes)
                Print(child, indent + 1, false);
            WriteLine("}", indent);
            return;
        }

        WriteLine("", 0);

        if (node is Identifier)
        {
            Write("goto ", indent + 1);
            Print(node, indent + 1, true);
            WriteLine(";", 0);
            return;
        }

        Print(node, indent + 1, false);
    }

    public string Build(Ast ast)
    {
        foreach (var node in ast.RootNodes)
            Print(node, 0, false);

        return _buf.ToString();
    }

    public string Build(Node node)
    {
        Print(node, 0, false);
        return _buf.ToString();
    }

    private static ulong Magnitude(long number)
        => unchecked((ulong)(-(number + 1)) + 1);

    private static string FormatMagnitude(long number)
        => $"0x{Magnitude(number):X}";

    private static string FormatNumber(long number)
        => number < 0 ? $"-{FormatMagnitude(number)}" : $"0x{(ulong)number:X}";
}
