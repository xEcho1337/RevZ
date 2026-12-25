using System.Collections.Generic;
using System.Collections.Immutable;
using RevZ.Core.IR.IRBuilder;
using RevZ.Core.Analysis;

namespace RevZ.Core.IR;

// Body includes Header and is ordered by block address; BackEdge is one representative latch.
public record Loop(BasicBlock Header, ImmutableArray<BasicBlock> Body, BasicBlock BackEdge, BasicBlock? ExitEdge);

public sealed record RegisterWrite(Register Register, Value Value, ulong Address, ulong BlockAddress);

public class Function(string name, ulong startAddress)
{
    public byte PointerSize { get; init; } = 8;
    public bool HasReturnAddress { get; init; } = true;
    public IReadOnlyList<RegisterWrite> RegisterWrites { get; init; } = [];
    public StackFrameLayout? StackFrame { get; internal set; }

    public ulong StartAddress { get; } = startAddress;

    public string Name { get; set; } = name;
    public TypeInfo Type => ReturnType;
    public TypeInfo ReturnType { get; set; } = new UnknownType(TypeInfo.Bit64);
    public ImmutableArray<(TypeInfo, string)> Parameters = [];
    public CallingConvention? CallConv;
    public bool IsExternal { get; set; }
    public bool HasSignature { get; set; }
    public bool IsVariadic { get; set; }
    public List<BasicBlock> Blocks { get; set; } = [];
    // TODO: remove
    public List<Value> Values { get; set; } = [];
    public List<Loop> Loops { get; } = [];
}
