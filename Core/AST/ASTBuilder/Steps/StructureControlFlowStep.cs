using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class StructureControlFlowStep : IAstStep
{
    public void Run(AstFunctionContext context)
    {
        context.LabelReferences = AstLabelReferences.Collect(context.Body);
        context.Body = StructureBlock(
            context.Body,
            context.Symbols,
            context.LabelReferences,
            true);
    }

    private static BlockNode StructureBlock(
        BlockNode blockNode,
        SymbolTable symbols,
        Dictionary<Symbol, int> references,
        bool allowDiamondInlining)
    {
        var nodes = blockNode.Nodes.ToList();

        for (var index = 0; index < nodes.Count; index++)
        {
            nodes[index] = nodes[index] switch
            {
                IfStmtNode statement => statement with
                {
                    True = ReplaceChild(statement.True, symbols, references, allowDiamondInlining),
                    False = statement.False == null
                        ? null
                        : ReplaceChild(statement.False, symbols, references, allowDiamondInlining),
                },
                WhileStmtNode loop => loop with
                {
                    Body = StructureBlock(loop.Body, symbols, references, true),
                },
                _ => nodes[index],
            };
        }

        if (!allowDiamondInlining)
        {
            SimplifyTerminalIfs(nodes);
            return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
        }

        var changed = true;
        while (changed)
        {
            changed = false;
            for (var index = 0; index < nodes.Count; index++)
            {
                if (!TryStructureFallthrough(nodes, index, symbols, references)
                    && !TryInlineGotoDiamond(nodes, index, symbols, references))
                    continue;

                changed = true;
                break;
            }
        }

        SimplifyTerminalIfs(nodes);
        return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
    }

    private static void SimplifyTerminalIfs(List<Node> nodes)
    {
        var changed = true;
        while (changed)
        {
            changed = false;
            for (var index = 0; index < nodes.Count; index++)
            {
                if (nodes[index] is not IfStmtNode statement
                    || statement.False == null
                    || !TryGetReturn(statement.True, out var terminal)
                    || !AstControlFlowHelpers.EndsControlFlow(statement.False))
                    continue;

                nodes[index] = new IfStmtNode(
                    new LogicalNotNode(statement.Condition),
                    statement.False,
                    null);
                nodes.Insert(index + 1, terminal);
                changed = true;
                break;
            }
        }
    }

    private static bool TryGetReturn(Node node, out ReturnNode terminal)
    {
        switch (node)
        {
            case ReturnNode @return:
                terminal = @return;
                return true;
            case BlockNode { Nodes.Length: 1 } block when block.Nodes[0] is ReturnNode @return:
                terminal = @return;
                return true;
            default:
                terminal = null!;
                return false;
        }
    }

    private static Node ReplaceChild(
        Node node,
        SymbolTable symbols,
        Dictionary<Symbol, int> references,
        bool allowDiamondInlining)
        => node is BlockNode block
            ? StructureBlock(block, symbols, references, allowDiamondInlining)
            : node;

    private static bool TryStructureFallthrough(
        List<Node> nodes,
        int ifIndex,
        SymbolTable symbols,
        Dictionary<Symbol, int> references)
    {
        if (nodes[ifIndex] is not IfStmtNode
            {
                True: IdentifierNode { Symbol.Kind: SymbolKind.Label } trueTarget,
                False: IdentifierNode { Symbol.Kind: SymbolKind.Label } falseTarget
            } statement
            || ifIndex + 1 >= nodes.Count
            || nodes[ifIndex + 1] is not LabelNode firstLabel
            || references.GetValueOrDefault(firstLabel.Symbol) != 1)
            return false;

        var firstIsTrue = Equals(firstLabel.Symbol, trueTarget.Symbol);
        if (!firstIsTrue && !Equals(firstLabel.Symbol, falseTarget.Symbol))
            return false;

        var continuation = firstIsTrue ? falseTarget.Symbol : trueTarget.Symbol;
        var end = AstControlFlowHelpers.NextLabelIndex(nodes, ifIndex + 1);
        if (end >= nodes.Count || nodes[end] is not LabelNode merge || !Equals(merge.Symbol, continuation))
            return false;

        var branchNodes = nodes.GetRange(ifIndex + 2, end - ifIndex - 2);
        if (AstControlFlowHelpers.ContainsLabel(branchNodes))
            return false;

        // The skipped block stays conditional; the common continuation stays in place.
        nodes[ifIndex] = new IfStmtNode(
            firstIsTrue ? statement.Condition : new LogicalNotNode(statement.Condition),
            new BlockNode(symbols, branchNodes.ToImmutableArray()),
            null);
        nodes.RemoveRange(ifIndex + 1, end - ifIndex - 1);
        return true;
    }

    private static bool TryInlineGotoDiamond(
        List<Node> nodes,
        int ifIndex,
        SymbolTable symbols,
        Dictionary<Symbol, int> references)
    {
        if (nodes[ifIndex] is not IfStmtNode statement
            || statement.True is not IdentifierNode trueIdentifier
            || statement.False is not IdentifierNode falseIdentifier
            || trueIdentifier.Symbol.Kind != SymbolKind.Label
            || falseIdentifier.Symbol.Kind != SymbolKind.Label)
            return false;

        if (references.GetValueOrDefault(trueIdentifier.Symbol) != 1
            || references.GetValueOrDefault(falseIdentifier.Symbol) != 1)
            return false;

        var trueLabelIndex = -1;
        var falseLabelIndex = -1;
        for (var index = ifIndex + 1; index < nodes.Count; index++)
        {
            if (nodes[index] is not LabelNode label)
                continue;
            if (label.Symbol == trueIdentifier.Symbol)
                trueLabelIndex = index;
            if (label.Symbol == falseIdentifier.Symbol)
                falseLabelIndex = index;
        }

        if (trueLabelIndex < 0 || falseLabelIndex < 0)
            return false;

        if (falseLabelIndex == ifIndex + 1 && trueLabelIndex > falseLabelIndex)
        {
            var falseNodes = nodes.GetRange(
                falseLabelIndex + 1,
                trueLabelIndex - falseLabelIndex - 1);
            if (!AstControlFlowHelpers.EndsControlFlow(falseNodes)
                || AstControlFlowHelpers.ContainsLabel(falseNodes))
                return false;

            var trueEnd = AstControlFlowHelpers.NextLabelIndex(nodes, trueLabelIndex);
            var trueNodes = nodes.GetRange(
                trueLabelIndex + 1,
                trueEnd - trueLabelIndex - 1);
            if (AstControlFlowHelpers.ContainsLabel(trueNodes))
                return false;

            nodes.RemoveRange(ifIndex, trueEnd - ifIndex);
            nodes.Insert(ifIndex, new IfStmtNode(
                statement.Condition,
                new BlockNode(symbols, trueNodes.ToImmutableArray()),
                new BlockNode(symbols, falseNodes.ToImmutableArray())));
            return true;
        }

        if (trueLabelIndex == ifIndex + 1 && falseLabelIndex > trueLabelIndex)
        {
            var trueNodes = nodes.GetRange(
                trueLabelIndex + 1,
                falseLabelIndex - trueLabelIndex - 1);
            if (!AstControlFlowHelpers.EndsControlFlow(trueNodes)
                || AstControlFlowHelpers.ContainsLabel(trueNodes))
                return false;

            var falseEnd = AstControlFlowHelpers.NextLabelIndex(nodes, falseLabelIndex);
            var falseNodes = nodes.GetRange(
                falseLabelIndex + 1,
                falseEnd - falseLabelIndex - 1);
            if (AstControlFlowHelpers.ContainsLabel(falseNodes))
                return false;

            nodes.RemoveRange(ifIndex, falseEnd - ifIndex);
            nodes.Insert(ifIndex, new IfStmtNode(
                statement.Condition,
                new BlockNode(symbols, trueNodes.ToImmutableArray()),
                new BlockNode(symbols, falseNodes.ToImmutableArray())));
            return true;
        }

        return false;
    }
}
