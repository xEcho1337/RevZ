using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Gee.External.Capstone;
using Gee.External.Capstone.X86;
using Revbro.Core.Decompilation.SSA;
using Revbro.Core.Elf;

namespace Revbro.Core.Decompilation;

public class Decompiler(ElfFile file)
{
    private ElfFile File => file;

    private readonly Dictionary<Elf.Section.ElfSection, SSA.SSA> Sections = [];

#if DEBUG
    private bool _already_ran;
#endif

    public void Run()
    {
#if DEBUG
        Debug.Assert(!_already_ran, "cannot run Decompiler twice");
        _already_ran = true;
#endif

        var execSections = File.Sections
            .Where(s => (s.Header.Flags & 0x4) != 0) // SHF_EXECINSTR
            .OrderBy(s => s.Header.Address);

        const X86DisassembleMode mode = X86DisassembleMode.LittleEndian;
        using var disassembler = CapstoneDisassembler.CreateX86Disassembler(mode);

        disassembler.EnableInstructionDetails = true;
        disassembler.DisassembleSyntax = DisassembleSyntax.Intel;

        var ssa_builder = new SSABuilder((byte)(File.Architecture == ElfArch.x64 ? 8 : 4));
        foreach (var section in execSections)
        {
            var x86Instructions = disassembler.Disassemble(section.Data, (long)section.Header.Address);

            Sections[section] = ssa_builder.Build(x86Instructions);

            /*Console.WriteLine($"\n--# SECTION {section.Name} #--");
            for (int i = 0; i < ssa.Blocks.Count; i++)
            {
                var block = ssa.Blocks[i];

                Console.WriteLine($"  START OF BLOCK {i}:");
                foreach (var instr in block.Instructions)
                    Console.WriteLine($"\t0x{instr.Item2:X8}: {instr.Item1}");
                Console.WriteLine($"\t0x{block.Terminator.Item2:X8}: {block.Terminator.Item1}");
            }*/
        }
    }
}
