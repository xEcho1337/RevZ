using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

namespace RevZ.Core.IR.IRBuilder.Steps;

public static class StringSimplifier
{
    private sealed record StoreEntry(
        BasicBlock Block,
        int Index,
        Store Instruction,
        Value Base,
        long Offset,
        byte[] Bytes);

    private sealed record Address(Value Base, long Offset);

    private sealed record Replacement(Call Call, int ArgumentIndex, StringLiteralValue Value);

    private sealed record Candidate(string Text, IReadOnlyList<StoreEntry> Entries);

    private sealed class ReferenceComparer<T> : IEqualityComparer<T>
        where T : class
    {
        public static ReferenceComparer<T> Instance { get; } = new();

        public bool Equals(T? x, T? y) => ReferenceEquals(x, y);

        public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
    }

    public static IReadOnlySet<Function> GetReadOnlyTargets(IEnumerable<Function> functions)
        => functions.Where(IsReadOnlyStringTarget).ToHashSet();

    public static void Run(Function function, IReadOnlySet<Function>? readOnlyTargets = null)
    {
        var definitions = BuildDefinitions(function);
        var stores = CollectStores(function, definitions);
        if (stores.Count == 0)
            return;

        var replacements = new List<Replacement>();
        var removedStores = new HashSet<Store>(ReferenceComparer<Store>.Instance);

        for (var blockIndex = 0; blockIndex < function.Blocks.Count; blockIndex++)
        {
            var block = function.Blocks[blockIndex];
            for (var instructionIndex = 0; instructionIndex < block.Instructions.Count; instructionIndex++)
            {
                if (block.Instructions[instructionIndex].Item1 is not Call call)
                    continue;

                if (!IsReadOnlyStringCall(call, readOnlyTargets))
                    continue;

                for (var argumentIndex = 0; argumentIndex < call.Arguments.Length; argumentIndex++)
                {
                    var argument = call.Arguments[argumentIndex];
                    if (argument.Type is not PointerType
                        || !TryResolveAddress(argument, definitions, out var callAddress))
                        continue;

                    var candidate = FindCandidate(
                        function,
                        definitions,
                        stores,
                        blockIndex,
                        instructionIndex,
                        call,
                        callAddress,
                        readOnlyTargets);
                    if (candidate is null)
                        continue;

                    var literal = new StringLiteralValue(candidate.Text, argument.Type.Size);
                    replacements.Add(new Replacement(call, argumentIndex, literal));
                    foreach (var entry in candidate.Entries)
                        removedStores.Add(entry.Instruction);
                }
            }
        }

        if (replacements.Count == 0)
            return;

        foreach (var group in replacements.GroupBy(
                     replacement => replacement.Call,
                     ReferenceComparer<Call>.Instance))
        {
            var arguments = group.Key.Arguments.ToArray();
            foreach (var replacement in group)
                arguments[replacement.ArgumentIndex] = replacement.Value;
            group.Key.SetArguments(arguments);
        }

        foreach (var block in function.Blocks)
            block.Instructions.RemoveAll(pair => pair.Item1 is Store store && removedStores.Contains(store));

        RebuildUses(function);
        DeadCodeElimination.Run(function);
    }

    private static Dictionary<NamedValue, InstructionValue> BuildDefinitions(Function function)
        => function.Blocks
            .SelectMany(block => block.Instructions.Select(pair => pair.Item1))
            .OfType<InstructionValue>()
            .ToDictionary(instruction => instruction.Result, ReferenceComparer<NamedValue>.Instance);

    private static List<StoreEntry> CollectStores(
        Function function,
        IReadOnlyDictionary<NamedValue, InstructionValue> definitions)
    {
        var result = new List<StoreEntry>();
        foreach (var block in function.Blocks)
        {
            for (var index = 0; index < block.Instructions.Count; index++)
            {
                if (block.Instructions[index].Item1 is not Store store
                    || store.Data is not Const data
                    || !TryGetBytes(data, out var bytes)
                    || !TryResolveAddress(store.Address, definitions, out var address))
                    continue;

                result.Add(new StoreEntry(block, index, store, address.Base, address.Offset, bytes));
            }
        }

        return result;
    }

    private static Candidate? FindCandidate(
        Function function,
        IReadOnlyDictionary<NamedValue, InstructionValue> definitions,
        IReadOnlyList<StoreEntry> stores,
        int callBlockIndex,
        int callInstructionIndex,
        Call call,
        Address callAddress,
        IReadOnlySet<Function>? readOnlyTargets)
    {
        var possible = stores
            .Where(entry => ReferenceEquals(entry.Base, callAddress.Base)
                            && entry.Offset == callAddress.Offset)
            .ToArray();

        // A call in a common successor may receive buffers built by several
        // distinct predecessor blocks. Choosing the first candidate would
        // silently discard those paths. Calls local to the materialization
        // block (the usual short error-string case) remain eligible.
        if (possible.Select(entry => entry.Block).Distinct(ReferenceComparer<BasicBlock>.Instance).Count() > 1
            && possible.Any(entry => function.Blocks.IndexOf(entry.Block) < callBlockIndex))
            return null;

        foreach (var first in possible)
        {
            if (!TryReadString(stores, first, callAddress, out var text, out var entries))
                continue;

            if (!entries.All(entry => ReferenceEquals(entry.Block, first.Block)))
                continue;

            var firstIndex = entries.Min(entry => entry.Index);
            var lastIndex = entries.Max(entry => entry.Index);
            if (!IsSafeStoreRange(first.Block, firstIndex, lastIndex, entries))
                continue;

            var storeBlockIndex = function.Blocks.IndexOf(first.Block);
            if (storeBlockIndex > callBlockIndex)
                continue;

            if (storeBlockIndex == callBlockIndex && lastIndex >= callInstructionIndex)
                continue;

            if (!IsSafeBlockRange(
                    function,
                    stores,
                    storeBlockIndex,
                    lastIndex,
                    callBlockIndex,
                    callInstructionIndex,
                    callAddress,
                    entries))
                continue;

            if (!IsSafeBufferUse(function, definitions, stores, call, callAddress, entries, readOnlyTargets))
                continue;

            return new Candidate(text, entries);
        }

        return null;
    }

    private static bool IsSafeBufferUse(
        Function function,
        IReadOnlyDictionary<NamedValue, InstructionValue> definitions,
        IReadOnlyList<StoreEntry> stores,
        Call targetCall,
        Address stringAddress,
        IReadOnlyList<StoreEntry> stringStores,
        IReadOnlySet<Function>? readOnlyTargets)
    {
        var start = stringAddress.Offset;
        var end = stringStores.Max(entry => entry.Offset + entry.Bytes.Length);
        var selectedStores = stringStores
            .Select(entry => entry.Instruction)
            .ToHashSet(ReferenceComparer<Store>.Instance);

        foreach (var block in function.Blocks)
        {
            foreach (var (instruction, _) in block.Instructions)
            {
                if (instruction is Load load
                    && TryResolveAddress(load.Address, definitions, out var loadAddress)
                    && ReferenceEquals(loadAddress.Base, stringAddress.Base)
                    && loadAddress.Offset >= start
                    && loadAddress.Offset < end)
                    return false;

                if (instruction is Store store && !selectedStores.Contains(store))
                {
                    var storeEntry = stores.FirstOrDefault(
                        entry => ReferenceEquals(entry.Instruction, store));
                    if (storeEntry != null
                        && ReferenceEquals(storeEntry.Base, stringAddress.Base)
                        && OverlapsString(storeEntry, stringStores))
                        return false;

                    if (storeEntry == null
                        && TryResolveAddress(store.Address, definitions, out var storeAddress)
                        && ReferenceEquals(storeAddress.Base, stringAddress.Base)
                        && storeAddress.Offset >= start
                        && storeAddress.Offset < end)
                        return false;
                }

                if (instruction is Call call)
                {
                    foreach (var argument in call.Arguments)
                    {
                        if (!TryResolveAddress(argument, definitions, out var argumentAddress)
                            || !ReferenceEquals(argumentAddress.Base, stringAddress.Base)
                            || argumentAddress.Offset < start
                            || argumentAddress.Offset >= end)
                            continue;

                        if (!ReferenceEquals(call, targetCall)
                            || argumentAddress.Offset != start
                            || !IsReadOnlyStringCall(call, readOnlyTargets))
                            return false;
                    }
                }

                if (instruction.Operands.Any(operand =>
                        ContainsInlineLoad(operand, definitions, stringAddress, start, end)))
                    return false;
            }
        }

        return true;
    }

    private static bool ContainsInlineLoad(
        Value value,
        IReadOnlyDictionary<NamedValue, InstructionValue> definitions,
        Address stringAddress,
        long start,
        long end)
    {
        if (value is InlineLoadValue inline
            && TryResolveAddress(inline.Address, definitions, out var address)
            && ReferenceEquals(address.Base, stringAddress.Base)
            && address.Offset >= start
            && address.Offset < end)
            return true;

        return value is InlineCallValue inlineCall
            && inlineCall.Call.Arguments.Any(argument =>
                ContainsInlineLoad(argument, definitions, stringAddress, start, end));
    }

    private static bool IsReadOnlyStringCall(Call call, IReadOnlySet<Function>? readOnlyTargets)
        => call.FunctionTarget is { } target
            && (readOnlyTargets?.Contains(target) ?? IsReadOnlyStringTarget(target));

    private static bool IsReadOnlyStringTarget(Function target)
    {
        var name = target.Name.ToLowerInvariant();
        if (name is "printf" or "puts" or "fputs" or "strlen" or "strcmp" or "strncmp" or "out")
            return true;

        // An internal helper without stores cannot mutate the materialized
        // buffer. Unknown external functions remain untouched.
        var hasMutation = target.Blocks
            .SelectMany(block => block.Instructions)
            .Any(pair => pair.Item1 is Store or Syscall or Call);
        return !target.IsExternal && !hasMutation;
    }

    private static bool TryReadString(
        IReadOnlyList<StoreEntry> stores,
        StoreEntry first,
        Address address,
        out string text,
        out IReadOnlyList<StoreEntry> entries)
    {
        var matching = stores
            .Where(entry => ReferenceEquals(entry.Base, address.Base)
                            && entry.Offset >= address.Offset)
            .OrderBy(entry => entry.Offset)
            .ThenBy(entry => entry.Index)
            .ToArray();

        var usedOffsets = new HashSet<long>();
        var selected = new List<StoreEntry>();
        var builder = new StringBuilder();
        var cursor = address.Offset;
        var terminated = false;

        foreach (var entry in matching)
        {
            if (entry.Offset != cursor)
                break;

            var duplicate = false;
            for (var byteIndex = 0; byteIndex < entry.Bytes.Length; byteIndex++)
            {
                if (!usedOffsets.Add(entry.Offset + byteIndex))
                {
                    duplicate = true;
                    break;
                }
            }

            if (duplicate)
                break;

            selected.Add(entry);
            for (var byteIndex = 0; byteIndex < entry.Bytes.Length; byteIndex++)
            {
                var value = entry.Bytes[byteIndex];
                cursor++;
                if (value == 0)
                {
                    // Wide stores can pad the end of a string with zero bytes.
                    // Preserve stores carrying other data after the terminator.
                    if (entry.Bytes.Skip(byteIndex + 1).Any(trailing => trailing != 0))
                    {
                        text = string.Empty;
                        entries = [];
                        return false;
                    }

                    terminated = true;
                    break;
                }

                if (!IsPrintableStringByte(value))
                {
                    text = string.Empty;
                    entries = [];
                    return false;
                }

                builder.Append((char)value);
            }

            if (terminated)
                break;
        }

        if (!terminated || builder.Length < 2 || !ReferenceEquals(first, selected.FirstOrDefault()))
        {
            text = string.Empty;
            entries = [];
            return false;
        }

        text = builder.ToString();
        entries = selected;
        return true;
    }

    private static bool IsSafeStoreRange(
        BasicBlock block,
        int firstIndex,
        int lastIndex,
        IReadOnlyList<StoreEntry> entries)
    {
        var selected = entries.Select(entry => entry.Instruction)
            .ToHashSet(ReferenceComparer<Store>.Instance);

        for (var index = firstIndex; index <= lastIndex; index++)
        {
            var instruction = block.Instructions[index].Item1;
            if (instruction is Load || instruction.HasSideEffects && instruction is not Store)
                return false;
            if (instruction is Store store && !selected.Contains(store))
                return false;
        }

        return true;
    }

    private static bool IsSafeBlockRange(
        Function function,
        IReadOnlyList<StoreEntry> stores,
        int firstBlockIndex,
        int lastStoreIndex,
        int lastBlockIndex,
        int callInstructionIndex,
        Address stringAddress,
        IReadOnlyList<StoreEntry> stringStores)
    {
        if (!Dominates(function, function.Blocks[firstBlockIndex], function.Blocks[lastBlockIndex])
            && !IsUnconditionalLinearRange(function, firstBlockIndex, lastBlockIndex))
        {
            return false;
        }

        for (var index = firstBlockIndex; index <= lastBlockIndex; index++)
        {
            var block = function.Blocks[index];
            var start = index == firstBlockIndex ? lastStoreIndex + 1 : 0;
            var end = index == lastBlockIndex ? callInstructionIndex : block.Instructions.Count;
            if (index == firstBlockIndex && index == lastBlockIndex)
                start = lastStoreIndex + 1;

            for (var instructionIndex = start; instructionIndex < end; instructionIndex++)
            {
                var instruction = block.Instructions[instructionIndex].Item1;
                if (instruction is Load)
                {
                    return false;
                }

                if (instruction is not Store store)
                {
                    if (instruction.HasSideEffects)
                        return false;
                    continue;
                }

                var storeEntry = stores.FirstOrDefault(
                    entry => ReferenceEquals(entry.Instruction, store));
                if (storeEntry is null
                    || !ReferenceEquals(storeEntry.Base, stringAddress.Base)
                    || !OverlapsString(storeEntry, stringStores))
                    continue;

                return false;
            }
        }

        return true;
    }

    private static bool OverlapsString(StoreEntry entry, IReadOnlyList<StoreEntry> stringStores)
    {
        var start = stringStores.Min(candidate => candidate.Offset);
        var end = stringStores.Max(candidate => candidate.Offset + candidate.Bytes.Length);
        var entryEnd = entry.Offset + entry.Bytes.Length;
        return entry.Offset < end && entryEnd > start;
    }

    private static bool Dominates(Function function, BasicBlock dominator, BasicBlock block)
    {
        var blocks = function.Blocks;
        var all = new HashSet<BasicBlock>(blocks, ReferenceComparer<BasicBlock>.Instance);
        var dominators = blocks.ToDictionary(
            candidate => candidate,
            candidate => ReferenceEquals(candidate, blocks[0])
                ? new HashSet<BasicBlock>([candidate], ReferenceComparer<BasicBlock>.Instance)
                : new HashSet<BasicBlock>(all, ReferenceComparer<BasicBlock>.Instance),
            ReferenceComparer<BasicBlock>.Instance);

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var candidate in blocks.Skip(1))
            {
                var predecessors = candidate.Predecessors
                    .Where(predecessor => dominators.ContainsKey(predecessor))
                    .ToArray();
                var next = new HashSet<BasicBlock>(ReferenceComparer<BasicBlock>.Instance)
                {
                    candidate
                };

                if (predecessors.Length > 0)
                {
                    var intersection = new HashSet<BasicBlock>(
                        dominators[predecessors[0]],
                        ReferenceComparer<BasicBlock>.Instance);
                    foreach (var predecessor in predecessors.Skip(1))
                        intersection.IntersectWith(dominators[predecessor]);
                    next.UnionWith(intersection);
                }

                if (!next.SetEquals(dominators[candidate]))
                {
                    dominators[candidate] = next;
                    changed = true;
                }
            }
        }

        return dominators.TryGetValue(block, out var set) && set.Contains(dominator);
    }

    private static bool IsUnconditionalLinearRange(Function function, int firstBlockIndex, int lastBlockIndex)
    {
        for (var index = firstBlockIndex; index < lastBlockIndex; index++)
        {
            if (function.Blocks[index].Terminator.Item1 is not Branch branch)
                return false;

            var next = function.Blocks[index + 1];
            if (branch.BlockTarget != null && ReferenceEquals(branch.BlockTarget, next))
                continue;

            if (branch.Target.Value is Const { Immediate: var target }
                && unchecked((ulong)target) == next.EntryAddress)
                continue;

            return false;
        }

        return true;
    }

    private static bool TryResolveAddress(
        Value value,
        IReadOnlyDictionary<NamedValue, InstructionValue> definitions,
        out Address address,
        HashSet<NamedValue>? visiting = null)
    {
        if (value is NamedValue named
            && definitions.TryGetValue(named, out var definition))
        {
            visiting ??= new HashSet<NamedValue>(ReferenceComparer<NamedValue>.Instance);
            if (!visiting.Add(named))
            {
                address = null!;
                return false;
            }

            Address? resolved = definition switch
            {
                Copy copy => TryResolveAddress(copy.Src, definitions, out var copyAddress, visiting)
                    ? copyAddress
                    : null,
                BinaryOperation
                {
                    Op: BinaryOperation.Operator.Add or BinaryOperation.Operator.Sub,
                    Rhs: Const { Immediate: var displacement },
                    Lhs: var lhs
                } operation when TryResolveAddress(lhs, definitions, out var lhsAddress, visiting)
                    => new Address(
                        lhsAddress.Base,
                        operation.Op == BinaryOperation.Operator.Sub
                            ? unchecked(lhsAddress.Offset - displacement)
                            : unchecked(lhsAddress.Offset + displacement)),
                BinaryOperation
                {
                    Op: BinaryOperation.Operator.Add,
                    Lhs: Const { Immediate: var displacement },
                    Rhs: var rhs
                } when TryResolveAddress(rhs, definitions, out var rhsAddress, visiting)
                    => new Address(rhsAddress.Base, unchecked(rhsAddress.Offset + displacement)),
                _ => new Address(value, 0),
            };

            visiting.Remove(named);
            if (resolved is null)
            {
                address = null!;
                return false;
            }

            address = resolved;
            return true;
        }

        address = new Address(value, 0);
        return true;
    }

    private static bool TryGetBytes(Const value, out byte[] bytes)
    {
        if (value.Size is 0 or > 8)
        {
            bytes = [];
            return false;
        }

        var raw = unchecked((ulong)value.Immediate);
        bytes = new byte[value.Size];
        for (var index = 0; index < bytes.Length; index++)
            bytes[index] = unchecked((byte)(raw >> (index * 8)));
        return true;
    }

    private static bool IsPrintableStringByte(byte value)
        => value is 9 or 10 or 13 or >= 32 and <= 126;

    private static void RebuildUses(Function function)
    {
        var values = new HashSet<Value>(ReferenceComparer<Value>.Instance);
        foreach (var value in function.Values)
            values.Add(value);

        foreach (var block in function.Blocks)
        {
            foreach (var (instruction, _) in block.Instructions)
            {
                if (instruction is InstructionValue instructionValue)
                    values.Add(instructionValue.Result);
                foreach (var operand in instruction.Operands)
                    values.Add(operand);
            }

            foreach (var operand in block.Terminator.Item1.Operands)
                values.Add(operand);
        }

        foreach (var value in values)
            value.UsedBy.Clear();

        foreach (var block in function.Blocks)
        {
            foreach (var (instruction, _) in block.Instructions)
                foreach (var operand in instruction.Operands)
                    operand.UsedBy.Add(instruction);

            foreach (var operand in block.Terminator.Item1.Operands)
                operand.UsedBy.Add(block.Terminator.Item1);
        }
    }
}
