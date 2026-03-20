using System.IO;

namespace Disassembler.Core.Elf.Operations.Impl;

public class PushOperation(int reg) : IOperation
{
    public Instruction Read(int extended, BinaryReader reader)
    {
        // 0100 WRXB
        var rexW = (extended & 0b1000) != 0;
        var regEx = (extended & 0b100) != 0;
        var size = rexW ? 64 : 32;
        return new Instruction(0, "push", [
            RegisterOperand.FromVal(reg, regEx, size)
        ]);
    }
}
