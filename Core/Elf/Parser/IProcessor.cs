using System.IO;

namespace Revbrrr.Core.Elf.Parser;

public interface IProcessor
{
    void Process(ElfFile file, BinaryReader reader);
}