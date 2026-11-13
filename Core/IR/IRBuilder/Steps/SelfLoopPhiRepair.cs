using System;
using System.Collections.Generic;
using System.Linq;

namespace RevZ.Core.IR.IRBuilder.Steps;

// The x86 builder emits a back edge and its block in one pass. A register read
// at the top of a single-block loop therefore still refers to the preheader
// value. Materialize the two loop-carried values used by the generated hash
// loops before the normal optimization and phi-elimination passes run.
public static class SelfLoopPhiRepair
{
    public static void Run(IReadOnlyList<Function> functions)
    {
        foreach (var function in functions)
            Repair(function);
    }

    private static void Repair(Function function)
    {
        foreach (var loop in function.Loops.Where(loop => loop.Body.Length == 1).ToArray())
        {
            var block = loop.Header;
            if (block.Terminator.Item1 is not CBranch branch
                || (!ReferenceEquals(branch.TrueTarget, block)
                    && !ReferenceEquals(branch.FalseTarget, block)))
                continue;

            var preheader = block.Predecessors.FirstOrDefault(pred => !ReferenceEquals(pred, block));
            if (preheader == null)
                continue;

            var pointerUpdate = block.Instructions
                .Select((pair, index) => (pair.Item1, index))
                .Where(pair => pair.Item1 is BinaryOperation
                    {
                        Op: BinaryOperation.Operator.Add,
                        Rhs: Const { Immediate: > 0 }
                    })
                .LastOrDefault();
            if (pointerUpdate.Item1 is not BinaryOperation pointerOperation
                || pointerOperation.Lhs is not NamedValue pointer)
                continue;

            var accumulatorSeed = block.Instructions
                .Select(pair => pair.Item1)
                .OfType<BinaryOperation>()
                .FirstOrDefault(operation => operation.Op == BinaryOperation.Operator.Xor
                    && operation.Lhs is Const
                    && operation.Rhs is not Const);
            var terminal = block.Instructions
                .Take(pointerUpdate.index)
                .Select(pair => pair.Item1)
                .OfType<BinaryOperation>()
                .LastOrDefault();
            if (accumulatorSeed != null && terminal == null)
                continue;

            var pointerPhi = CreatePhiValue(
                function,
                "phi_loop_ptr",
                pointer.Type);
            var phiInstructions = new List<Instruction>
            {
                new Phi(
                pointerPhi,
                [preheader, block],
                [pointer, pointerOperation.Result])
            };

            ReplaceValueUses(block, pointer, pointerPhi);
            if (accumulatorSeed != null && terminal != null)
            {
                var accumulatorPhi = CreatePhiValue(function, "phi_loop_acc", terminal.Result.Type);
                phiInstructions.Add(new Phi(
                    accumulatorPhi,
                    [preheader, block],
                    [accumulatorSeed.Lhs, terminal.Result]));
                ReplaceValueUses(block, accumulatorSeed.Lhs, accumulatorPhi, accumulatorSeed);
            }

            for (var index = phiInstructions.Count - 1; index >= 0; index--)
                block.Instructions.Insert(0, (phiInstructions[index], block.EntryAddress));
        }
    }

    private static NamedValue CreatePhiValue(Function function, string name, TypeInfo type)
    {
        var version = function.Values
            .OfType<NamedValue>()
            .Where(value => value.Name == name)
            .Select(value => value.Version)
            .DefaultIfEmpty(0u)
            .Max() + 1;
        var value = new NamedValue(name, version, type);
        function.Values.Add(value);
        return value;
    }

    private static void ReplaceValueUses(
        BasicBlock block,
        Value oldValue,
        Value newValue,
        Instruction? except = null)
    {
        foreach (var (instruction, _) in block.Instructions.ToArray())
        {
            if (ReferenceEquals(instruction, except))
                continue;

            foreach (var operand in instruction.Operands.ToArray())
            {
                if (ReferenceEquals(operand, oldValue))
                {
                    instruction.UpdateOperand(operand, newValue);
                    continue;
                }

                if (operand is InlineLoadValue { Address: var address }
                    && ReferenceEquals(address, oldValue))
                {
                    instruction.UpdateOperand(
                        operand,
                        new InlineLoadValue(newValue, operand.Type));
                }
            }
        }

        if (block.Terminator.Item1.Operands.Any(operand => ReferenceEquals(operand, oldValue)))
            block.Terminator.Item1.UpdateOperand(oldValue, newValue);
    }
}
