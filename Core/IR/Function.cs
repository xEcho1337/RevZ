using System.Collections.Generic;
using System.Collections.Immutable;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.IR;

// Body includes Header and is ordered by block address; BackEdge is one representative latch.
public record Loop(BasicBlock Header, ImmutableArray<BasicBlock> Body, BasicBlock BackEdge, BasicBlock? ExitEdge);

public class Function(string name, SourceInfo startAddress)
{
    public SourceInfo StartAddress { get; } = startAddress;

    public string Name { get; set; } = name;
    public TypeInfo Type { get; set; } = new VoidType();
    public ImmutableArray<(TypeInfo, string)> Parameters = [];
    public CallingConvention? CallConv;
    public bool IsExternal { get; init; }

    public List<BasicBlock> Blocks { get; set; } = [];

    // TODO: remove
    public List<Value> Values { get; set; } = [];

    public List<Loop> Loops { get; init; } = [];
}
