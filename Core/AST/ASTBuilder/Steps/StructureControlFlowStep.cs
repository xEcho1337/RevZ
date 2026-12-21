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
                    Body = (BlockNode)TrimLoopTail(StructureBlock(loop.Body, symbols, references, true), loop.Body.SymbolTable),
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
                if (!TryStructureJoin(nodes, index, symbols, references)
                    && !TryInlineGotoDiamond(nodes, index, symbols, references))
                    continue;

                changed = true;
                break;
            }
        }

        SimplifyTerminalIfs(nodes);
        return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
    }

    private static Node TrimLoopTail(Node node, SymbolTable symbols)
    {
        switch (node)
        {
            case ContinueStmtNode:
                return new BlockNode(symbols, []);
            case BlockNode { Nodes.Length: > 0 } block:
                var tail = TrimLoopTail(block.Nodes[^1], block.SymbolTable);
                if (tail is BlockNode { Nodes.Length: 0 })
                    return TrimLoopTail(block with { Nodes = block.Nodes[..^1] }, block.SymbolTable);

                return block with { Nodes = block.Nodes.SetItem(block.Nodes.Length - 1, tail) };
            case IfStmtNode statement:
                var trueBranch = TrimLoopTail(statement.True, symbols);
                var falseBranch = statement.False == null ? null : TrimLoopTail(statement.False, symbols);
                if (falseBranch is BlockNode { Nodes.Length: 0 })
                    falseBranch = null;

                if (trueBranch is BlockNode { Nodes.Length: 0 } && falseBranch != null)
                    return new IfStmtNode(new LogicalNotNode(statement.Condition), falseBranch, null);

                return statement with { True = trueBranch, False = falseBranch };
            default:
                // A nested loop handles its own continues during structuring.
                return node;
        }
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

    private static bool TryStructureJoin(
        List<Node> nodes,
        int ifIndex,
        SymbolTable symbols,
        Dictionary<Symbol, int> references)
    {
        if (nodes[ifIndex] is not IfStmtNode { False: not null } statement
            || !TrySplitBranch(statement.True, out var truePrefix, out var trueTarget)
            || !TrySplitBranch(statement.False, out var falsePrefix, out var falseTarget)
            || Equals(trueTarget, falseTarget)
            || ifIndex + 1 >= nodes.Count
            || nodes[ifIndex + 1] is not LabelNode entry
            || references.GetValueOrDefault(entry.Symbol) != 1)
            return false;

        var entryIsTrue = Equals(entry.Symbol, trueTarget);
        if (!entryIsTrue && !Equals(entry.Symbol, falseTarget))
            return false;

        var join = entryIsTrue ? falseTarget : trueTarget;
        var joinIndex = AstControlFlowHelpers.NextLabelIndex(nodes, ifIndex + 1);
        if (joinIndex >= nodes.Count || nodes[joinIndex] is not LabelNode joinLabel
            || !Equals(joinLabel.Symbol, join))
            return false;

        var entryNodes = nodes.GetRange(ifIndex + 2, joinIndex - ifIndex - 2);
        if (AstControlFlowHelpers.ContainsLabel(entryNodes))
            return false;

        // Both arms reconverge here; retain the shared continuation in place.
        if (entryNodes.Count > 0 && Equals(GetBranchTarget(entryNodes[^1]), join))
            entryNodes.RemoveAt(entryNodes.Count - 1);
        entryNodes.InsertRange(0, entryIsTrue ? truePrefix : falsePrefix);
        var otherNodes = entryIsTrue ? falsePrefix : truePrefix;
        var condition = entryIsTrue ? statement.Condition : new LogicalNotNode(statement.Condition);
        nodes[ifIndex] = new IfStmtNode(condition,
            new BlockNode(symbols, entryNodes.ToImmutableArray()),
            otherNodes.Count == 0 ? null : new BlockNode(symbols, otherNodes.ToImmutableArray()));
        nodes.RemoveRange(ifIndex + 1, joinIndex - ifIndex - 1);
        return true;
    }

    private static bool TrySplitBranch(Node branch, out List<Node> prefix, out Symbol target)
    {
        prefix = branch is BlockNode block ? block.Nodes.ToList() : [branch];
        target = prefix.Count == 0 ? null! : GetBranchTarget(prefix[^1])!;
        if (target == null)
            return false;
        prefix.RemoveAt(prefix.Count - 1);
        return !AstControlFlowHelpers.ContainsLabel(prefix)
            && !AstControlFlowHelpers.EndsControlFlow(prefix);
    }

    private static Symbol? GetBranchTarget(Node node)
        => node switch
        {
            IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier => identifier.Symbol,
            GotoNode { Node: IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier } => identifier.Symbol,
            _ => null,
        };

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
