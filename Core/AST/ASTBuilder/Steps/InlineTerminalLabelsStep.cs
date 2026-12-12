using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class InlineTerminalLabelsStep : IAstStep
{
    public void Run(AstFunctionContext context)
    {
        while (true)
        {
            var terminals = new Dictionary<Symbol, ReturnNode>();
            CollectTerminalLabels(context.Body, terminals);
            var references = AstLabelReferences.Collect(context.Body);

            if (!terminals.Keys.Any(references.ContainsKey))
                return;

            // Recollect after rewriting so backward chains of return labels also collapse.
            context.Body = (BlockNode)ReplaceGotoWithReturn(context.Body, terminals);
        }
    }

    private static void CollectTerminalLabels(Node node, Dictionary<Symbol, ReturnNode> terminals)
    {
        switch (node)
        {
            case BlockNode block:
                ReturnNode? terminal = null;

                for (var index = block.Nodes.Length - 1; index >= 0; index--)
                {
                    var child = block.Nodes[index];

                    if (child is LabelNode label)
                    {
                        if (terminal != null)
                            terminals[label.Symbol] = terminal;
                    }
                    else
                    {
                        terminal = GetReturn(child);
                        CollectTerminalLabels(child, terminals);
                    }
                }

                break;
            case IfStmtNode statement:
                CollectTerminalLabels(statement.True, terminals);

                if (statement.False != null)
                    CollectTerminalLabels(statement.False, terminals);

                break;
            case WhileStmtNode loop:
                CollectTerminalLabels(loop.Body, terminals);
                break;
        }
    }

    private static ReturnNode? GetReturn(Node node)
        => node switch
        {
            ReturnNode terminal => terminal,
            BlockNode { Nodes.Length: 1 } block => GetReturn(block.Nodes[0]),
            _ => null,
        };

    private static Node ReplaceGotoWithReturn(Node node, Dictionary<Symbol, ReturnNode> terminals)
        => node switch
        {
            IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier
                when terminals.TryGetValue(identifier.Symbol, out var terminal) => terminal,
            GotoNode { Node: IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier }
                when terminals.TryGetValue(identifier.Symbol, out var terminal) => terminal,
            IfStmtNode statement => statement with
            {
                True = ReplaceGotoWithReturn(statement.True, terminals),
                False = statement.False == null ? null : ReplaceGotoWithReturn(statement.False, terminals),
            },
            BlockNode block => RewriteBlock(block, terminals),
            WhileStmtNode loop => loop with
            {
                Body = (BlockNode)ReplaceGotoWithReturn(loop.Body, terminals),
            },
            _ => node,
        };

    private static BlockNode RewriteBlock(BlockNode block, Dictionary<Symbol, ReturnNode> terminals)
    {
        var nodes = block.Nodes.Select(child => ReplaceGotoWithReturn(child, terminals)).ToList();

        for (var index = nodes.Count - 1; index > 0; index--)
        {
            if (nodes[index] is not LabelNode label || !terminals.ContainsKey(label.Symbol)
                || !AstControlFlowHelpers.EndsControlFlow(nodes[index - 1]))
                continue;

            var end = AstControlFlowHelpers.NextLabelIndex(nodes, index);

            // Keep the original return if execution can reach it without a goto.
            if (end == index + 1 || end == index + 2 && GetReturn(nodes[index + 1]) != null)
                nodes.RemoveRange(index, end - index);
        }

        return block with { Nodes = nodes.ToImmutableArray() };
    }
}
