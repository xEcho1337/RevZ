using System.IO;

namespace Revbrrr.Core.Elf.Operations;

public interface IOperation
{
    Instruction Read(int extended, BinaryReader reader);
}