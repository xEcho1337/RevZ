using System.IO;

namespace RevZ.Core.Elf.Parser;

public interface IProcessor
{
    void Process(ElfFile file, BinaryReader reader);
}