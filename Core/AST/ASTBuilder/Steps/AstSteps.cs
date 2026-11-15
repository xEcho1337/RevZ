using System.Collections.Generic;
using RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public interface IAstStep
{
    void Run(AstFunctionContext context);
}

public static class AstPipeline
{
    public static void Run(AstFunctionContext context, IEnumerable<IAstStep> steps)
    {
        foreach (var step in steps)
            step.Run(context);
    }
}

public sealed record AstFunctionContext(
    Function Function,
    SymbolTable Symbols,
    BlockNode Body)
{
    public BlockNode Body { get; set; } = Body;
    public Dictionary<Symbol, int> LabelReferences { get; set; } = [];
}
