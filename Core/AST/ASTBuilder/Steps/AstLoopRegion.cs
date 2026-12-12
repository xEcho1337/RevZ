using System.Collections.Generic;
using RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder.Steps;

internal sealed record AstLoopRegion(
    int Start,
    int End,
    BasicBlock Header,
    bool NegateCondition,
    bool Infinite,
    BasicBlock? ImplicitBackEdge,
    BasicBlock? ExitBlock)
{
    public required Loop Loop { get; init; }
    public required IReadOnlySet<BasicBlock> Body { get; init; }
    public BasicBlock? Continuation { get; init; }
    public bool CanEmitInAddressOrder { get; init; } = true;
}
