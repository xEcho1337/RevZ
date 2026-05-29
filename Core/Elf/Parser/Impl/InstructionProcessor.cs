using System;
using System.IO;
using Revbro.Core.Decompilation;

namespace Revbro.Core.Elf.Parser.Impl;

public class InstructionProcessor : IProcessor
{
    public void Process(ElfFile file, BinaryReader reader)
    {
        var decompiler = new Decompiler(file);
        decompiler.Run();
        Environment.Exit(67);

        /*
                file.Instructions.Clear();

                var execSections = file.Sections
                    .Where(s => (s.Header.Flags & 0x4) != 0) // SHF_EXECINSTR
                    .OrderBy(s => s.Header.Address);

                var disassembler = new CapstoneNetDisassembler();

                foreach (var section in execSections)
                {
                    var instructions = disassembler.Disassemble(file.Architecture, section, (long)section.Header.Address);

                    if (instructions.Count <= 0) continue;

                    instructions[0].Comment = $"Section {section.Name}";
                    file.Instructions.AddRange(instructions);
                }
        */
    }
}
