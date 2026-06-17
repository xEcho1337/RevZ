using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Gee.External.Capstone;
using Gee.External.Capstone.X86;
using Revbro.Core.AST;
using Revbro.Core.Elf;
using Revbro.Core.IR;

namespace Revbro.Core.Decompilation;

public class Decompiler(ElfFile file)
{
    public ElfFile File { get; } = file;

    public Dictionary<ElfFunction, AsmInstruction[]> Asm { get; } = [];

    private AST.AST? _ast;
    public AST.AST Ast => _ast ?? throw new Exception("Before getting Ast Decompiler needs to be ran");

#if DEBUG
    private bool _alreadyRan;
#endif

    public void Disassemble()
    {
        switch (File.Architecture)
        {
            case ElfArch.x86:
            case ElfArch.x64:
            {
                const X86DisassembleMode mode = X86DisassembleMode.LittleEndian;
                using var disassembler = CapstoneDisassembler.CreateX86Disassembler(mode);
                disassembler.EnableInstructionDetails = true;
                disassembler.DisassembleSyntax = DisassembleSyntax.Intel;

                var functionsBySection = File.GetFunctions()
                    .GroupBy(f => f.SectionIndex)
                    .ToDictionary(g => g.Key, g => g.OrderBy(f => f.Address).ToList());

                foreach (var (sectionIndex, functions) in functionsBySection)
                {
                    var section = File.Sections[sectionIndex];
                    var allInstructions = disassembler.Disassemble(
                        section.Data, (long)section.Header.Address)
                        .Select(x86.AsmInstruction.Translate)
                        .ToList();

                    for (var fi = 0; fi < functions.Count; fi++)
                    {
                        var func = functions[fi];
                        var endAddress = fi + 1 < functions.Count
                            ? functions[fi + 1].Address
                            : section.Header.Address + (ulong)section.Data.Length;

                        Asm[func] = allInstructions
                            .Where(i => i.Address >= func.Address && i.Address < endAddress)
                            .ToArray();
                    }
                }
            }
            break;

            default:
                throw new NotImplementedException($"ELF: arch {File.Architecture} not supported");
        }
    }

    public void Run()
    {
#if DEBUG
        Debug.Assert(!_alreadyRan, "cannot run Decompiler twice");
        _alreadyRan = true;
#endif

        Module mod;
        switch (File.Architecture)
        {
            case ElfArch.x86:
            case ElfArch.x64:
                {
                    mod = new Module(x86.CallingConventions.Conventions);

                    const X86DisassembleMode mode = X86DisassembleMode.LittleEndian;
                    using var disassembler = CapstoneDisassembler.CreateX86Disassembler(mode);

                    disassembler.EnableInstructionDetails = true;
                    disassembler.DisassembleSyntax = DisassembleSyntax.Intel;

                    byte pointer_size = (byte)(File.Architecture == ElfArch.x64 ? 8 : 4);
                    foreach (var func in File.GetFunctions())
                    {
                        var section = File.Sections[func.SectionIndex];
                        int offset = (int)(func.Address - section.Header.Address);
                        var instructions = disassembler.Disassemble(section.Data.Skip(offset).ToArray(), (long)func.Address);

                        Asm[func] = instructions.Select(x86.AsmInstruction.Translate).ToArray();

                        mod.Add(new x86.IRBuilder(pointer_size).Build(func.Name, instructions));
                    }
                }
                break;

            default:
                throw new NotImplementedException($"ELF: arch {File.Architecture} not supported");
        }
        mod.FinishIR();

        //mod.Print();

        PhiElimination.Run(mod);

        _ast = new ASTBuilder(mod).Build();
        //_ast.Print();
    }
}
