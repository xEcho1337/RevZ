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
        var predecessors = new Dictionary<ulong, List<ulong>>();
        
        // this piece of code iterates over all blocks, and adds for each other block
        // where jumps to that block happen, if there are any. If block A jumps to B,
        // then block B will have the jump address of A in the predecessors list
        foreach (var block in blocks)
        {
            var lastInstr = block.Instructions.LastOrDefault();
            if (lastInstr == null) continue;
            if (!IsJumpMnemonic(lastInstr)) continue;

            if (!TryGetJumpTarget(lastInstr, addressSet, out var target)) continue;
            
            incomingJumps[target] = incomingJumps.GetValueOrDefault(target, 0) + 1;
            
            if (!predecessors.TryGetValue(target, out var list))
            {
                list = [];
                predecessors[target] = list;
            }

            list.Add(block.StartAddress);
        }

        var inlinableTargets = incomingJumps.Where(kv => kv.Value == 1).Select(kv => kv.Key).ToHashSet();

        writer.WriteLine($"undefined {functionName}()");
        writer.OpenBracket();
        
        var context = new BlockContext();
        var simulator = new InstructionSimulator(context, dataResolver, writer);
        var blockMap = blocks.ToDictionary(b => b.StartAddress);
        var emittedBlocks = new HashSet<ulong>();

        foreach (var block in blocks)
        {
            if (block.Instructions.Count == 0) continue;
            if (emittedBlocks.Contains(block.StartAddress)) continue;

            var jumpCount = incomingJumps.GetValueOrDefault(block.StartAddress, 0);

            if (jumpCount > 0)
            {
                writer.WriteLine($"LABEL_{block.StartAddress:X}:");
                writer.Indent();
            }

            Instruction? lastInstr = null;
            for (var j = 0; j < block.Instructions.Count; j++)
            {
                var instr = block.Instructions[j];

                if (IsJumpMnemonic(instr) && TryGetJumpTarget(instr, addressSet, out var target) 
                                          && instr.Mnemonic == "jmp" && j == block.Instructions.Count - 1 
                                          && inlinableTargets.Contains(target) && !emittedBlocks.Contains(target))
                {
                    // Only inline simple unconditional jumps at end-of-block where target is single-predecessor
                    if (blockMap.TryGetValue(target, out var targetBlock) && targetBlock.Instructions.All(ti => !IsJumpMnemonic(ti)))
                    {
                        emittedBlocks.Add(target);
                        // simulate target block instructions inline
                        Instruction? innerLast = null;
                        foreach (var tInstr in targetBlock.Instructions)
                        {
                            simulator.Simulate(tInstr, innerLast);
                            innerLast = tInstr;
                        }
                        lastInstr = innerLast ?? lastInstr;

                        continue; // skip emitting the jmp itself
                    }
                }

                simulator.Simulate(instr, lastInstr);
                lastInstr = instr;
            }
            
            writer.WriteLine(""); // empty line for readability
            
            if (jumpCount > 0) writer.Unindent();
        }
        
        writer.CloseBracket();
        
        return writer.Text;
    }

    private static string GetConditionOperator(string mnemonic)
    {
        return mnemonic switch
        {
            "je" or "jz"   => "==",
            "jne" or "jnz" => "!=",
            "jg"           => ">",
            "jl"           => "<",
            "jge"          => ">=",
            "jle"          => "<=",
            _              => "?"
        };
    }

    public static bool IsJumpMnemonic(Instruction instr)
    {
        return instr.Mnemonic.StartsWith('j');
    }

    public static bool TryGetJumpTarget(Instruction instr, HashSet<ulong> knownTargets, out ulong target)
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
