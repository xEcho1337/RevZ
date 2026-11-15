using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class RemoveUnreferencedLabelsStep : IAstStep
{
    public void Run(AstFunctionContext context)
    {
        context.LabelReferences = AstLabelReferences.Collect(context.Body);
        context.Body = (BlockNode)RemoveUnreferencedLabels(
            context.Body,
            context.LabelReferences.Keys.ToHashSet());
    }

    private static Node RemoveUnreferencedLabels(Node node, HashSet<Symbol> referenced)
        => node switch
        {
            BlockNode block => new BlockNode(
                block.SymbolTable,
                block.Nodes
                    .Where(child => child is not LabelNode label || referenced.Contains(label.Symbol))
                    .Select(child => RemoveUnreferencedLabels(child, referenced))
                    .ToImmutableArray()),
            IfStmtNode statement => statement with
            {
                True = RemoveUnreferencedLabels(statement.True, referenced),
                False = statement.False == null
                    ? null
                    : RemoveUnreferencedLabels(statement.False, referenced),
            },
            WhileStmtNode loop => loop with
            {
                Body = (BlockNode)RemoveUnreferencedLabels(loop.Body, referenced),
            },
            _ => node,
        };
}
