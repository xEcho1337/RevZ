using System.IO;

namespace Disassembler.Core.Elf.Parser;

public interface IReader
{
    void Process(ElfFile file, BinaryReader reader);
}