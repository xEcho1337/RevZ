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
            if (end - labelIndex - 1 != 1 || nodes[labelIndex + 1] is not ReturnNode)
                continue;

            nodes = nodes.Select(child => ReplaceGotoWithReturn(child, label)).ToList();
            nodes.RemoveRange(labelIndex, end - labelIndex);
        }

        return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
    }

    private static Node ReplaceGotoWithReturn(Node node, Symbol label)
        => node switch
        {
            IdentifierNode { Symbol: var target } when Equals(target, label)
                => new ReturnNode(null),
            GotoNode { Node: IdentifierNode { Symbol: var target } } when Equals(target, label)
                => new ReturnNode(null),
            IfStmtNode v => v with
            {
                True = ReplaceGotoWithReturn(v.True, label),
                False = v.False == null ? null : ReplaceGotoWithReturn(v.False, label),
            },
            BlockNode block => new BlockNode(block.SymbolTable,
                block.Nodes.Select(child => ReplaceGotoWithReturn(child, label)).ToImmutableArray()),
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
