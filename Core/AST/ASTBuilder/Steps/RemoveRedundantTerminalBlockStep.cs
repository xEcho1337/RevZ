using System.Linq;
using System.Collections.Immutable;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class RemoveRedundantTerminalBlockStep : IAstStep
{
    public void Run(AstFunctionContext context)
    {
        if (context.Body.Nodes is not [.. var prefix, BlockNode { Nodes: [ReturnNode terminal] }]
            || terminal.Value != null)
            return;

        context.Body = context.Body with
        {
            Nodes = prefix.Append(terminal).ToImmutableArray()
        };
    }
}
