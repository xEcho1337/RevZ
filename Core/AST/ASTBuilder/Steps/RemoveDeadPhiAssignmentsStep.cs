using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.Immutable;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class RemoveDeadPhiAssignmentsStep : IAstStep
{
    public void Run(AstFunctionContext context)
    {
        var reads = new HashSet<Symbol>();
        CollectPhiReads(context.Body, reads, null);
        context.Body = RemoveDeadPhiAssignments(context.Body, reads);
    }

    private static void CollectPhiReads(Node node, HashSet<Symbol> reads, Symbol? writeTarget)
    {
        switch (node)
        {
            case IdentifierNode id when id.Symbol.Name.StartsWith("phi_", StringComparison.Ordinal)
                && !ReferenceEquals(id.Symbol, writeTarget):
                reads.Add(id.Symbol);
                break;
            case AssignNode a:
                CollectPhiReads(a.Lhs, reads, a.Lhs is IdentifierNode lhs ? lhs.Symbol : null);
                CollectPhiReads(a.Rhs, reads, null);
                break;
            case VarDeclNode v:
                CollectPhiReads(v.Value, reads, null);
                break;
            case BlockNode b:
                foreach (var child in b.Nodes) CollectPhiReads(child, reads, null);
                break;
            case IfStmtNode v:
                CollectPhiReads(v.Condition, reads, null);
                CollectPhiReads(v.True, reads, null);
                if (v.False != null) CollectPhiReads(v.False, reads, null);
                break;
            case WhileStmtNode v:
                if (v.Condition != null) CollectPhiReads(v.Condition, reads, null);
                CollectPhiReads(v.Body, reads, null);
                break;
            case ConditionalExpressionNode v:
                CollectPhiReads(v.Condition, reads, null);
                CollectPhiReads(v.True, reads, null);
                CollectPhiReads(v.False, reads, null);
                break;
            case CastNode v:
                CollectPhiReads(v.Value, reads, null);
                break;
            case ConditionNode v:
                CollectPhiReads(v.Lhs, reads, null);
                CollectPhiReads(v.Rhs, reads, null);
                break;
            case BinaryOperationNode v:
                CollectPhiReads(v.Lhs, reads, null);
                CollectPhiReads(v.Rhs, reads, null);
                break;
            case LogicalNotNode v:
                CollectPhiReads(v.Value, reads, null);
                break;
            case MemAddressNode v:
                CollectPhiReads(v.Value, reads, null);
                break;
            case StackSlotNode v:
                CollectPhiReads(v.Address, reads, null);
                break;
            case CallFunctionNode v:
                if (v.Node != null) CollectPhiReads(v.Node, reads, null);
                foreach (var arg in v.Arguments) CollectPhiReads(arg, reads, null);
                break;
            case ReturnNode v when v.Value != null:
                CollectPhiReads(v.Value, reads, null);
                break;
        }
    }

    private static BlockNode RemoveDeadPhiAssignments(BlockNode blockNode, HashSet<Symbol> reads)
    {
        var nodes = new List<Node>();
        foreach (var node in blockNode.Nodes)
        {
            if (node is VarDeclNode { Symbol: var symbol }
                && symbol.Name.StartsWith("phi_", StringComparison.Ordinal)
                && !reads.Contains(symbol))
                continue;

            if (node is AssignNode { Lhs: IdentifierNode { Symbol: var assignedSymbol } }
                && assignedSymbol.Name.StartsWith("phi_", StringComparison.Ordinal)
                && !reads.Contains(assignedSymbol))
                continue;

            nodes.Add(node switch
            {
                IfStmtNode v => v with
                {
                    True = v.True is BlockNode t ? RemoveDeadPhiAssignments(t, reads) : v.True,
                    False = v.False is BlockNode f ? RemoveDeadPhiAssignments(f, reads) : v.False
                },
                WhileStmtNode v => v with { Body = RemoveDeadPhiAssignments(v.Body, reads) },
                _ => node
            });
        }

        return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
    }
}
