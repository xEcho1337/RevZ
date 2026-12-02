using System.Collections.Generic;
using System.Linq;

namespace RevZ.Core.AST.ASTBuilder.Steps;

internal static class AstControlFlowHelpers
{
    public static int NextLabelIndex(List<Node> nodes, int labelIndex)
    {
        for (var index = labelIndex + 1; index < nodes.Count; index++)
        {
            if (nodes[index] is LabelNode)
                return index;
        }

        return nodes.Count;
    }

    public static bool ContainsLabel(IEnumerable<Node> nodes)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case LabelNode:
                    return true;
                case BlockNode block when ContainsLabel(block.Nodes):
                    return true;
                case IfStmtNode statement:
                    if (ContainsLabel([statement.True])
                        || statement.False != null && ContainsLabel([statement.False]))
                        return true;
                    break;
                case WhileStmtNode loop when ContainsLabel(loop.Body.Nodes):
                    return true;
            }
        }

        return false;
    }

    public static bool ContainsLoop(Node node)
        => node switch
        {
            WhileStmtNode => true,
            BlockNode block => block.Nodes.Any(ContainsLoop),
            IfStmtNode statement => ContainsLoop(statement.True)
                || statement.False != null && ContainsLoop(statement.False),
            _ => false,
        };

    public static bool EndsControlFlow(IReadOnlyList<Node> nodes)
        => nodes.Count > 0 && EndsControlFlow(nodes[^1]);

    public static bool EndsControlFlow(Node node)
        => node switch
        {
            BlockNode block => EndsControlFlow(block.Nodes),
            IdentifierNode identifier => identifier.Symbol.Kind == SymbolKind.Label,
            ReturnNode or UnreachableNode or GotoNode or BreakStmtNode or ContinueStmtNode => true,
            CallFunctionNode call => IsNoReturnCall(call.Symbol?.Name),
            IfStmtNode statement => EndsControlFlow(statement.True)
                && statement.False != null
                && EndsControlFlow(statement.False),
            _ => false,
        };

    private static bool IsNoReturnCall(string? name)
        => name is "__stack_chk_fail" or "abort" or "exit" or "_exit" or "__assert_fail";
}
