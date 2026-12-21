using System.Collections.Generic;
using RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder.Steps;

internal sealed record AstLoopRegion(Loop Loop, IReadOnlySet<BasicBlock> Body)
{
    public BasicBlock? Continuation { get; init; }
}
