using System.IO;

namespace Revbro.Core.Elf.Operations;

public interface IOperation
{
    Instruction Read(int extended, BinaryReader reader);
}