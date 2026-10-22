using System.Collections.Generic;
using System.Collections.Immutable;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.IR;

/// <summary>
/// A natural loop. <see cref="Body"/> includes <see cref="Header"/> and is ordered by block address.
/// <see cref="BackEdge"/> is a representative latch when the header has multiple back edges.
/// </summary>
public record Loop(BasicBlock Header, ImmutableArray<BasicBlock> Body, BasicBlock BackEdge, BasicBlock? ExitEdge);

public class Function(string name, SourceInfo startAddress)
{
    public SourceInfo StartAddress { get; } = startAddress;

    public string Name { get; set; } = name;
    public TypeInfo Type { get; set; } = new VoidType();
    public ImmutableArray<(TypeInfo, string)> Parameters = [];
    public CallingConvention? CallConv;

    public List<BasicBlock> Blocks { get; set; } = [];

    // TODO: remove
    public List<Value> Values { get; set; } = [];

    public List<Loop> Loops { get; init; } = [];
}
