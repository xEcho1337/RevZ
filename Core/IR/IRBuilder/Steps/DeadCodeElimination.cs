using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace RevZ.Core.IR.IRBuilder.Steps;

public static class DeadCodeElimination
{
    public static void Run(Function function)
    {
        var instructions = new List<InstructionValue>();
        var inlineRoots = new List<Value>();
        var externallyUsedValues = new List<NamedValue>();

        foreach (var block in function.Blocks)
        {
            foreach (var (instruction, _) in block.Instructions)
            {
                foreach (var operand in instruction.Operands)
                {
                    if (operand is InlineLoadValue or InlineCallValue)
                        inlineRoots.Add(operand);
                }

                if (instruction is not InstructionValue instructionValue)
                {
                    foreach (var operand in instruction.Operands)
                    {
                        if (operand is NamedValue named)
                            externallyUsedValues.Add(named);
                    }
                    continue;
                }

                instructions.Add(instructionValue);
            }
        }

        var definitions = new Dictionary<NamedValue, InstructionValue>(
            instructions.Count,
            ReferenceComparer<NamedValue>.Instance);
        foreach (var instruction in instructions)
            definitions[instruction.Result] = instruction;

        // Mark live instructions from their observable effects and follow their
        // dependencies. This is linear in the instruction/value graph and does not
        // depend on block or instruction order.
        var live = new HashSet<InstructionValue>(
            ReferenceComparer<InstructionValue>.Instance);
        var pending = new Stack<InstructionValue>();

        foreach (var instruction in instructions)
        {
            if (instruction.HasSideEffects
                || instruction.Result.UsedBy.Any(user => user is not InstructionValue))
            {
                if (live.Add(instruction))
                    pending.Push(instruction);
            }
        }

        foreach (var value in externallyUsedValues)
        {
            if (definitions.TryGetValue(value, out var instruction)
                && live.Add(instruction))
                pending.Push(instruction);
        }

        if (inlineRoots.Count != 0)
        {
            foreach (var value in CollectInlineReferencedValues(inlineRoots, definitions))
            {
                if (definitions.TryGetValue(value, out var instruction)
                    && live.Add(instruction))
                    pending.Push(instruction);
            }
        }

        while (pending.Count != 0)
        {
            var instruction = pending.Pop();
            foreach (var operand in instruction.Operands)
            {
                if (operand is NamedValue named
                    && definitions.TryGetValue(named, out var producer)
                    && live.Add(producer))
                    pending.Push(producer);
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
                    && !live.Contains(instr))
                    block.Instructions.RemoveAt(i);
            }
        }

        // Removing each value individually makes this pass quadratic because List.Remove
        // searches the complete value list for every dead instruction. Values are unique
        // objects, so a reference-identity set preserves the intended semantics while
        // making the cleanup linear.
        function.Values.RemoveAll(value =>
            value is NamedValue named
            && definitions.TryGetValue(named, out var instruction)
            && !live.Contains(instruction));

        RebuildUsedBy(function);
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

