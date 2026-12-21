using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class CollapseConsecutiveLabelsStep : IAstStep
{
    public void Run(AstFunctionContext context)
    {
        var aliases = new Dictionary<Symbol, Symbol>();
        Collect(context.Body, aliases);
        if (aliases.Count > 0)
            context.Body = (BlockNode)Rewrite(context.Body, aliases);
    }

    private static void Collect(Node node, Dictionary<Symbol, Symbol> aliases)
    {
        switch (node)
        {
            case BlockNode block:
                Symbol? first = null;
                foreach (var child in block.Nodes)
                {
                    if (child is LabelNode label)
                    {
                        if (first == null)
                            first = label.Symbol;
                        else
                            aliases.Add(label.Symbol, first);
                    }
                    else
                    {
                        first = null;
                        Collect(child, aliases);
                    }
                }
                break;
            case IfStmtNode branch:
                Collect(branch.True, aliases);
                if (branch.False != null)
                    Collect(branch.False, aliases);
                break;
            case WhileStmtNode loop:
                Collect(loop.Body, aliases);
                break;
        }
    }

    private static Node Rewrite(Node node, Dictionary<Symbol, Symbol> aliases)
        => node switch
        {
            IdentifierNode identifier when aliases.TryGetValue(identifier.Symbol, out var first)
                => new IdentifierNode(first),
            GotoNode jump => new GotoNode(Rewrite(jump.Node, aliases)),
            IfStmtNode branch => branch with
            {
                True = Rewrite(branch.True, aliases),
                False = branch.False == null ? null : Rewrite(branch.False, aliases),
            },
            BlockNode block => block with
            {
                Nodes = block.Nodes.Where(child => child is not LabelNode label || !aliases.ContainsKey(label.Symbol))
                    .Select(child => Rewrite(child, aliases)).ToImmutableArray(),
            },
            WhileStmtNode loop => loop with { Body = (BlockNode)Rewrite(loop.Body, aliases) },
            _ => node,
        };
}
