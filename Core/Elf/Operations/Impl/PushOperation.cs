using System.IO;

namespace Disassembler.Core.Elf.Operations.Impl;

public class PushOperation(int reg) : IOperation
{
    public InstructionX64 Read(int extended, BinaryReader reader)
    {
        // 0100 WRXB
        var rexW = (extended & 0b1000) != 0;
        var regEx = (extended & 0b100) != 0;
        return new InstructionX64(0, "push", [
            RegisterOperand.FromVal(reg, regEx, rexW)
        ]);
    }
}