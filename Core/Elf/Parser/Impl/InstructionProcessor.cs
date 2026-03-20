using System;
using System.IO;
using Disassembler.Core.Elf.Disassembler.Impl;

namespace Disassembler.Core.Elf.Parser.Impl;

public class InstructionProcessor : IReader
{
    public void Process(ElfFile file, BinaryReader reader)
    {
        var section = file.GetSection(".text");
        
        if (section == null) 
            throw new Exception("No .text section found");
        
        var disassembler = new CapstoneNetDisassembler();
        var instructions = disassembler.Disassemble(file.Architecture, section);

        file.Instructions.Clear();
        file.Instructions.AddRange(instructions);
    }
}