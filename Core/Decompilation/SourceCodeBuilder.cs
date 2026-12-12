using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using RevZ.Core.AST;
using RevZ.Core.AST.ASTBuilder.Steps;
using RevZ.Core.IR;
using RevZ.Core.Utils;
using BinaryOperation = RevZ.Core.IR.BinaryOperation;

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

    private void WriteBlankLine()
    {
        if (_buf.Length > 0 && _buf[^1] == '\n'
            && (_buf.Length < 2 || _buf[^2] != '\n'))
            _buf.Append('\n');
    }

    private void PrintConditionOperand(Node node, int indent)
    {
        if (node is AST.BinaryOperationNode)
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

    private void Print(
        Node node,
        int indent,
        bool inline,
        bool hasInstructionsBefore = false,
        bool hasInstructionsAfter = false)
    {
        var i = inline ? 0 : indent;

        switch (node)
        {
            case BlockNode v:
                WriteLine('{', i);
                PrintBlockNodes(v.Nodes, indent + 1);
                WriteLine('}', i);
                break;
            case FunctionNode v:
                Write($"{Stringify(v.Symbol.Type)} {v.Symbol.Name}({string.Join(", ", v.Parameters.Select(p => $"{Stringify(p.Item1)} {p.Item2}"))}) ", i);
                PrintFunctionBody(v.Body, i);
                break;

            case IdentifierNode { Symbol.Kind: SymbolKind.Label } v when !inline:
                WriteLine($"goto {v.Symbol.Name};", i);
                break;
            case IdentifierNode v:
                Write(v.Symbol.Name, i);
                break;

            case ConditionalExpressionNode v:
                Write("(", i);
                Print(v.Condition, 0, true);
                Write(" ? ", 0);
                Print(v.True, 0, true);
                Write(" : ", 0);
                Print(v.False, 0, true);
                Write(")", 0);
                break;
            case CastNode v:
                Write($"({Stringify(v.Type)})(", i);
                Print(v.Value, 0, true);
                Write(")", 0);
                break;
            case ConditionNode v:
                PrintConditionOperand(v.Lhs, i);
                Write($" {Comparison.GetOpChars(v.Op)} ", 0);
                PrintConditionOperand(v.Rhs, i);
                break;
            case BinaryOperationNode v:
                if (StackSlotNode.TryGetName(v, out var stackName))
                {
                    Write(RenameStackName(stackName), i);
                    break;
                }

                if (v.Op == BinaryOperation.Operator.RShiftLogical
                    && v.Lhs is IdentifierNode { Symbol.Type: var shiftedType }
                    && shiftedType is not IntType { Signed: false })
                {
                    Write($"(({Stringify(new IntType(false, shiftedType.Size))})", i);
                    Print(v.Lhs, 0, true);
                    Write(")", 0);
                }
                else
                {
                    PrintBinaryOperand(v.Lhs, v.Op, false, i);
                }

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
                    PrintBinaryOperand(v.Rhs, v.Op, true, i);
                }
                break;

            case VarDeclNode v:
                Write($"{(v.Constant ? "const " : "")}{Stringify(v.Symbol.Type)} {v.Symbol.Name} = ", i);
                if (v.Symbol.Type is PointerType && IsStackAddressValue(v.Value))
                    Write("&", 0);
                Print(v.Value, i, true);
                WriteLine(';', 0);
                break;
            case AssignNode v:
                Print(v.Lhs, i, false);
                if (!TryPrintCompoundAssignment(v.Lhs, v.Rhs, i))
                {
                    Write(" = ", 0);
                    Print(v.Rhs, i, true);
                }
                WriteLine(";", 0);
                break;

            case IfStmtNode v:
                if (!inline && hasInstructionsBefore)
                    WriteBlankLine();

                if (Settings.InvertConditionals
                    && v.False != null
                    && EndsControlFlow(v.False)
                    && !EndsControlFlow(v.True))
                {
                    Write("if (", i);
                    Print(ConditionSimplificationStep.SimplifyCondition(new LogicalNotNode(v.Condition)), i, true);
                    Write(") ", 0);
                    PrintConditionalBody(v.False, i);
                    PrintBodyWithoutBraces(v.True, i);
                    
                    if (!inline && hasInstructionsAfter)
                        WriteBlankLine();
                    
                    break;
                }

                Write("if (", i);
                var condition = v.Condition;

                // Converts if (a & a == b) to if (a == b)
                if (v.Condition is ConditionNode sameCond 
                    && sameCond.Lhs is BinaryOperationNode { Op: BinaryOperation.Operator.And } binaryOp
                    && binaryOp.Rhs == binaryOp.Lhs)
                {
                    condition = new ConditionNode(sameCond.Op, binaryOp.Lhs, sameCond.Rhs);
                }

                Print(condition, i, true);
                Write(") ", 0);
                PrintConditionalBody(v.True, i);

                if (v.False != null)
                {
                    Write("else ", i);
                    PrintConditionalBody(v.False, i);
                }

                if (!inline && hasInstructionsAfter)
                    WriteBlankLine();

                break;

            case WhileStmtNode v:
                if (!inline && hasInstructionsBefore)
                    WriteBlankLine();
                Write("while (", i);
                if (v.Condition != null)
                    Print(v.Condition, i, true);
                else
                    Write("true", 0);
                Write(") ", 0);
                WriteLine('{', 0);
                PrintBlockNodes(v.Body.Nodes, i + 1);
                WriteLine('}', i);
                if (!inline && hasInstructionsAfter)
                    WriteBlankLine();
                break;

            case BreakStmtNode:
                WriteLine("break;", i);
                break;

            case ContinueStmtNode:
                WriteLine("continue;", i);
                break;

            case LogicalNotNode v:
                Write("!", i);
                if (v.Value is IdentifierNode)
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

            case CallFunctionNode v:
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

                    if (IsStackAddressValue(v.Arguments[argIdx]))
                        Write("&", 0);
                    Print(v.Arguments[argIdx], i, true);
                }

                Write(inline ? ")" : ");", 0);

                if (!v.Comments.IsDefaultOrEmpty)
                    InsertLineComments(v.Comments);

                if (!inline)
                    WriteLine("", 0);
                break;
            case ReturnNode v:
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
            case UnreachableNode:
                WriteLine("// Unreachable", i);
                break;

            case LabelNode v:
                WriteLine($"{v.Symbol.Name}:", 0 /* function base indentation */);
                break;
            case GotoNode v:
                Write("goto ", i);
                Print(v.Node, i, true);
                WriteLine(";", 0);
                break;

            case MemAddressNode v:
                if (StackSlotNode.TryGetIndexedName(v.Value, out var indexedStackName, out var index))
                {
                    Write(RenameStackName(indexedStackName), i);
                    Write("[", 0);
                    Print(index, 0, true);
                    Write("]", 0);
                    break;
                }

                if (StackSlotNode.TryGetName(v.Value, out var memStackSlotName))
                {
                    Write(RenameStackName(memStackSlotName), i);
                    break;
                }

                Write("*", i);
                var needsParentheses = v.Value is not IdentifierNode and not NumberLiteral;
                if (needsParentheses)
                    Write("(", 0);
                Print(v.Value, 0, true);
                if (needsParentheses)
                    Write(")", 0);
                break;

            case SegmentMemoryNode v:
                if (v is { Segment: "fs", Address: NumberLiteral { Number: 0x28 } })
                {
                    Write("__stack_chk_guard", i);
                    break;
                }

                Write($"*({v.Segment} + ", i);
                Print(v.Address, 0, true);
                Write(")", 0);
                break;

            case StackSlotNode v:
                if (StackSlotNode.TryGetIndexedName(v.Address, out var indexedStackSlotName, out var stackIndex))
                {
                    Write(RenameStackName(indexedStackSlotName), i);
                    Write("[", 0);
                    Print(stackIndex, 0, true);
                    Write("]", 0);
                    break;
                }

                if (StackSlotNode.TryGetName(v.Address, out var stackSlotName))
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

    /// <summary>
    /// Prints <c>target op= value</c> when the assigned value is
    /// <c>target op value</c>, or a commutative reordering of it, and returns
    /// whether it printed the compound form.
    /// </summary>
    private bool TryPrintCompoundAssignment(Node target, Node value, int indent)
    {
        if (value is not BinaryOperationNode operation)
            return false;

        Node? operand;
        if (IsSameStorage(target, operation.Lhs))
            operand = operation.Rhs;
        else if (IsCommutative(operation.Op) && IsSameStorage(target, operation.Rhs))
            operand = operation.Lhs;
        else
            return false;

        Write($" {BinaryOperation.GetOpChars(operation.Op)}= ", 0);
        Print(operand, indent, true);
        return true;
    }

    private static bool IsSameStorage(Node a, Node b)
        => TryGetStorageName(a, out var aName)
            && TryGetStorageName(b, out var bName)
            && aName == bName;

    private static bool TryGetStorageName(Node node, out string name)
    {
        switch (node)
        {
            case IdentifierNode identifier:
                name = identifier.Symbol.Name;
                return true;
            case StackSlotNode slot when StackSlotNode.TryGetName(slot.Address, out name):
                return true;
            default:
                name = string.Empty;
                return false;
        }
    }

    // Only these operators can be reordered when the assigned storage is the
    // right operand (for example x = y + x => x += y).
    private static bool IsCommutative(BinaryOperation.Operator op)
        => op is BinaryOperation.Operator.Add
            or BinaryOperation.Operator.Mul
            or BinaryOperation.Operator.And
            or BinaryOperation.Operator.Or
            or BinaryOperation.Operator.Xor;

    private void PrintBinaryOperand(
        Node node,
        BinaryOperation.Operator parent,
        bool right,
        int indent)
    {
        var needsParentheses = node is BinaryOperationNode child
            && (BinaryPrecedence(child.Op) < BinaryPrecedence(parent)
                || right && BinaryPrecedence(child.Op) == BinaryPrecedence(parent)
                    && parent is not (BinaryOperation.Operator.Add or BinaryOperation.Operator.Mul));
        if (needsParentheses)
            Write("(", 0);

        Print(node, indent, true);

        if (needsParentheses)
            Write(")", 0);
    }

    private static int BinaryPrecedence(BinaryOperation.Operator op)
        => op switch
        {
            BinaryOperation.Operator.Mul or BinaryOperation.Operator.Div => 6,
            BinaryOperation.Operator.Add or BinaryOperation.Operator.Sub => 5,
            BinaryOperation.Operator.LShift or BinaryOperation.Operator.RShift
                or BinaryOperation.Operator.RShiftLogical => 4,
            BinaryOperation.Operator.And => 3,
            BinaryOperation.Operator.Xor => 2,
            BinaryOperation.Operator.Or => 1,
            _ => 0,
        };

    private static bool IsStackAddressValue(Node node)
        => StackSlotNode.IsAddress(node);

    private void PrintBlockNodes(IReadOnlyList<Node> nodes, int indent)
    {
        var hasInstructionAfter = new bool[nodes.Count];
        var seenInstruction = false;
        for (var index = nodes.Count - 1; index >= 0; index--)
        {
            hasInstructionAfter[index] = seenInstruction;
            seenInstruction |= IsInstructionForSpacing(nodes[index]);
        }

        var hasInstructionBefore = false;
        for (var index = 0; index < nodes.Count; index++)
        {
            Print(nodes[index], indent, false, hasInstructionBefore, hasInstructionAfter[index]);
            hasInstructionBefore |= IsInstructionForSpacing(nodes[index]);
        }
    }

    private static bool IsInstructionForSpacing(Node node)
        => node switch
        {
            LabelNode => false,
            BlockNode block => block.Nodes.Any(IsInstructionForSpacing),
            _ => true,
        };

    private void PrintFunctionBody(BlockNode body, int indent)
    {
        WriteLine('{', indent);

        var lastNode = body.Nodes.Length - 1;
        if (lastNode >= 0 && body.Nodes[lastNode] is ReturnNode { Value: null })
            lastNode--;

        PrintBlockNodes(body.Nodes[..(lastNode + 1)], indent + 1);

        WriteLine('}', indent);
    }

    private void PrintBodyWithoutBraces(Node node, int indent)
    {
        if (node is BlockNode block)
        {
            PrintBlockNodes(block.Nodes, indent);
            return;
        }

        Print(node, indent, false);
    }

    private static bool EndsControlFlow(Node node)
        => node switch
        {
            BlockNode block => block.Nodes.Length > 0 && EndsControlFlow(block.Nodes[^1]),
            ReturnNode or UnreachableNode or GotoNode or BreakStmtNode or ContinueStmtNode => true,
            IdentifierNode { Symbol.Kind: SymbolKind.Label } => true,
            IfStmtNode v => EndsControlFlow(v.True)
                && v.False != null
                && EndsControlFlow(v.False),
            CallFunctionNode call => call.Symbol?.Name is "__stack_chk_fail" or "abort" or "exit" or "_exit" or "__assert_fail",
            _ => false,
        };

    private void PrintConditionalBody(Node node, int indent)
    {
        if (node is BreakStmtNode)
        {
            WriteLine("", 0);
            WriteLine("break;", indent + 1);
            return;
        }

        if (node is BlockNode block)
        {
            WriteLine("{", 0);
            PrintBlockNodes(block.Nodes, indent + 1);
            WriteLine("}", indent);
            return;
        }

        WriteLine("", 0);

        if (node is IdentifierNode)
        {
            Write("goto ", indent + 1);
            Print(node, indent + 1, true);
            WriteLine(";", 0);
            return;
        }

        Print(node, indent + 1, false);
    }

    private void InsertLineComments(ImmutableArray<string> comments)
    {
        // A call can be part of an expression that has already started rendering.
        var lineStart = _buf.Length;
        while (lineStart > 0 && _buf[lineStart - 1] != '\n')
            lineStart--;

        var indentEnd = lineStart;
        while (indentEnd < _buf.Length && _buf[indentEnd] == ' ')
            indentEnd++;

        var indent = _buf.ToString(lineStart, indentEnd - lineStart);
        foreach (var comment in comments)
        {
            var text = comment.Replace('\r', ' ').Replace('\n', ' ');
            var line = $"{indent}// {text}\n";
            _buf.Insert(lineStart, line);
            lineStart += line.Length;
        }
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
