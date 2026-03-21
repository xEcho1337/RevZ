using System.IO;

namespace Disassembler.Core.Elf.Parser;

public interface IProcessor
{
    void Process(ElfFile file, BinaryReader reader);
}