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
    private bool _already_ran;
#endif

    public void Run()
    {
#if DEBUG
        Debug.Assert(!_already_ran, "cannot run Decompiler twice");
        _already_ran = true;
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

                    var pointerSize = (byte)(File.Architecture == ElfArch.x64 ? 8 : 4);
                    foreach (var func in File.Functions.OrderBy(f => f.Address))
                    {
                        var section = File.Sections[func.SectionIndex];
                        var offset = (int)(func.Address - section.Header.Address);
                        var instructions = disassembler.Disassemble(
                            section.Data
                                .Skip(offset)
                                .Take((int)func.Size)
                                .ToArray(),
                            (long)func.Address
                        );

                        Asm[func] = instructions.Select(x86.AsmInstruction.Translate).ToArray();

                        mod.Add(new x86.IRBuilder(pointerSize).Build(func.Name, instructions));
                    }
                    break;
                }
            default:
                throw new NotImplementedException($"ELF: arch {File.Architecture} not supported");
        }

        ResolveCallTargets();

        mod.FinishIR();
        PhiElimination.Run(mod);
        _ast = new ASTBuilder(mod).Build();
    }

    private void ResolveCallTargets()
    {
        var names = new Dictionary<ulong, string>();

        foreach (var function in File.Functions)
            names.TryAdd(function.Address, function.Name);

        foreach (var (address, name) in File.Relocations)
            names.TryAdd(address, name);

        foreach (var instruction in Asm.Values.SelectMany(instructions => instructions))
        {
            if (instruction.Mnemonic != "call")
                continue;

            foreach (var operand in instruction.Operands)
            {
                if (operand is not ImmediateOperand { ReferenceName: null } target)
                    continue;

                if (target.Value >= 0 && names.TryGetValue((ulong)target.Value, out var name))
                    target.ReferenceName = name;
            }
        }
    }
}
