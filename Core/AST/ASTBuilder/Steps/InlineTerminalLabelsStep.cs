using System.Collections.Generic;
using System.Linq;
using System.Collections.Immutable;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class InlineTerminalLabelsStep : IAstStep
{
    public void Run(AstFunctionContext context)
        => context.Body = InlineTerminalLabels(context.Body);

    private static BlockNode InlineTerminalLabels(BlockNode blockNode)
    {
        var nodes = blockNode.Nodes.ToList();
        var labels = nodes
            .Select((node, index) => (node, index))
            .Where(pair => pair.node is LabelNode)
            .ToArray();

        foreach (var (node, labelIndex) in labels.Reverse())
        {
            if (node is not LabelNode { Symbol: var label })
                continue;

            var end = NextLabelIndex(nodes, labelIndex);
            if (end - labelIndex - 1 != 1 || nodes[labelIndex + 1] is not ReturnNode terminal)
                continue;

            nodes = nodes.Select(child => ReplaceGotoWithReturn(child, label, terminal)).ToList();
            // Keep the original return if execution can reach it without a goto.
            if (labelIndex > 0 && AstControlFlowHelpers.EndsControlFlow(nodes[labelIndex - 1]))
                nodes.RemoveRange(labelIndex, end - labelIndex);
        }

        return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
    }

    private static Node ReplaceGotoWithReturn(Node node, Symbol label, ReturnNode terminal)
        => node switch
        {
            IdentifierNode { Symbol: var target } when Equals(target, label)
                => terminal,
            GotoNode { Node: IdentifierNode { Symbol: var target } } when Equals(target, label)
                => terminal,
            IfStmtNode v => v with
            {
                True = ReplaceGotoWithReturn(v.True, label, terminal),
                False = v.False == null ? null : ReplaceGotoWithReturn(v.False, label, terminal),
            },
            BlockNode block => new BlockNode(block.SymbolTable,
                block.Nodes.Select(child => ReplaceGotoWithReturn(child, label, terminal)).ToImmutableArray()),
            WhileStmtNode loop => loop with
            {
                Body = (BlockNode)ReplaceGotoWithReturn(loop.Body, label, terminal),
            },
            _ => node,
        };

    private static int NextLabelIndex(List<Node> nodes, int labelIndex)
    {
        for (var index = labelIndex + 1; index < nodes.Count; index++)
        {
            if (nodes[index] is LabelNode)
                return index;
        }

        return nodes.Count;
    }
}
