using System.IO;

namespace Disassembler.Core.Elf.Operations;

public interface IOperation
{
    InstructionX64 Read(int extended, BinaryReader reader);
}