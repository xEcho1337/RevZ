using System.Collections.Generic;
using System.Linq;

namespace Disassembler.Core.Decompilation;

public static class CfgBuilder
{
    public static List<BasicBlock> Build(IReadOnlyList<Instruction> instructions)
    {
        if (instructions.Count == 0) return [];

        var ordered = instructions.OrderBy(i => i.Address).ToList();
        var blockStarts = new HashSet<ulong> { ordered[0].Address };

        for (var i = 0; i < ordered.Count; i++)
        {
            var inst = ordered[i];
            if (IsBranch(inst.Mnemonic))
            {
                if (TryGetTargetAddress(inst, out var target))
                    blockStarts.Add(target);

                if (IsConditionalBranch(inst.Mnemonic))
                {
                    if (i + 1 < ordered.Count)
                        blockStarts.Add(ordered[i + 1].Address);
                }
            }
            else if (IsReturn(inst.Mnemonic))
            {
                if (i + 1 < ordered.Count)
                    blockStarts.Add(ordered[i + 1].Address);
            }
        }

        var blocks = new List<BasicBlock>();
        BasicBlock? current = null;
        foreach (var inst in ordered)
        {
            if (blockStarts.Contains(inst.Address))
            {
                if (current != null)
                    blocks.Add(current);
                current = new BasicBlock(inst.Address);
            }

            current ??= new BasicBlock(inst.Address);
            current.Instructions.Add(inst);
        }
        if (current != null)
            blocks.Add(current);

        var blockByAddress = blocks.ToDictionary(b => b.Address, b => b);
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var last = block.Instructions.LastOrDefault();
            if (last == null) continue;

            if (IsConditionalBranch(last.Mnemonic))
            {
                if (TryGetTargetAddress(last, out var target) && blockByAddress.TryGetValue(target, out var t))
                    block.Successors.Add(t);

                if (i + 1 < blocks.Count)
                    block.Successors.Add(blocks[i + 1]);
            }
            else if (IsUnconditionalJump(last.Mnemonic))
            {
                if (TryGetTargetAddress(last, out var target) && blockByAddress.TryGetValue(target, out var t))
                    block.Successors.Add(t);
            }
            else if (!IsReturn(last.Mnemonic))
            {
                if (i + 1 < blocks.Count)
                    block.Successors.Add(blocks[i + 1]);
            }
        }

        return blocks;
    }

    public static bool TryGetTargetAddress(Instruction inst, out ulong address)
    {
        if (inst.Operands.Count == 0)
        {
            address = 0;
            return false;
        }

        var op = inst.Operands[0];
        switch (op)
        {
            case LabelOperand l:
                address = l.Address;
                return true;
            case ImmediateOperand i when i.Value > 0:
                address = (ulong)i.Value;
                return true;
            default:
                address = 0;
                return false;
        }
    }

    public static bool IsBranch(string mnemonic)
    {
        return IsUnconditionalJump(mnemonic) || IsConditionalBranch(mnemonic);
    }

    public static bool IsUnconditionalJump(string mnemonic)
    {
        return mnemonic == "jmp";
    }

    public static bool IsConditionalBranch(string mnemonic)
    {
        return mnemonic.StartsWith('j') && mnemonic != "jmp";
    }

    public static bool IsReturn(string mnemonic)
    {
        return mnemonic is "ret" or "retq";
    }
}
