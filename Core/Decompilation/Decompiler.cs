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

    public void Disassemble()
    {
        DoDisassemble(fullDiscovery: true);
    }

    public void Run()
    {
#if DEBUG
        Debug.Assert(!_already_ran, "cannot run Decompiler twice");
        _already_ran = true;
#endif

        DoDisassemble(fullDiscovery: true);

        Module mod;
        switch (File.Architecture)
        {
            case ElfArch.x86:
            case ElfArch.x64:
            {
                mod = new(x86.CallingConventions.Conventions);

                const X86DisassembleMode mode = X86DisassembleMode.LittleEndian;
                using var disassembler = CapstoneDisassembler.CreateX86Disassembler(mode);
                disassembler.EnableInstructionDetails = true;
                disassembler.DisassembleSyntax = DisassembleSyntax.Intel;

                var pointerSize = (byte)(File.Architecture == ElfArch.x64 ? 8 : 4);
                foreach (var func in File.GetFunctions())
                {
                    if (Asm.TryGetValue(func, out var asmInstructions) && asmInstructions.Length > 0)
                    {
                        var capstoneInstructions = new List<X86Instruction>();
                        using var innerDis = CapstoneDisassembler.CreateX86Disassembler(mode);
                        innerDis.EnableInstructionDetails = true;
                        innerDis.DisassembleSyntax = DisassembleSyntax.Intel;

                        var section = File.Sections[func.SectionIndex];
                        var offset = (int)(func.Address - section.Header.Address);
                        var raw = section.Data.Skip(offset).ToArray();
                        var decoded = innerDis.Disassemble(raw, (long)func.Address);

                        mod.Add(new x86.IRBuilder(pointerSize).Build(func.Name, decoded));
                    }
                }
                break;
            }
            default:
                throw new NotImplementedException($"ELF: arch {File.Architecture} not supported");
        }

        mod.FinishIR();
        PhiElimination.Run(mod);
        _ast = new ASTBuilder(mod).Build();
    }

    private void DoDisassemble(bool fullDiscovery)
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

                // Phase 1: fully disassemble all executable sections
                for (var si = 0; si < File.Sections.Count; si++)
                {
                    var section = File.Sections[si];
                    if ((section.Header.Flags & 0x4) == 0) continue;
                    if (section.Header.Size == 0) continue;

                    var all = disassembler.Disassemble(
                        section.Data, (long)section.Header.Address)
                        .Select(x86.AsmInstruction.Translate)
                        .ToList();

                    File.Instructions.AddRange(all);
                }

                File.Instructions.Sort((a, b) => a.Address.CompareTo(b.Address));

                // Phase 2: assign instruction ranges to symbol functions
                var knownFunctions = File.GetFunctions()
                    .GroupBy(f => f.SectionIndex)
                    .ToDictionary(g => g.Key, g => g.OrderBy(f => f.Address).ToList());

                foreach (var (sectionIdx, functions) in knownFunctions)
                {
                    if (sectionIdx >= File.Sections.Count) continue;
                    var section = File.Sections[sectionIdx];
                    var sectionEnd = section.Header.Address + (ulong)section.Data.Length;

                    for (var fi = 0; fi < functions.Count; fi++)
                    {
                        var func = functions[fi];
                        var endAddress = fi + 1 < functions.Count
                            ? functions[fi + 1].Address
                            : sectionEnd;

                        Asm[func] = File.Instructions
                            .Where(i => i.Address >= func.Address && i.Address < endAddress)
                            .ToArray();
                    }
                }

                // Phase 3: discover functions from call targets and endbr64
                if (fullDiscovery)
                    DiscoverFunctions();
                break;
            }
            default:
                throw new NotImplementedException($"ELF: arch {File.Architecture} not supported");
        }
    }

    private void DiscoverFunctions()
    {
        var discovered = new Dictionary<ulong, ElfFunction>();
        var knownAddrs = new HashSet<ulong>(Asm.Keys.Select(f => f.Address));

        // scan for call targets and endbr64
        foreach (var inst in File.Instructions)
        {
            switch (inst.Mnemonic)
            {
                case "call" when inst.Operands.Length > 0:
                {
                    var targetAddr = GetOperandAddress(inst.Operands[0]);
                    if (targetAddr != 0 && !knownAddrs.Contains(targetAddr) && !discovered.ContainsKey(targetAddr))
                    {
                        var secIdx = FindSectionIndex(targetAddr);
                        discovered[targetAddr] = new ElfFunction($"FUNC_{targetAddr:X}", targetAddr, secIdx);
                    }
                    break;
                }
                case "endbr64" when !knownAddrs.Contains(inst.Address) && !discovered.ContainsKey(inst.Address):
                {
                    var secIdx = FindSectionIndex(inst.Address);
                    discovered[inst.Address] = new ElfFunction($"FUNC_{inst.Address:X}", inst.Address, secIdx);
                    break;
                }
            }
        }

        knownAddrs.UnionWith(discovered.Keys);

        // PLT rename via relocations
        foreach (var inst in File.Instructions)
        {
            if (inst is not { Mnemonic: "jmp", Operands.Length: > 0 }) continue;
            var targetJump = GetOperandAddress(inst.Operands[0]);
            if (!File.Relocations.TryGetValue(targetJump, out var realName)) continue;

            var parentFunc = discovered.Values
                .OrderByDescending(f => f.Address)
                .FirstOrDefault(f => f.Address <= inst.Address);

            if (parentFunc != null && parentFunc.Name.StartsWith("FUNC_"))
                discovered[parentFunc.Address] = parentFunc with { Name = realName };
        }

        // ensure entry point is always present
        if (File.EntryPoint != 0)
        {
            var epAddr = File.EntryPoint;
            if (!knownAddrs.Contains(epAddr) && !discovered.ContainsKey(epAddr))
            {
                var secIdx = FindSectionIndex(epAddr);
                discovered[epAddr] = new ElfFunction("entry", epAddr, secIdx);
            }
        }

        // register discovered functions in file + Asm
        foreach (var (addr, func) in discovered.OrderBy(kv => kv.Key))
        {
            if (Asm.Keys.Any(f => f.Address == addr))
                continue; // already known via symbol

            File.DiscoveredFunctions.TryAdd(addr, func);

            // find end address for this function
            var nextAddr = ulong.MaxValue;
            foreach (var f in File.GetFunctions().Where(f => f.Address > addr))
                nextAddr = Math.Min(nextAddr, f.Address);
            foreach (var d in discovered.Values.Where(f => f.Address > addr))
                nextAddr = Math.Min(nextAddr, d.Address);

            var section = File.Sections[func.SectionIndex];
            var endAddress = nextAddr != ulong.MaxValue
                ? nextAddr
                : section.Header.Address + (ulong)section.Data.Length;

            Asm[func] = File.Instructions
                .Where(i => i.Address >= addr && i.Address < endAddress)
                .ToArray();
        }
    }

    private static ulong GetOperandAddress(IAsmOperand operand)
    {
        return operand switch
        {
            ImmediateOperand imm => imm.Value > 0 ? (ulong)imm.Value : 0,
            LabelOperand lbl => lbl.Address,
            MemoryOperand mem => mem.Displacement > 0 ? (ulong)mem.Displacement : 0,
            _ => 0
        };
    }

    private int FindSectionIndex(ulong address)
    {
        for (var i = 0; i < File.Sections.Count; i++)
        {
            var section = File.Sections[i];
            if (address >= section.Header.Address && address < section.Header.Address + section.Header.Size)
                return i;
        }
        return 0;
    }
}
