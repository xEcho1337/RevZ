using System.Collections.Generic;
using System.IO;
using Disassembler.Core.Elf.Parser.Impl;

namespace Disassembler.Core.Elf.Parser;

public class ElfParser(ElfFile file, BinaryReader binaryReader)
{
    private readonly List<IProcessor> _pipeline = [
        new SectionProcessor(),
        new SymTableProcessor(),
        new InstructionProcessor(),
        new RelocationProcessor(),
        new FunctionsProcessor(),
        new OperandReferenceProcessor(),
    ];

    public void TraversePipeline()
    {
        foreach (var reader in _pipeline)
        {
            reader.Process(file, binaryReader);
        }
    }
}
