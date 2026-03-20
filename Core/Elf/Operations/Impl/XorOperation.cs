using System.IO;

namespace Disassembler.Core.Elf.Operations.Impl;

public class XorOperation : IOperation
{
    public Instruction Read(int extended, BinaryReader reader)
    {
        var val = reader.ReadByte();

        var mod = (val >> 6) & 3;
        var reg = (val >> 3) & 7;
        var rm = val & 7;

        // 0100 WRXB
        var rexW = (extended & 0b1000) != 0;
        var regEx = (extended & 0b100) != 0;
        var rmEx = (extended & 0b001) != 0;
        var size = rexW ? 64 : 32;

        var rmOperand = RegisterOperand.FromVal(rm, rmEx, size);
        var src = RegisterOperand.FromVal(reg, regEx, size);
        
        // rm depends on whether mod is a register (11 in bin) or not
        IOperand dest = mod == 0b11
            ? rmOperand
            : new MemoryOperand(rmOperand.Register, null, null, 1, 0, size);

        return new Instruction(0, "xor", [dest, src]);
    }
}
