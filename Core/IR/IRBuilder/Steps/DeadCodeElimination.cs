using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace RevZ.Core.IR.IRBuilder.Steps;

public static class DeadCodeElimination
{
    public static void Run(Function function)
    {
        var instructions = new List<InstructionValue>();
        var inlineRoots = new List<Value>();

        foreach (var block in function.Blocks)
        {
            foreach (var (instruction, _) in block.Instructions)
            {
                if (instruction is not InstructionValue instructionValue)
                    continue;

                instructions.Add(instructionValue);

                foreach (var operand in instruction.Operands)
                {
                    if (operand is InlineLoadValue or InlineCallValue)
                        inlineRoots.Add(operand);
                }
            }
        }

        Dictionary<NamedValue, InstructionValue>? definitions = null;
        if (inlineRoots.Count != 0)
        {
            definitions = new Dictionary<NamedValue, InstructionValue>(
                instructions.Count,
                ReferenceComparer<NamedValue>.Instance);

            foreach (var instruction in instructions)
                definitions[instruction.Result] = instruction;
        }

        // Most functions have no inline values. Keep that common path simple and walk it backwards exactly once
        if (inlineRoots.Count == 0)
        {
            var fastPathRemovedInstructions = new HashSet<InstructionValue>(
                ReferenceComparer<InstructionValue>.Instance);
            var fastPathRemovedValues = new HashSet<Value>(ReferenceComparer<Value>.Instance);

            foreach (var block in function.Blocks)
            {
                for (var i = block.Instructions.Count - 1; i >= 0; i--)
                {
                    if (block.Instructions[i].Item1 is not InstructionValue instr
                        || HasLiveUsers(instr.Result, fastPathRemovedInstructions)
                        || instr.HasSideEffects)
                        continue;

                    fastPathRemovedInstructions.Add(instr);
                    fastPathRemovedValues.Add(instr.Result);
                    block.Instructions.RemoveAt(i);
                }
            }

            if (fastPathRemovedValues.Count != 0)
                function.Values.RemoveAll(fastPathRemovedValues.Contains);

            RebuildUsedBy(function);

            return;
        }

        // Inline loads and calls do not register themselves in Value.UsedBy. They
        // therefore need a separate dependency walk, but that walk must happen once
        // per pass instead of once for every candidate instruction
        var inlineReferencedValues = definitions == null
            ? null
            : CollectInlineReferencedValues(inlineRoots, definitions);
        var pending = new Queue<InstructionValue>(instructions);
        var queued = new HashSet<InstructionValue>(ReferenceComparer<InstructionValue>.Instance);
        foreach (var instruction in instructions)
            queued.Add(instruction);

        var removedInstructions = new HashSet<InstructionValue>(ReferenceComparer<InstructionValue>.Instance);
        var removedValues = new HashSet<Value>(ReferenceComparer<Value>.Instance);

        while (pending.Count != 0)
        {
            var instr = pending.Dequeue();
            queued.Remove(instr);
            if (removedInstructions.Contains(instr)
                || HasLiveUsers(instr.Result, removedInstructions)
                || instr.HasSideEffects
                || inlineReferencedValues?.Contains(instr.Result) == true)
                continue;

            removedInstructions.Add(instr);
            removedValues.Add(instr.Result);

            foreach (var op in instr.Operands)
            {
                if (op is NamedValue named
                    && definitions?.TryGetValue(named, out var producer) == true
                    && !removedInstructions.Contains(producer)
                    && queued.Add(producer))
                    pending.Enqueue(producer);
            }
        }

        // Keep the physical instruction lists in their original order while removing
        // all definitions selected by the worklist. Iterating backwards makes each
        // removal O(1) and leaves terminators untouched.
        foreach (var block in function.Blocks)
        {
            for (var i = block.Instructions.Count - 1; i >= 0; i--)
            {
                if (block.Instructions[i].Item1 is InstructionValue instr
                    && removedInstructions.Contains(instr))
                    block.Instructions.RemoveAt(i);
            }
        }

        // Removing each value individually makes this pass quadratic because List.Remove
        // searches the complete value list for every dead instruction. Values are unique
        // objects, so a reference-identity set preserves the intended semantics while
        // making the cleanup linear.
        if (removedValues.Count != 0)
            function.Values.RemoveAll(removedValues.Contains);

        RebuildUsedBy(function);
    }

    private static bool HasLiveUsers(
        NamedValue value,
        HashSet<InstructionValue> removedInstructions)
    {
        foreach (var user in value.UsedBy)
        {
            if (user is not InstructionValue instruction
                || !removedInstructions.Contains(instruction))
                return true;
        }

        return false;
    }

    private static void RebuildUsedBy(Function function)
    {
        foreach (var value in function.Values)
            value.UsedBy.Clear();

        foreach (var block in function.Blocks)
        {
            foreach (var (instruction, _) in block.Instructions)
            {
                foreach (var operand in instruction.Operands)
                    operand.UsedBy.Add(instruction);
            }

            var terminator = block.Terminator.Item1;
            foreach (var operand in terminator.Operands)
                operand.UsedBy.Add(terminator);
        }
    }

    private static HashSet<NamedValue> CollectInlineReferencedValues(
        List<Value> inlineRoots,
        Dictionary<NamedValue, InstructionValue> definitions)
    {
        var referenced = new HashSet<NamedValue>(ReferenceComparer<NamedValue>.Instance);
        var pending = new Stack<Value>();

        foreach (var inlineRoot in inlineRoots)
            AddInlineDependencies(inlineRoot, pending);

        while (pending.Count != 0)
        {
            var current = pending.Pop();

            switch (current)
            {
                case NamedValue named:
                    if (!referenced.Add(named)
                        || !definitions.TryGetValue(named, out var definition))
                        continue;

                    foreach (var operand in definition.Operands)
                        pending.Push(operand);
                    break;

                case InlineLoadValue inline:
                    pending.Push(inline.Address);
                    break;

                case InlineCallValue call:
                    foreach (var operand in call.Call.Operands)
                        pending.Push(operand);
                    break;
            }
        }

        return referenced;
    }

    private static void AddInlineDependencies(Value operand, Stack<Value> pending)
    {
        switch (operand)
        {
            case InlineLoadValue inline:
                pending.Push(inline.Address);
                break;

            case InlineCallValue call:
                foreach (var callOperand in call.Call.Operands)
                    pending.Push(callOperand);
                break;
        }
    }

    private sealed class ReferenceComparer<T> : IEqualityComparer<T>
        where T : class
    {
        public static ReferenceComparer<T> Instance { get; } = new();

        public bool Equals(T? x, T? y) => ReferenceEquals(x, y);

        public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
    }
}

