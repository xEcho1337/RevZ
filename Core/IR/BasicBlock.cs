using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics;

namespace Revbro.Core.IR;

public class BasicBlock
{
    public FrozenSet<BasicBlock> Predecessors { get; }

    public List<(Instruction, SourceInfo)> Instructions { get; }
    public (Instruction, SourceInfo) Terminator { get; }

    public BasicBlock(List<BasicBlock> _predecessors, List<(Instruction, SourceInfo)> _instructions, (Instruction, SourceInfo) _terminator)
    {
#if DEBUG
        foreach (var instr in _instructions)
        {
            Debug.Assert(
                instr.Item1 is not IR.Terminator,
                "A block cannot contain a terminator instruction"
            );
        }

        Debug.Assert(_terminator.Item1 is Terminator, "Terminator instruction is wrong");
#endif

        Predecessors = _predecessors.ToFrozenSet();

        Instructions = _instructions;
        Terminator = _terminator;
    }

    public SourceInfo StartAddress()
    {
        if (Instructions.Count == 0)
            return Terminator.Item2;
        else
            return Instructions[0].Item2;
    }

    public string GetLabel()
        => $"LABEL_{StartAddress():X}";
}
