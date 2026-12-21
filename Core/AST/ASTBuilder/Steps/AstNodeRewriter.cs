using System.Linq;
using System.Collections.Immutable;
using RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder.Steps;

internal static class AstNodeRewriter
{
    public static Node ReplaceSymbol(Node node, Symbol symbol, Node replacement)
        => node switch
        {
            IdentifierNode identifier when ReferenceEquals(identifier.Symbol, symbol) => replacement,
            ConditionalExpressionNode conditional => conditional with
            {
                Condition = ReplaceSymbol(conditional.Condition, symbol, replacement),
                True = ReplaceSymbol(conditional.True, symbol, replacement),
                False = ReplaceSymbol(conditional.False, symbol, replacement),
            },
            CastNode cast => cast with { Value = ReplaceSymbol(cast.Value, symbol, replacement) },
            ConditionNode condition => condition with
            {
                Lhs = ReplaceSymbol(condition.Lhs, symbol, replacement),
                Rhs = ReplaceSymbol(condition.Rhs, symbol, replacement),
            },
            BinaryOperationNode operation => operation with
            {
                Lhs = ReplaceSymbol(operation.Lhs, symbol, replacement),
                Rhs = ReplaceSymbol(operation.Rhs, symbol, replacement),
            },
            VarDeclNode declaration => declaration with
            {
                Value = ReplaceSymbol(declaration.Value, symbol, replacement),
            },
            AssignNode assignment => new AssignNode(
                ReplaceSymbol(assignment.Lhs, symbol, replacement),
                ReplaceSymbol(assignment.Rhs, symbol, replacement)),
            IfStmtNode statement => new IfStmtNode(
                ReplaceSymbol(statement.Condition, symbol, replacement),
                ReplaceSymbol(statement.True, symbol, replacement),
                statement.False == null ? null : ReplaceSymbol(statement.False, symbol, replacement)),
            WhileStmtNode loop => new WhileStmtNode(
                loop.Condition == null ? null : ReplaceSymbol(loop.Condition, symbol, replacement),
                (BlockNode)ReplaceSymbol(loop.Body, symbol, replacement)),
            LogicalNotNode logicalNot => new LogicalNotNode(
                ReplaceSymbol(logicalNot.Value, symbol, replacement)),
            CallFunctionNode call => call with
            {
                Node = call.Node == null ? null : ReplaceSymbol(call.Node, symbol, replacement),
                Arguments = call.Arguments
                    .Select((argument, index) => ReplaceArgument(argument, call, index, symbol, replacement))
                    .ToImmutableArray(),
            },
            ReturnNode @return => new ReturnNode(
                @return.Value == null ? null : ReplaceSymbol(@return.Value, symbol, replacement)),
            GotoNode @goto => new GotoNode(ReplaceSymbol(@goto.Node, symbol, replacement)),
            MemAddressNode address => new MemAddressNode(
                ReplaceSymbol(address.Value, symbol, replacement)),
            SegmentMemoryNode memory => new SegmentMemoryNode(
                ReplaceSymbol(memory.Address, symbol, replacement), memory.Segment),
            StackSlotNode slot => new StackSlotNode(
                ReplaceSymbol(slot.Address, symbol, replacement)),
            BlockNode block => new BlockNode(
                block.SymbolTable,
                block.Nodes.Select(child => ReplaceSymbol(child, symbol, replacement))
                    .ToImmutableArray()),
            _ => node,
        };

    private static Node ReplaceArgument(Node argument, CallFunctionNode call, int index, Symbol symbol, Node replacement)
    {
        var result = ReplaceSymbol(argument, symbol, replacement);
        // A same-width integer parameter already performs the required conversion.
        if (index < call.ParameterTypes.Length && call.ParameterTypes[index] is IntType parameter
            && result is CastNode { Type: IntType type } cast && type.Size == parameter.Size)
            return cast.Value;

        return result;
    }
}
