using System;
using System.Collections.Generic;
using System.Linq;
using RevZ.Core.IR;

namespace RevZ.Core.Analysis;

/// <summary>Builds a static frame from IR register definitions and observed accesses without inventing object sizes.</summary>
public sealed partial class StackAnalyzer
{
    private sealed class Slot(long offset, long size, StackRegionKind kind, string name)
    {
        public long Offset { get; } = offset;
        public long Size { get; set; } = size;
        public StackRegionKind Kind { get; set; } = kind;
        public string Name { get; set; } = name;
        public ulong? MaximumWriteBytes { get; set; }
    }

    public StackFrameLayout AnalyzeFrame(Function function, bool hasReturnAddress = true)
    {
        var pointerSize = function.PointerSize;
        var slots = new Dictionary<long, Slot>();
        var notes = new List<string>();
        var values = new StackValueResolver(function, resolveString);
        var reachable = StackAnalyzer.Reachable(function, default);
        var blocks = reachable.Select(block => block.EntryAddress).ToHashSet();
        var writes = function.RegisterWrites.Where(write => blocks.Contains(write.BlockAddress)).ToArray();
        var spWrites = writes.Where(write => write.Register.Name == "rsp")
            .Select(write => values.StackOffset(write.Value)).ToArray();
        long? sp = spWrites.Any(offset => offset is null) ? null : spWrites.OfType<long>().Append(0).Min();
        var frameOffsets = writes.Where(write => write.Register.Name == "rbp")
            .Select(write => values.StackOffset(write.Value)).OfType<long>().Distinct().ToArray();
        long? bp = frameOffsets.Length == 1 ? frameOffsets[0] : null;

        if (sp is null)
            notes.Add("RSP alignment or a dynamic stack adjustment prevents recovering a fixed frame depth.");

        if (frameOffsets.Length > 1)
            notes.Add("The frame pointer has multiple positions; offsets are shown relative to entry RSP.");

        Slot Add(long offset, long size, StackRegionKind kind, string name)
        {
            if (!slots.TryGetValue(offset, out var slot))
            {
                slot = new Slot(offset, size, kind, name);
                slots.Add(offset, slot);
            }
            else
            {
                slot.Size = Math.Max(slot.Size, size);

                if (kind <= slot.Kind)
                    return slot;

                slot.Kind = kind;
                slot.Name = name;
            }

            return slot;
        }

        if (hasReturnAddress)
            Add(0, pointerSize, StackRegionKind.ReturnAddress, "Return address");

        var seenValues = new HashSet<Value>(ReferenceEqualityComparer.Instance);

        void Access(Value address, long size, bool canary = false)
        {
            if (values.StackOffset(address) is not { } offset || Shift(offset, size) is null)
                return;

            var kind = canary ? StackRegionKind.Canary : offset >= (hasReturnAddress ? pointerSize : 0)
                ? StackRegionKind.Argument : StackRegionKind.Local;
            Add(offset, size, kind, canary ? "Stack canary" : kind == StackRegionKind.Argument ? hasReturnAddress ? "Stack argument / caller data" : "Initial stack data" : "Stack slot");
        }

        void VisitValue(Value value)
        {
            if (!seenValues.Add(value))
                return;

            if (value is InlineLoadValue load)
            {
                Access(load.Address, load.Type.Size);
                VisitValue(load.Address);
            }
        }

        void VisitInstruction(Instruction instruction)
        {
            switch (instruction)
            {
                case Load load:
                    Access(load.Address, load.Result.Type.Size);
                    break;
                case Store store:
                {
                    Access(store.Address, store.Data.Type.Size, values.IsCanary(store.Data));

                    if (values.EntryRegister(store.Data) is { } saved
                        && saved.Register.Name is "rbp" or "rbx" or "r12" or "r13" or "r14" or "r15"
                        && values.StackOffset(store.Address) is { } offset)
                        Add(offset, store.Data.Type.Size, StackRegionKind.SavedRegister, $"Saved {saved.Register.Name.ToUpperInvariant()}");
                    break;
                }
                case Call call:
                {
                    foreach (var input in StackInputModels.GetInputs(call, values))
                    {
                        if (values.StackOffset(input.Buffer) is not { } offset)
                            continue;

                        var slot = Add(offset, 0, StackRegionKind.Buffer, "Buffer");

                        if (input.MaximumBytes is { } limit)
                            slot.MaximumWriteBytes = Math.Max(slot.MaximumWriteBytes ?? 0, limit);
                    }

                    foreach (var argument in call.Arguments)
                    {
                        if (values.StackOffset(argument) is { } offset)
                            Add(offset, 0, StackRegionKind.Local, "Address-taken slot");

                        VisitValue(argument);
                    }

                    break;
                }
            }

            foreach (var value in instruction.Operands)
                VisitValue(value);
        }

        foreach (var block in reachable)
            foreach (var item in block.Instructions.Append(block.Terminator)
                .SelectMany(pair => Events(pair.Item1, pair.Item2)))
                VisitInstruction(item.Instruction);

        var savedBytes = slots.Values.Where(slot => slot.Kind == StackRegionKind.SavedRegister && slot.Offset < 0)
            .Sum(slot => slot.Size);
        long? allocated = sp is { } fixedOffset ? Math.Max(0, -fixedOffset - savedBytes) : null;

        var ordered = slots.Values.OrderBy(slot => slot.Offset).ToArray();
        var bottom = Math.Min(sp ?? 0, ordered.FirstOrDefault()?.Offset ?? 0);
        var regions = new List<StackFrameRegion>();
        var cursor = bottom;

        for (var index = 0; index < ordered.Length; index++)
        {
            var slot = ordered[index];

            if (slot.Offset > cursor)
                regions.Add(new StackFrameRegion(cursor, slot.Offset - cursor, StackRegionKind.Unclassified,
                    "Unclassified / alignment", false, 0));

            var next = index + 1 < ordered.Length ? ordered[index + 1].Offset : Math.Max(0, Shift(slot.Offset, slot.Size) ?? 0);
            var estimated = slot.Kind == StackRegionKind.Buffer || slot.Size == 0;
            var size = estimated ? Math.Max(0, next - slot.Offset) : Math.Min(slot.Size, next - slot.Offset);

            // Address-only references with no upper boundary remain a marker of unknown extent.
            regions.Add(new StackFrameRegion(slot.Offset, size, slot.Kind, slot.Name, estimated,
                slot.Size, slot.MaximumWriteBytes));
            cursor = Shift(slot.Offset, size) ?? slot.Offset;
        }

        if (cursor < 0)
            regions.Add(new StackFrameRegion(cursor, -cursor, StackRegionKind.Unclassified, "Unclassified / alignment", false, 0));

        if (regions.Any(region => region.Estimated))
            notes.Add("Estimated extents stop at the next observed slot; they are not proven variable or buffer sizes.");

        if (sp is { } stackOffset && bottom < stackOffset)
            notes.Add("Some accesses are below the lowest recovered RSP (red zone or an unresolved stack adjustment).");

        if (!hasReturnAddress)
            notes.Add("The ELF entry point has no caller-provided return address.");

        return new StackFrameLayout(function.Name, function.StartAddress, pointerSize, allocated, sp, bp,
            hasReturnAddress, regions.OrderByDescending(region => region.Offset).ToArray(), notes);
    }

    private static long? Shift(long? offset, long amount)
    {
        try
        {
            return offset is { } value ? checked(value + amount) : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}
