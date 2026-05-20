using System.IO;

namespace Revbro.Core.Elf.Parser;

public interface IProcessor
{
    void Process(ElfFile file, BinaryReader reader);
}