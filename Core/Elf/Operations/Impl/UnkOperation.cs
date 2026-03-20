using System.IO;

namespace Disassembler.Core.Elf.Operations.Impl;

public class UnkOperation : IOperation
{
    public InstructionX64 Read(int extended, BinaryReader reader)
    {
        return new InstructionX64(0, "??", [new RegisterOperand("??")]);
    }
}