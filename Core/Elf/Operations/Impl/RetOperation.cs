using System.IO;

namespace Revbrrr.Core.Elf.Operations.Impl;

public class RetOperation : IOperation
{
    public Instruction Read(int extended, BinaryReader reader)
    {
        return new Instruction(0, "ret", []);
    }
}