using System;
using System.Collections.Generic;
using System.Linq;

namespace Revbro.Core;

/// <summary>
/// A branch inside a single function, expressed as row indices of the disassembly list.
/// </summary>
public record JumpArrow(int SourceIndex, int TargetIndex, int Lane, bool Unconditional, bool Backward);

/// <summary>
/// Rows belonging to one function (or data section) together with the arrows connecting them.
/// </summary>
public sealed class JumpRegion
{
    public required int StartIndex { get; init; }
    public required int EndIndex { get; init; }
    public required List<JumpArrow> Arrows { get; init; }
}

/// <summary>
/// Extracts intra-function jumps from the flat disassembly list and assigns each of them a
/// gutter lane, so nested arrows do not overlap.
/// </summary>
public static class JumpArrowBuilder
{
    public const int MaxLanes = 12;

    public static List<JumpRegion> Build(IReadOnlyList<DisassemblyEntry> entries)
    {
        var regions = new List<JumpRegion>();
        if (entries.Count == 0) return regions;

        // Function headers are the only real boundaries: jumps never cross them. Section
        // comments are boundaries too because they live outside any function.
        var regionStart = 0;
        for (var i = 1; i < entries.Count; i++)
        {
            if (entries[i] is not (FunctionEntry or CommentEntry))
                continue;

            AddRegion(entries, regionStart, i - 1, regions);
            regionStart = i;
        }

        AddRegion(entries, regionStart, entries.Count - 1, regions);
        return regions;
    }

    private static void AddRegion(
        IReadOnlyList<DisassemblyEntry> entries,
        int start,
        int end,
        List<JumpRegion> regions)
    {
        if (end < start) return;

        var indexByAddress = new Dictionary<ulong, int>();
        for (var i = start; i <= end; i++)
        {
            if (entries[i] is InstructionEntry instruction)
                indexByAddress[instruction.Address] = i;
        }

        if (indexByAddress.Count < 2) return;

        var arrows = new List<JumpArrow>();
        for (var i = start; i <= end; i++)
        {
            if (entries[i] is not InstructionEntry entry) continue;
            if (!TryGetTargetIndex(entry, i, entries, end, indexByAddress, out var targetIndex)) continue;

            // A jump to the next row is just the conditional fall-through, a jump onto its own
            // row would be a zero-length arrow: both are skipped.
            if (targetIndex == i || targetIndex == i + 1) continue;

            var mnemonic = entry.Instruction.Mnemonic;
            arrows.Add(new JumpArrow(
                SourceIndex: i,
                TargetIndex: targetIndex,
                Lane: 0,
                Unconditional: mnemonic == "jmp",
                Backward: targetIndex < i
            ));
        }

        if (arrows.Count == 0) return;

        regions.Add(new JumpRegion
        {
            StartIndex = start,
            EndIndex = end,
            Arrows = AssignLanes(arrows)
        });
    }

    private static bool TryGetTargetIndex(
        InstructionEntry entry,
        int index,
        IReadOnlyList<DisassemblyEntry> entries,
        int regionEnd,
        Dictionary<ulong, int> indexByAddress,
        out int targetIndex)
    {
        targetIndex = -1;

        var instruction = entry.Instruction;
        if (!IsJumpMnemonic(instruction.Mnemonic) || instruction.Operands.Length == 0)
            return false;

        switch (instruction.Operands[0])
        {
            case ImmediateOperand immediate:
                // Capstone normally resolves direct branches to an absolute address, but some
                // encodings stay relative: accept whichever candidate lands inside the function.
                if (immediate.Value >= 0 &&
                    indexByAddress.TryGetValue((ulong)immediate.Value, out targetIndex))
                {
                    return true;
                }

                if (index + 1 <= regionEnd && entries[index + 1] is InstructionEntry next)
                {
                    var relative = (long)next.Address + immediate.Value;
                    if (relative >= 0 && indexByAddress.TryGetValue((ulong)relative, out targetIndex))
                        return true;
                }

                return false;

            case LabelOperand label when !label.IsMemory:
                return indexByAddress.TryGetValue(label.Address, out targetIndex);

            // Indirect branches (registers, memory) have no statically known target.
            default:
                return false;
        }
    }

    private static bool IsJumpMnemonic(string mnemonic)
    {
        // On x86 every "j*" mnemonic is a branch; the loop instructions are branches as well.
        return mnemonic.StartsWith('j') || mnemonic.StartsWith("loop", StringComparison.Ordinal);
    }

    private static List<JumpArrow> AssignLanes(List<JumpArrow> arrows)
    {
        // Shortest arrows hug the code (innermost lane), longer ones are pushed outwards.
        var ordered = arrows
            .OrderBy(arrow => Math.Abs(arrow.TargetIndex - arrow.SourceIndex))
            .ThenBy(arrow => arrow.SourceIndex)
            .ToList();

        var laneEnds = new int[MaxLanes];
        Array.Fill(laneEnds, int.MinValue);

        var result = new List<JumpArrow>(arrows.Count);
        foreach (var arrow in ordered)
        {
            var start = Math.Min(arrow.SourceIndex, arrow.TargetIndex);
            var end = Math.Max(arrow.SourceIndex, arrow.TargetIndex);

            var lane = -1;
            for (var candidate = 0; candidate < MaxLanes; candidate++)
            {
                if (laneEnds[candidate] >= start) continue;

                lane = candidate;
                break;
            }

            if (lane < 0)
            {
                // Not enough lanes: overlap the one that becomes available first.
                lane = 0;
                for (var candidate = 1; candidate < MaxLanes; candidate++)
                {
                    if (laneEnds[candidate] < laneEnds[lane])
                        lane = candidate;
                }
            }

            laneEnds[lane] = end;
            result.Add(arrow with { Lane = lane });
        }

        return result;
    }
}
