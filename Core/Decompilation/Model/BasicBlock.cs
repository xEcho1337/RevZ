using System.Collections.Generic;
using System.Diagnostics;

namespace Revbro.Core.Decompilation.Model;

// Address of where the assembly instruction lives
using SourceInfo = nuint;

// Start and end address of block is not required since they are stored in the tuple
// with the instructions.
public class BasicBlock
{
    public List<(SSA.Instruction, SourceInfo)> Instructions { get; }
    public (SSA.Instruction, SourceInfo) Terminator { get; }

    public BasicBlock(List<(SSA.Instruction, SourceInfo)> _instructions, (SSA.Instruction, SourceInfo) _terminator)
    {
#if DEBUG
        foreach (var instr in _instructions)
        {
            Debug.Assert(
                instr.Item1 is not SSA.Terminator,
                "A block cannot contain a terminator instruction"
            );
        }

        Debug.Assert(_terminator.Item1 is SSA.Terminator, "Terminator instruction is wrong");
#endif

        Instructions = _instructions;
        Terminator = _terminator;
    }
}
