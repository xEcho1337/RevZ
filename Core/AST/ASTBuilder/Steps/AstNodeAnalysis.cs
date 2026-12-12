using System;
using System.Linq;

namespace RevZ.Core.AST.ASTBuilder.Steps;

internal static class AstNodeAnalysis
{
    public static int CountReferences(Node node, Symbol symbol)
        => node switch
        {
            null => 0,
            IdentifierNode identifier when ReferenceEquals(identifier.Symbol, symbol) => 1,
            IdentifierNode => 0,
            ConditionalExpressionNode conditional => CountReferences(conditional.Condition, symbol)
                + CountReferences(conditional.True, symbol) + CountReferences(conditional.False, symbol),
            CastNode cast => CountReferences(cast.Value, symbol),
            BlockNode block => block.Nodes.Sum(child => CountReferences(child, symbol)),
            ConditionNode condition => CountReferences(condition.Lhs, symbol)
                + CountReferences(condition.Rhs, symbol),
            BinaryOperationNode operation => CountReferences(operation.Lhs, symbol)
                + CountReferences(operation.Rhs, symbol),
            VarDeclNode declaration => CountReferences(declaration.Value, symbol),
            AssignNode assignment => CountReferences(assignment.Lhs, symbol)
                + CountReferences(assignment.Rhs, symbol),
            IfStmtNode statement => CountReferences(statement.Condition, symbol)
                + CountReferences(statement.True, symbol)
                + CountReferences(statement.False!, symbol),
            WhileStmtNode loop => CountReferences(loop.Body, symbol)
                + (loop.Condition == null ? 0 : CountReferences(loop.Condition, symbol)),
            LogicalNotNode logicalNot => CountReferences(logicalNot.Value, symbol),
            CallFunctionNode call => call.Arguments.Sum(argument => CountReferences(argument, symbol))
                + (call.Node == null ? 0 : CountReferences(call.Node, symbol)),
            ReturnNode @return => @return.Value == null ? 0 : CountReferences(@return.Value, symbol),
            GotoNode @goto => CountReferences(@goto.Node, symbol),
            MemAddressNode address => CountReferences(address.Value, symbol),
            SegmentMemoryNode memory => CountReferences(memory.Address, symbol),
            StackSlotNode slot => CountReferences(slot.Address, symbol),
            _ => 0,
        };
}
