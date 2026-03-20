using System.IO;

namespace Disassembler.Core.Elf.Operations;

public interface IOperation
{
    Instruction Read(int extended, BinaryReader reader);
}