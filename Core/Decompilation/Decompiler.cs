using System;
using System.Diagnostics;
using System.Linq;
using Gee.External.Capstone;
using Gee.External.Capstone.X86;
using Revbro.Core.Elf;
using Revbro.Core.IR;

namespace Revbro.Core.Decompilation;

public class Decompiler(ElfFile file)
{
    private ElfFile File => file;

#if DEBUG
    private bool _already_ran;
#endif

    public void Run()
    {
#if DEBUG
        Debug.Assert(!_already_ran, "cannot run Decompiler twice");
        _already_ran = true;
#endif

        Module mod = new();
        switch (File.Architecture)
        {
            case ElfArch.x86:
            case ElfArch.x64:
                {
                    const X86DisassembleMode mode = X86DisassembleMode.LittleEndian;
                    using var disassembler = CapstoneDisassembler.CreateX86Disassembler(mode);

                    disassembler.EnableInstructionDetails = true;
                    disassembler.DisassembleSyntax = DisassembleSyntax.Intel;

                    byte pointer_size = (byte)(File.Architecture == ElfArch.x64 ? 8 : 4);
                    foreach (var func in File.GetFunctions())
                    {
                        var section = File.Sections[func.SectionIdx];
                        int offset = (int)(func.Address - section.Header.Address);
                        var instructions = disassembler.Disassemble(section.Data.Skip(offset).ToArray(), (long)func.Address);

                        mod.Functions.Add(new x86.IRBuilder(pointer_size).Build(func.Name, instructions));
                    }
                }
                break;

            default:
                throw new NotImplementedException($"ELF: arch {File.Architecture} not supported");
        }

        foreach (var func in mod.Functions)
        {
            Console.WriteLine($"\n--# FUNCTION: {func.Name} #--");
            for (int i = 0; i < func.Blocks.Count; i++)
            {
                var block = func.Blocks[i];

                Console.WriteLine($"  START OF BLOCK {i}:\t\t# pred: {string.Join(", ", block.Predecessors.Select(p => $"{p.StartAddress():X8}"))}");
                foreach (var instr in block.Instructions)
                    Console.WriteLine($"\t0x{instr.Item2:X8}: {instr.Item1}");
                Console.WriteLine($"\t0x{block.Terminator.Item2:X8}: {block.Terminator.Item1}");
            }
        }
    }
}
