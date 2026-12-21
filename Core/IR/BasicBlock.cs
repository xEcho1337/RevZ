using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics;

namespace RevZ.Core.IR;

public class BasicBlock
{
    // Captured at build time: optimizations can remove the first instruction.
    public ulong EntryAddress { get; }
    private readonly string? _label;
    public FrozenSet<BasicBlock> Predecessors { get; private set; }

    internal void SetPredecessors(IEnumerable<BasicBlock> predecessors)
        => Predecessors = predecessors.ToFrozenSet();
    public List<(Instruction, ulong)> Instructions { get; }
    public (Instruction, ulong) Terminator { get; set; }
    
    public BasicBlock(
        ulong entryAddress,
        List<BasicBlock> predecessors,
        List<(Instruction, ulong)> instructions,
        (Instruction, ulong) terminator,
        string? label = null)
    {
        EntryAddress = entryAddress;
        _label = label;

        Predecessors = predecessors.ToFrozenSet();

        Instructions = instructions;
        Terminator = terminator;
    }

    public string GetLabel() => _label ?? $"LABEL_{EntryAddress:X}";
}
