using System.IO;

namespace Revbro.Core.Elf.Operations.Impl;

public class UnkOperation : IOperation
{
    public Instruction Read(int extended, BinaryReader reader)
    {
        return new Instruction(0, "??", []);
    }
}
