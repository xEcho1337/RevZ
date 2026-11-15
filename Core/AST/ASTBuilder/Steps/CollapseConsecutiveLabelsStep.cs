using System.Linq;
using System.Collections.Immutable;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class CollapseConsecutiveLabelsStep : IAstStep
{
    public void Run(AstFunctionContext context)
        => context.Body = CollapseConsecutiveLabels(context.Body);

    private static BlockNode CollapseConsecutiveLabels(BlockNode blockNode)
    {
        var nodes = blockNode.Nodes
            .Select(node => node switch
            {
                IfStmtNode statement => statement with
                {
                    True = statement.True is BlockNode t ? CollapseConsecutiveLabels(t) : statement.True,
                    False = statement.False is BlockNode f ? CollapseConsecutiveLabels(f) : statement.False,
                },
                WhileStmtNode loop => loop with { Body = CollapseConsecutiveLabels(loop.Body) },
                _ => node,
            })
            .ToList();

        for (var index = 0; index + 1 < nodes.Count; index++)
        {
            if (nodes[index] is not LabelNode { Symbol: var first }
                || nodes[index + 1] is not LabelNode { Symbol: var second })
                continue;

            nodes = nodes.Select(node => ReplaceLabel(node, first, second)).ToList();
            nodes.RemoveAt(index);
            index--;
        }

        return blockNode with { Nodes = nodes.ToImmutableArray() };
    }

    private static Node ReplaceLabel(Node node, Symbol oldLabel, Symbol newLabel)
        => node switch
        {
            IdentifierNode { Symbol: var symbol } when Equals(symbol, oldLabel)
                => new IdentifierNode(newLabel),
            GotoNode @goto => new GotoNode(ReplaceLabel(@goto.Node, oldLabel, newLabel)),
            IfStmtNode statement => statement with
            {
                Condition = ReplaceLabel(statement.Condition, oldLabel, newLabel),
                True = ReplaceLabel(statement.True, oldLabel, newLabel),
                False = statement.False == null ? null : ReplaceLabel(statement.False, oldLabel, newLabel),
            },
            BlockNode block => block with
            {
                Nodes = block.Nodes.Select(child => ReplaceLabel(child, oldLabel, newLabel)).ToImmutableArray()
            },
            WhileStmtNode loop => loop with { Body = (BlockNode)ReplaceLabel(loop.Body, oldLabel, newLabel) },
            _ => node,
        };
}
