using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class InlineUniqueGotoTargetsStep : IAstStep
{
    public void Run(AstFunctionContext context)
        => context.Body = InlineUniqueGotoTargets(context.Body);

    private static BlockNode InlineUniqueGotoTargets(BlockNode blockNode)
    {
        var nodes = blockNode.Nodes
            .Select(node => node switch
            {
                IfStmtNode statement => statement with
                {
                    True = statement.True is BlockNode t ? InlineUniqueGotoTargets(t) : statement.True,
                    False = statement.False is BlockNode f ? InlineUniqueGotoTargets(f) : statement.False,
                },
                WhileStmtNode loop => loop with { Body = InlineUniqueGotoTargets(loop.Body) },
                _ => node,
            })
            .ToList();

        while (true)
        {
            var references = AstLabelReferences.Collect(
                new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray()));
            var changed = false;

            for (var gotoIndex = 0; gotoIndex < nodes.Count; gotoIndex++)
            {
                var target = FindInlineTarget(nodes, gotoIndex, references);
                if (target == null)
                    continue;

                var labelIndex = nodes.FindIndex(gotoIndex + 1, node =>
                    node is LabelNode { Symbol: var label } && Equals(label, target));
                if (labelIndex <= gotoIndex)
                    continue;

                var end = AstControlFlowHelpers.NextLabelIndex(nodes, labelIndex);
                var targetNodes = nodes.GetRange(labelIndex + 1, end - labelIndex - 1);
                if (targetNodes.Count == 0
                    || AstControlFlowHelpers.ContainsLabel(targetNodes)
                    || targetNodes.Any(AstControlFlowHelpers.ContainsLoop)
                        && !(targetNodes.Count == 1 && targetNodes[0] is WhileStmtNode)
                    || !CanInlineTarget(nodes, end, blockNode.SymbolTable, targetNodes))
                    continue;

                var replacement = new BlockNode(blockNode.SymbolTable, targetNodes.ToImmutableArray());
                nodes = nodes
                    .Select((node, index) => index == gotoIndex
                        ? node is GotoNode ? replacement : ReplaceControlTarget(node, target, replacement)
                        : ReplaceControlTarget(node, target, replacement))
                    .ToList();
                nodes.RemoveRange(labelIndex, end - labelIndex);
                changed = true;
                break;
            }

            if (!changed)
                break;
        }

        return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
    }

    private static bool CanInlineTarget(
        List<Node> nodes,
        int end,
        SymbolTable symbols,
        List<Node> targetNodes)
    {
        if (targetNodes.Count == 1 && targetNodes[0] is WhileStmtNode)
            return true;

        if (AstControlFlowHelpers.EndsControlFlow(
                new BlockNode(symbols, targetNodes.ToImmutableArray())))
            return true;

        if (end >= nodes.Count || nodes[end] is not LabelNode)
            return false;

        var nextEnd = AstControlFlowHelpers.NextLabelIndex(nodes, end);
        var fallThrough = nodes.GetRange(end + 1, nextEnd - end - 1);
        return fallThrough.Count > 0
            && !AstControlFlowHelpers.ContainsLabel(fallThrough)
            && !fallThrough.Any(AstControlFlowHelpers.ContainsLoop)
            && AstControlFlowHelpers.EndsControlFlow(
                new BlockNode(symbols, fallThrough.ToImmutableArray()));
    }

    private static Symbol? FindInlineTarget(
        List<Node> nodes,
        int index,
        Dictionary<Symbol, int> references)
    {
        var target = FindControlTarget(nodes[index], references);
        return target?.Kind == SymbolKind.Label
            && references.GetValueOrDefault(target) == 1
            ? target
            : null;
    }

    private static Node ReplaceControlTarget(Node node, Symbol target, BlockNode replacement)
        => node switch
        {
            GotoNode @goto when IsTarget(@goto, target) => UnwrapReplacement(replacement),
            IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier when Equals(identifier.Symbol, target)
                => UnwrapReplacement(replacement),
            IfStmtNode statement => statement with
            {
                True = ReplaceBranchTarget(statement.True, target, replacement),
                False = statement.False == null
                    ? null
                    : ReplaceBranchTarget(statement.False, target, replacement),
            },
            BlockNode block => new BlockNode(
                block.SymbolTable,
                block.Nodes.Select(child => ReplaceControlTarget(child, target, replacement))
                    .ToImmutableArray()),
            _ => node,
        };

    private static Node UnwrapReplacement(BlockNode replacement)
        => replacement.Nodes.Length == 1 ? replacement.Nodes[0] : replacement;

    private static Symbol? GetDirectLabelTarget(Node node)
    {
        if (node is IdentifierNode { Symbol: var identifier }
            && identifier.Kind == SymbolKind.Label)
            return identifier;

        if (node is GotoNode @goto)
            return GetDirectLabelTarget(@goto.Node);

        if (node is not BlockNode { Nodes.Length: > 0 } block)
            return null;

        return block.Nodes.Length == 1
            ? GetDirectLabelTarget(block.Nodes[0])
            : null;
    }

    private static Symbol? FindControlTarget(Node node, Dictionary<Symbol, int> references)
        => node switch
        {
            IdentifierNode { Symbol: { Kind: SymbolKind.Label } symbol }
                when references.GetValueOrDefault(symbol) == 1 => symbol,
            GotoNode @goto => GetDirectLabelTarget(@goto.Node) is { } target
                && references.GetValueOrDefault(target) == 1
                ? target
                : null,
            IfStmtNode statement => FindControlTarget(statement.True, references)
                ?? (statement.False == null
                    ? null
                    : FindControlTarget(statement.False, references)),
            BlockNode block => block.Nodes
                .Select(child => FindControlTarget(child, references))
                .FirstOrDefault(symbol => symbol != null),
            _ => null,
        };

    private static bool IsTarget(Node node, Symbol target)
        => GetDirectLabelTarget(node) is { } symbol && Equals(symbol, target);

    private static Node ReplaceBranchTarget(Node branch, Symbol target, BlockNode replacement)
    {
        if (!IsTarget(branch, target))
            return ReplaceControlTarget(branch, target, replacement);

        if (branch is not BlockNode block || block.Nodes.Length == 1)
            return replacement;

        return new BlockNode(
            block.SymbolTable,
            block.Nodes[..^1].AddRange(replacement.Nodes));
    }
}
