using System;
using System.Collections.Generic;
using System.Linq;
using Revbro.Core.Decompilation.Model;

namespace Revbro.Core.Decompilation;

public static class ControlFlowGraphBuilder
{
    private static readonly HashSet<string> JumpMnemonics =
    [
        "jmp", "je", "jz", "jne", "jnz", "jg", "jge", "jl", "jle", "ja", "jae", "jb", "jbe",
        "jo", "jno", "js", "jns", "jp", "jnp", "jc", "jnc", "jcxz", "jecxz", "jrcxz"
    ];

    public static List<BasicBlock> Build(IReadOnlyList<Instruction> instructions)
    {
        throw new NotImplementedException();
        /*
        if (instructions.Count == 0) return [];

        var addressSet = instructions.Select(i => i.Address).ToHashSet();
        var leaders = new SortedSet<ulong> { instructions[0].Address };

        // find the leaders (first address of each jmp)
        for (var i = 0; i < instructions.Count; i++)
        {
            var instr = instructions[i];
            if (!IsJumpMnemonic(instr)) continue;

            if (TryGetJumpTarget(instr, addressSet, out var target))
                leaders.Add(target);

            if (i + 1 < instructions.Count)
            {
                leaders.Add(instructions[i + 1].Address);
            }
        }

        var blocks = new List<BasicBlock>();
        BasicBlock? currentBlock = null;

        // add instructions for each block
        foreach (var instr in instructions)
        {
            if (leaders.Contains(instr.Address))
            {
                currentBlock = new BasicBlock { StartAddress = instr.Address };
                blocks.Add(currentBlock);
            }

            currentBlock?.Instructions.Add(instr);
        }

        ConnectBlocks(blocks);

        return blocks;
        */
    }

    private static void ConnectBlocks(List<BasicBlock> blocks)
    {
        /*
        var blockMap = blocks.ToDictionary(b => b.StartAddress);

        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var lastInstr = block.Instructions.LastOrDefault();
            if (lastInstr == null) continue;

            if (IsJumpMnemonic(lastInstr))
            {
                if (TryGetJumpTarget(lastInstr, blockMap.Keys, out var target) &&
                    blockMap.TryGetValue(target, out var targetBlock))
                {
                    block.Successors.Add(targetBlock);
                }

                if (lastInstr.Mnemonic != "jmp" && i + 1 < blocks.Count)
                {
                    block.Successors.Add(blocks[i + 1]);
                }
            }
            else if (lastInstr.Mnemonic != "ret" && i + 1 < blocks.Count)
            {
                block.Successors.Add(blocks[i + 1]);
            }
        }
        */
    }

    private static bool TryGetJumpTarget(Instruction instr, IEnumerable<ulong> knownTargets, out ulong target)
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
                if (rel >= 0)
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
                return mem.Displacement != 0;
            default:
                return false;
        }
    }

    private static bool IsJumpMnemonic(Instruction instr)
    {
        var mnemonic = instr.Mnemonic;
        if (JumpMnemonics.Contains(mnemonic)) return true;
        if (mnemonic.StartsWith("j")) return true;

        if (instr.Operands.Count > 0 && instr.Operands[0] is LabelOperand)
        {
            if (mnemonic.StartsWith("b")) return true;
            if (mnemonic.StartsWith("cb")) return true;
        }

        return false;
    }
}
