using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace RevZ.Core.IR;

public class BasicBlock
{
    // Captured at build time: optimizations can remove the first instruction.
    public ulong EntryAddress { get; }
    public FrozenSet<BasicBlock> Predecessors { get; private set; }

    internal void SetPredecessors(IEnumerable<BasicBlock> predecessors)
        => Predecessors = predecessors.ToFrozenSet();
    public List<(Instruction, ulong)> Instructions { get; }
    public (Instruction, ulong) Terminator { get; set; }
    
    public BasicBlock(
        ulong entryAddress,
        List<BasicBlock> predecessors,
        List<(Instruction, ulong)> instructions,
        (Instruction, ulong) terminator)
    {
        EntryAddress = entryAddress;

#if DEBUG
        foreach (var instr in instructions)
        {
            Debug.Assert(
                instr.Item1 is not IR.Terminator,
                "A block cannot contain a terminator instruction"
            );
        }

        Debug.Assert(terminator.Item1 is Terminator, "Terminator instruction is wrong");
#endif

        Predecessors = predecessors.ToFrozenSet();

        Instructions = instructions;
        Terminator = terminator;
    }

    public string GetLabel() => $"LABEL_{EntryAddress:X}";
}
