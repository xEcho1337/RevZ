using System;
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
        Func<SSA.Instruction, bool> isTerminator = (instr) => instr is SSA.Unreachable || instr is SSA.Branch || instr is SSA.CBranch || instr is SSA.Return;

        foreach (var instr in _instructions)
        {
            Debug.Assert(
                !isTerminator(instr.Item1),
                "A block cannot contain a terminator instruction"
            );
        }

        Debug.Assert(isTerminator(_terminator.Item1), "Terminator instruction is wrong");
#endif

        Instructions = _instructions;
        Terminator = _terminator;
    }
}
