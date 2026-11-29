using System;

namespace RevZ.Core.Patching;

public sealed class InstructionPatchRequestedEventArgs(AsmInstruction instruction) : EventArgs
{
    public AsmInstruction Instruction { get; } = instruction;
}
