using System;
using System.IO;
using System.Linq;
using Gee.External.Capstone;
using Gee.External.Capstone.X86;
using Revbro.Core.Decompilation.SSA;

namespace Revbro.Core.Elf.Parser.Impl;

public class InstructionProcessor : IProcessor
{
    public void Process(ElfFile file, BinaryReader reader)
    {
        {
            var execSections = file.Sections
                .Where(s => (s.Header.Flags & 0x4) != 0) // SHF_EXECINSTR
                .OrderBy(s => s.Header.Address);

            //

            const X86DisassembleMode mode = X86DisassembleMode.LittleEndian;
            using var disassembler = CapstoneDisassembler.CreateX86Disassembler(mode);

            disassembler.EnableInstructionDetails = true;
            disassembler.DisassembleSyntax = DisassembleSyntax.Intel;

            foreach (var section in execSections)
            {
                var x86Instructions = disassembler.Disassemble(section.Data, (long)section.Header.Address);

                var ssa = new SSABuilder((byte)(file.Architecture == ElfArch.x64 ? 8 : 4)).Build(x86Instructions);

                Console.WriteLine($"\n--# SECTION {section.Name} #--");
                for (int i = 0; i < ssa.Blocks.Count; i++)
                {
                    var block = ssa.Blocks[i];

                    Console.WriteLine($"  START OF BLOCK {i}:");
                    foreach (var instr in block.Instructions)
                        Console.WriteLine($"\t0x{instr.Item2:X8}: {instr.Item1}");
                    Console.WriteLine($"\t0x{block.Terminator.Item2:X8}: {block.Terminator.Item1}");
                }
            }

            Environment.Exit(67);
        }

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
