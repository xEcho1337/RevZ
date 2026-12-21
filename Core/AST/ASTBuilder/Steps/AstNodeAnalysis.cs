using System;

namespace RevZ.Core.AST.ASTBuilder.Steps;

internal static class AstNodeAnalysis
{
    public static int CountReferences(Node node, Symbol symbol)
    {
        var count = 0;
        VisitIdentifiers(node, referenced =>
        {
            if (ReferenceEquals(referenced, symbol))
                count++;
        });
        return count;
    }

    public static void VisitIdentifiers(Node? node, Action<Symbol> visit)
    {
        switch (node)
        {
            case IdentifierNode identifier: visit(identifier.Symbol); break;
            case ConditionalExpressionNode choice: Walk(choice.Condition); Walk(choice.True); Walk(choice.False); break;
            case CastNode cast: Walk(cast.Value); break;
            case BlockNode block:
                foreach (var child in block.Nodes)
                    Walk(child);
                break;
            case ConditionNode condition: Walk(condition.Lhs); Walk(condition.Rhs); break;
            case BinaryOperationNode binary: Walk(binary.Lhs); Walk(binary.Rhs); break;
            case VarDeclNode declaration: Walk(declaration.Value); break;
            case AssignNode assignment: Walk(assignment.Lhs); Walk(assignment.Rhs); break;
            case IfStmtNode branch: Walk(branch.Condition); Walk(branch.True); Walk(branch.False); break;
            case WhileStmtNode loop: Walk(loop.Condition); Walk(loop.Body); break;
            case LogicalNotNode logical: Walk(logical.Value); break;
            case CallFunctionNode call:
                Walk(call.Node);
                foreach (var argument in call.Arguments)
                    Walk(argument);
                break;
            case ReturnNode ret: Walk(ret.Value); break;
            case GotoNode jump: Walk(jump.Node); break;
            case MemAddressNode address: Walk(address.Value); break;
            case SegmentMemoryNode memory: Walk(memory.Address); break;
            case StackSlotNode slot: Walk(slot.Address); break;
        }

        return;

        void Walk(Node? child) => VisitIdentifiers(child, visit);
    }
}
