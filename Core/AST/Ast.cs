using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder;

namespace RevZ.Core.AST;

// TODO: when C# 15 will be released use a union
public abstract record Node;

public record BlockNode(SymbolTable SymbolTable, ImmutableArray<Node> Nodes) : Node;
public record FunctionNode(Symbol Symbol, ImmutableArray<(TypeInfo, string)> Parameters, CallingConvention CallConv, BlockNode Body) : Node;

public record IdentifierNode(Symbol Symbol) : Node;
public record ConditionNode(IR.Comparison.Operand Op, Node Lhs, Node Rhs) : Node;
public record BinaryOperationNode(IR.BinaryOperation.Operator Op, Node Lhs, Node Rhs) : Node;
public record ConditionalExpressionNode(Node Condition, Node True, Node False) : Node;
public record CastNode(TypeInfo Type, Node Value) : Node;
public record VarDeclNode(Symbol Symbol, bool Constant, Node Value) : Node;
public record AssignNode(Node Lhs, Node Rhs) : Node;
public record IfStmtNode(Node Condition, Node True, Node? False) : Node;
// A null condition represents an infinite loop (`while (1)`).
public record WhileStmtNode(Node? Condition, BlockNode Body) : Node;
public record BreakStmtNode : Node;
public record ContinueStmtNode : Node;
public record LogicalNotNode(Node Value) : Node;

public record CallFunctionNode(Symbol? Symbol, Node? Node, ImmutableArray<Node> Arguments, Symbol? Result = null) : Node
{
    public ImmutableArray<string> Comments { get; init; } = [];
    public ImmutableArray<TypeInfo> ParameterTypes { get; init; } = [];
}

public record ReturnNode(Node? Value) : Node;
public record UnreachableNode : Node;

public record LabelNode(Symbol Symbol) : Node;
public record GotoNode(Node Node) : Node;

public record MemAddressNode(Node Value) : Node;
public record SegmentMemoryNode(Node Address, string Segment) : Node;
// A stack slot is represented as a named storage location in the source
// output. It is distinct from a pointer value that happens to point to it.
public record StackSlotNode(Node Address) : Node
{
    public static bool IsAddress(Node address)
        => TryGetOffset(address, out _);

    public static bool TryGetName(Node address, out string name)
    {
        if (!TryGetOffset(address, out var offset))
        {
            name = string.Empty;
            return false;
        }

        name = $"stack_{FormatMagnitude(offset)}";
        return true;
    }

    public static bool TryGetIndexedName(Node address, out string name, out Node index)
    {
        name = string.Empty;
        index = null!;

        if (address is not BinaryOperationNode
            {
                Op: var op,
                Lhs: var prefix,
                Rhs: NumberLiteral { Number: var displacement }
            }
            || (op != RevZ.Core.IR.BinaryOperation.Operator.Add
                && op != RevZ.Core.IR.BinaryOperation.Operator.Sub)
            || !TryGetStackBaseAndIndex(prefix, out var baseAddress, out index)
            || !ContainsDynamicTerm(index))
        {
            return false;
        }

        var stackDisplacement = op == RevZ.Core.IR.BinaryOperation.Operator.Sub
            ? unchecked(-displacement)
            : displacement;
        return TryGetName(
            new BinaryOperationNode(
                RevZ.Core.IR.BinaryOperation.Operator.Add,
                baseAddress,
                new NumberLiteral(stackDisplacement)),
            out name);
    }

    private static bool TryGetOffset(Node address, out long offset)
    {
        if (address is IdentifierNode { Symbol.Name: var baseName }
            && IsStackBase(baseName))
        {
            offset = 0;
            return true;
        }

        if (address is not BinaryOperationNode { Op: var op, Lhs: var lhs, Rhs: var rhs }
            || (op != RevZ.Core.IR.BinaryOperation.Operator.Add
                && op != RevZ.Core.IR.BinaryOperation.Operator.Sub))
        {
            offset = 0;
            return false;
        }

        if (rhs is NumberLiteral { Number: var displacement }
            && TryGetOffset(lhs, out var baseOffset))
        {
            offset = op == RevZ.Core.IR.BinaryOperation.Operator.Sub
                ? unchecked(baseOffset - displacement)
                : unchecked(baseOffset + displacement);
            return true;
        }

        if (op == RevZ.Core.IR.BinaryOperation.Operator.Add
            && lhs is NumberLiteral { Number: var prefix }
            && TryGetOffset(rhs, out var suffixOffset))
        {
            offset = unchecked(prefix + suffixOffset);
            return true;
        }

        offset = 0;
        return false;
    }

    private static bool TryGetStackBaseAndIndex(
        Node address,
        out Node baseAddress,
        out Node index)
    {
        // Keep the entire static stack base, including adjustments such as PUSH,
        // separate from the dynamic array index.
        if (TryGetOffset(address, out _))
        {
            baseAddress = address;
            index = new NumberLiteral(0);
            return true;
        }

        if (address is not BinaryOperationNode
            {
                Op: var op,
                Lhs: var lhs,
                Rhs: var rhs
            }
            || (op != RevZ.Core.IR.BinaryOperation.Operator.Add
                && op != RevZ.Core.IR.BinaryOperation.Operator.Sub))
        {
            baseAddress = null!;
            index = null!;
            return false;
        }

        if (TryGetStackBaseAndIndex(lhs, out baseAddress, out var lhsIndex))
        {
            index = lhsIndex is NumberLiteral { Number: 0 }
                ? op == RevZ.Core.IR.BinaryOperation.Operator.Add
                    ? rhs
                    : new BinaryOperationNode(op, lhsIndex, rhs)
                : new BinaryOperationNode(op, lhsIndex, rhs);
            return true;
        }

        if (op == RevZ.Core.IR.BinaryOperation.Operator.Add
            && TryGetStackBaseAndIndex(rhs, out baseAddress, out var rhsIndex))
        {
            index = rhsIndex is NumberLiteral { Number: 0 } ? lhs : new BinaryOperationNode(op, lhs, rhsIndex);
            return true;
        }

        baseAddress = null!;
        index = null!;
        return false;
    }

    private static bool ContainsDynamicTerm(Node node)
        => node switch
        {
            NumberLiteral => false,
            BinaryOperationNode v => ContainsDynamicTerm(v.Lhs) || ContainsDynamicTerm(v.Rhs),
            _ => true,
        };

    private static bool IsStackBase(string name)
        => IsStackRegister(name, "rsp")
            || IsStackRegister(name, "rbp")
            || name.StartsWith("stack_", StringComparison.Ordinal)
            || name.StartsWith("rsp_", StringComparison.Ordinal)
            || name.StartsWith("rbp_", StringComparison.Ordinal)
            || name.StartsWith("phi_rsp", StringComparison.Ordinal)
            || name.StartsWith("phi_rbp", StringComparison.Ordinal);

    private static bool IsStackRegister(string name, string register)
        => name.StartsWith(register, StringComparison.Ordinal)
            && name.AsSpan(register.Length).IndexOfAnyExceptInRange('0', '9') < 0;

    private static string FormatMagnitude(long number)
    {
        var magnitude = unchecked((ulong)(-(number + 1)) + 1);
        return $"0x{magnitude:X}";
    }
}

public abstract record Literal : Node;
public record StringLiteral(string String) : Literal;
public record CharLiteral(byte Char) : Literal;
public record NumberLiteral(long Number) : Literal;
public record BooleanLiteral(bool Boolean) : Literal;

public class Ast(SymbolTable syms)
{
    public SymbolTable RootSyms = syms;
    public List<Node> RootNodes = [];

    public FunctionNode? GetFunctionNode(string name)
    {
        var node = RootNodes.Find(n => n is FunctionNode && ((FunctionNode)n).Symbol.Name == name);
        if (node != null)
            return (FunctionNode)node;
        else
            return null;
    }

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
            case BlockNode v:
                PrintIndent($"|> nodes {v.Nodes.Length}", i);
                foreach (var bn in v.Nodes)
                    PrintNode(bn, i);
                break;
            case FunctionNode v:
                PrintIndent($"|> name: {v.Symbol.Name}", i);
                PrintIndent($"|  type: {v.Symbol.Type}", i);
                PrintIndent($"|  parameters {v.Parameters.Length}: {string.Join(", ", v.Parameters.Select(p => $"{p.Item1} {p.Item2}"))}", i);
                PrintIndent("|  body:", i);
                PrintNode(v.Body, i);
                break;

            case IdentifierNode v:
                PrintIndent($"|> name: {v.Symbol.Name}", i);
                PrintIndent($"|  type: {v.Symbol.Type}", i);
                break;

            case ConditionalExpressionNode v:
                PrintNode(v.Condition, i);
                PrintNode(v.True, i);
                PrintNode(v.False, i);
                break;
            case CastNode v:
                PrintNode(v.Value, i);
                break;
            case ConditionNode v:
                PrintIndent($"|> operator: {v.Op}", i);
                PrintIndent("|  LHS:", i);
                PrintNode(v.Lhs, i);
                PrintIndent("|  RHS:", i);
                PrintNode(v.Rhs, i);
                break;
            case BinaryOperationNode v:
                PrintIndent($"|> operator: {v.Op}", i);
                PrintIndent("|  LHS:", i);
                PrintNode(v.Lhs, i);
                PrintIndent("|  RHS:", i);
                PrintNode(v.Rhs, i);
                break;

            case VarDeclNode v:
                PrintIndent($"|> costant: {v.Constant}", i);
                PrintIndent($"|  name: {v.Symbol.Name}", i);
                PrintIndent($"|  type: {v.Symbol.Type}", i);
                PrintIndent("|  Value:", i);
                PrintNode(v.Value, i);
                break;
            case AssignNode v:
                PrintIndent("|> LHS:", i);
                PrintNode(v.Lhs, i);
                PrintIndent("|  RHS:", i);
                PrintNode(v.Rhs, i);
                break;

            case IfStmtNode v:
                PrintIndent("|> condition:", i);
                PrintNode(v.Condition, i);
                PrintIndent("|  true branch:", i);
                PrintNode(v.True, i);
                if (v.False != null)
                {
                    PrintIndent("|  false branch:", i);
                    PrintNode(v.False, i);
                }
                break;

            case WhileStmtNode v:
                if (v.Condition != null)
                {
                    PrintIndent("|> condition:", i);
                    PrintNode(v.Condition, i);
                }
                else
                {
                    PrintIndent("|> condition: infinite", i);
                }
                PrintIndent("|  body:", i);
                PrintNode(v.Body, i);
                break;

            case BreakStmtNode:
                PrintIndent("|> break", i);
                break;

            case ContinueStmtNode:
                PrintIndent("|> continue", i);
                break;

            case LogicalNotNode v:
                PrintIndent("|> logical not:", i);
                PrintNode(v.Value, i);
                break;

            case CallFunctionNode v:
                if (v.Symbol != null)
                {
                    PrintIndent($"|> target name: {v.Symbol.Name}", i);
                }
                else
                {
                    PrintIndent("|> target node:", i);
                    PrintNode(v.Node!, i);
                }
                break;
            case ReturnNode v:
                if (v.Value != null)
                {
                    PrintIndent("|> value:", i);
                    PrintNode(v.Value, i);
                }
                break;
            case UnreachableNode:
                break;

            case LabelNode v:
                PrintIndent($"|> name: {v.Symbol.Name}", i);
                break;
            case GotoNode v:
                PrintNode(v.Node, i);
                break;

            case MemAddressNode v:
                PrintNode(v.Value, i);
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
                throw new NotImplementedException(n.GetType().Name);
        }
    }

    public void Print()
    {
        foreach (var node in RootNodes)
            PrintNode(node, 0);
    }
}
