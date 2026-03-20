using System.Collections.Generic;
using System.IO;
using Disassembler.Core.Elf.Parser.Impl;

namespace Disassembler.Core.Elf.Parser;

public class ElfParser(ElfFile file, BinaryReader binaryReader)
{
    private readonly List<IReader> _pipeline = [
        new SectionProcessor(),
        new SymTableProcessor(),
        new InstructionProcessor()
    ];

    public void TraversePipeline()
    {
        foreach (var reader in _pipeline)
        {
            reader.Process(file, binaryReader);
        }
    }
}