using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class InlineAddressAliasesStep : IAstStep
{
    public void Run(AstFunctionContext context)
        => context.Body = InlineAddressAliases(context.Body);

    private static BlockNode InlineAddressAliases(BlockNode blockNode)
    {
        const int maxAliasInliningNodes = 4096;
        if (blockNode.Nodes.Length > maxAliasInliningNodes)
            return blockNode;

        var result = new List<Node>();
        var source = blockNode.Nodes
            .SelectMany(node => node is BlockNode nested && nested.Nodes.All(IsSimpleDeclaration)
                ? nested.Nodes
                : [node])
            .ToArray();

        for (var i = 0; i < source.Length; i++)
        {
            var current = InlineAddressAliasesNode(source[i]);
            // Edge copies and loop-carried updates are mutable definitions, not aliases.
            if (current is AssignNode)
            {
                result.Add(current);
                continue;
            }
            Symbol? symbol = current switch
            {
                VarDeclNode declaration => declaration.Symbol,
                AssignNode { Lhs: IdentifierNode identifier } => identifier.Symbol,
                _ => null,
            };
            Node? value = current switch
            {
                VarDeclNode declaration => declaration.Value,
                AssignNode { Rhs: var rhs } => rhs,
                _ => null,
            };

            var references = value is null || symbol is null
                ? 0
                : source.Skip(i + 1).Sum(node => AstNodeAnalysis.CountReferences(node, symbol));
            var isStaticAddressAlias = symbol is not null && IsStaticAddressAlias(value);
            var pointerAliasIsStoreAddress = symbol is { Type: PointerType }
                && PointerAliasOnlyUsedAsStoreAddress(source, i + 1, symbol);
            var staticPointerAlias = symbol is { Type: PointerType }
                && isStaticAddressAlias
                && !PointerAliasHasReassignment(source, i + 1, symbol);
            var canInlineAlias = symbol is { Type: PointerType }
                ? staticPointerAlias
                    || pointerAliasIsStoreAddress
                    || references == 1
                    && IsInlineSafe(value)
                : isStaticAddressAlias || IsInlineSafe(value);

            if (canInlineAlias
                && value is not null
                && references > 0
                && symbol != null
                && !source.Skip(i + 1).Any(node => AssignsSymbol(node, symbol))
                && !source.Skip(i + 1).Any(node => ChangesDependencies(node, value))
                && (symbol is { Type: PointerType } || isStaticAddressAlias || references == 1))
            {
                // Inlining must retain the declaration's signed/unsigned conversion.
                if (symbol.Type is IntType targetType && value is IdentifierNode { Symbol.Type: IntType sourceType }
                    && targetType.Size == sourceType.Size && targetType.Signed != sourceType.Signed)
                    value = new CastNode(targetType, value);

                for (var j = i + 1; j < source.Length; j++)
                    source[j] = AstNodeRewriter.ReplaceSymbol(source[j], symbol, value);
                continue;
            }

            result.Add(current);
        }

        return new BlockNode(blockNode.SymbolTable, result.ToImmutableArray());
    }

    private static bool AssignsSymbol(Node node, Symbol symbol)
        => node switch
        {
            AssignNode { Lhs: IdentifierNode { Symbol: var target } } => ReferenceEquals(target, symbol),
            BlockNode block => block.Nodes.Any(child => AssignsSymbol(child, symbol)),
            IfStmtNode statement => AssignsSymbol(statement.True, symbol)
                || statement.False != null && AssignsSymbol(statement.False, symbol),
            WhileStmtNode loop => AssignsSymbol(loop.Body, symbol),
            _ => false,
        };

    private static bool ChangesDependencies(Node node, Node value)
        => node switch
        {
            AssignNode { Lhs: IdentifierNode identifier } => AstNodeAnalysis.CountReferences(value, identifier.Symbol) > 0,
            BlockNode block => block.Nodes.Any(child => ChangesDependencies(child, value)),
            IfStmtNode statement => ChangesDependencies(statement.True, value)
                || statement.False != null && ChangesDependencies(statement.False, value),
            WhileStmtNode loop => ChangesDependencies(loop.Body, value),
            _ => false,
        };

    private static bool IsSimpleDeclaration(Node node)
        => node is VarDeclNode or AssignNode;

    private static bool PointerAliasOnlyUsedAsStoreAddress(
        IReadOnlyList<Node> nodes,
        int start,
        Symbol symbol)
    {
        for (var i = start; i < nodes.Count; i++)
        {
            var node = nodes[i];
            switch (node)
            {
                case AssignNode assignment when ContainsStoreAddressUse(assignment.Lhs, symbol):
                    if (AstNodeAnalysis.CountReferences(assignment.Rhs, symbol) != 0)
                        return false;
                    break;
                case VarDeclNode declaration when AstNodeAnalysis.CountReferences(declaration.Value, symbol) != 0:
                    if (!PointerAliasOnlyUsedAsStoreAddress(nodes, i + 1, declaration.Symbol))
                        return false;
                    break;
                default:
                    if (AstNodeAnalysis.CountReferences(node, symbol) != 0)
                        return false;
                    break;
            }
        }

        return true;
    }

    private static bool PointerAliasHasReassignment(
        IReadOnlyList<Node> nodes,
        int start,
        Symbol symbol)
        => nodes.Skip(start).Any(node => node is AssignNode
            {
                Lhs: IdentifierNode { Symbol: var lhs }
            } && ReferenceEquals(lhs, symbol));

    private static bool ContainsStoreAddressUse(Node node, Symbol symbol)
        => node switch
        {
            MemAddressNode address => AstNodeAnalysis.CountReferences(address.Value, symbol) != 0,
            SegmentMemoryNode memory => AstNodeAnalysis.CountReferences(memory.Address, symbol) != 0,
            _ => false,
        };

    private static bool IsInlineSafe(Node? node)
        => node switch
        {
            null => false,
            IdentifierNode or StringLiteral or CharLiteral or NumberLiteral or BooleanLiteral => true,
            CastNode cast => IsInlineSafe(cast.Value),
            ConditionalExpressionNode conditional => IsInlineSafe(conditional.Condition)
                && IsInlineSafe(conditional.True) && IsInlineSafe(conditional.False),
            BinaryOperationNode operation => IsInlineSafe(operation.Lhs) && IsInlineSafe(operation.Rhs),
            ConditionNode condition => IsInlineSafe(condition.Lhs) && IsInlineSafe(condition.Rhs),
            LogicalNotNode logicalNot => IsInlineSafe(logicalNot.Value),
            MemAddressNode address => IsInlineSafe(address.Value),
            SegmentMemoryNode memory => IsInlineSafe(memory.Address),
            StackSlotNode slot => IsInlineSafe(slot.Address),
            _ => false,
        };

    private static bool IsStaticAddressAlias(Node? node)
        => node is StackSlotNode
            || node is MemAddressNode { Value: var address } && IsStaticAddressAlias(address)
            || node != null && StackSlotNode.IsAddress(node);

    private static Node InlineAddressAliasesNode(Node node)
        => node switch
        {
            BlockNode block => InlineAddressAliases(block),
            IfStmtNode statement => statement with
            {
                True = statement.True is BlockNode t ? InlineAddressAliases(t) : statement.True,
                False = statement.False is BlockNode f ? InlineAddressAliases(f) : statement.False,
            },
            WhileStmtNode loop => loop with { Body = InlineAddressAliases(loop.Body) },
            _ => node,
        };

}
