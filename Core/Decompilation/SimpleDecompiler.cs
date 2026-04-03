using System.Collections.Generic;
using System.Linq;
using Revbrrr.Core.Decompilation.Model;
using Revbrrr.Core.Decompilation.Simulator;
using Revbrrr.Core.Elf;

namespace Revbrrr.Core.Decompilation;

public static class SimpleDecompiler
{
    public static string Decompile(ElfFile elf, IReadOnlyList<Instruction> instructions, string functionName)
    {
        var blocks = ControlFlowGraphBuilder.Build(instructions);
        var addressSet = instructions.Select(i => i.Address).ToHashSet();
        var dataResolver = new DataResolver(elf);
        var writer = new CodeWriter();
        
        var incomingJumps = new Dictionary<ulong, int>();
        foreach (var block in blocks)
        {
            var lastInstr = block.Instructions.LastOrDefault();
            if (lastInstr == null) continue;
            if (!IsJumpMnemonic(lastInstr)) continue;

            if (TryGetJumpTarget(lastInstr, addressSet, out var target))
            {
                incomingJumps[target] = incomingJumps.GetValueOrDefault(target, 0) + 1;
            }
        }

        writer.WriteLine($"void {functionName}()");
        writer.OpenBracket();
        writer.WriteLine($"// {blocks.Count} blocks found");
        
        var context = new BlockContext();
        var simulator = new InstructionSimulator(context, dataResolver, writer);

        foreach (var block in blocks)
        {
            if (block.Instructions.Count == 0) continue;

            var jumpCount = incomingJumps.GetValueOrDefault(block.StartAddress, 0);
            
            if (jumpCount > 0)
            {
                writer.WriteLine($"LABEL_{block.StartAddress:X}:");
                writer.Indent();
            }

            foreach (var instr in block.Instructions)
                simulator.Simulate(instr);
            
            writer.WriteLine(""); // empty line for readability
            
            if (jumpCount > 0) writer.Unindent();
        }
        
        writer.CloseBracket();
        
        return writer.Text;
    }

    private static bool IsJumpMnemonic(Instruction instr)
    {
        var mnemonic = instr.Mnemonic;
        if (mnemonic == "jmp") return true;
        if (mnemonic.StartsWith("j")) return true;

        if (instr.Operands.Count > 0 && instr.Operands[0] is LabelOperand)
        {
            if (mnemonic.StartsWith("b")) return true;
            if (mnemonic.StartsWith("cb")) return true;
        }

        return false;
    }

    private static bool TryGetJumpTarget(Instruction instr, HashSet<ulong> knownTargets, out ulong target)
    {
        target = 0;
        if (instr.Operands.Count == 0) return false;

        switch (instr.Operands[0])
        {
            case ImmediateOperand imm:
                var abs = (ulong)imm.Value;
                if (knownTargets.Contains(abs))
                {
                    target = abs;
                    return true;
                }

                var rel = (long)instr.Address + instr.Length + imm.Value;
                if (rel >= 0 && knownTargets.Contains((ulong)rel))
                {
                    target = (ulong)rel;
                    return true;
                }

                return false;
            case LabelOperand label:
                target = label.Address;
                return true;
            case MemoryOperand mem:
                target = (ulong)mem.Displacement;
                return mem.Displacement != 0 && knownTargets.Contains(target);
            default:
                return false;
        }
    }
}
