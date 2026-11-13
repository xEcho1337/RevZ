using System;
using System.Collections.Generic;
using System.Linq;

namespace RevZ.Core.IR.IRBuilder.Steps;

// Evaluates a single-block loop when its stack input is fully constant. This
// keeps the transformation in the IR, where loads, widths and SSA uses are
// still explicit, instead of baking a binary-specific rewrite into the AST.
public static class StaticLoopConstants
{
    private readonly record struct EvalValue(bool IsPointer, long Pointer, ulong Scalar)
    {
        public static EvalValue PointerValue(long value) => new(true, value, 0);
        public static EvalValue ScalarValue(ulong value) => new(false, 0, value);
    }

    public static void Run(IReadOnlyList<Function> functions)
    {
        foreach (var function in functions)
            foreach (var loop in function.Loops.Where(loop => loop.Body.Length == 1).ToArray())
                TryFold(function, loop);
    }

    private static void TryFold(Function function, Loop loop)
    {
        var block = loop.Header;
        if (block.Terminator.Item1 is not CBranch branch
            || (!ReferenceEquals(branch.TrueTarget, block)
                && !ReferenceEquals(branch.FalseTarget, block)))
            return;

        var definitions = function.Blocks
            .SelectMany(candidate => candidate.Instructions.Select(pair => pair.Item1))
            .OfType<InstructionValue>()
            .ToDictionary(instruction => instruction.Result);
        var memory = BuildConstantMemory(function, block, definitions);
        if (memory.Count == 0)
            return;

        var previous = new Dictionary<Value, EvalValue>();
        var final = new Dictionary<Value, EvalValue>();
        for (var iteration = 0; iteration < 1024; iteration++)
        {
            var values = new Dictionary<Value, EvalValue>();
            foreach (var phi in block.Instructions.Select(pair => pair.Item1).OfType<Phi>())
            {
                var input = iteration == 0 ? phi.Inputs[0] : phi.Inputs[1];
                if (!TryEvaluate(input, iteration == 0 ? values : previous, definitions, memory, out var phiValue))
                {
                    return;
                }
                values[phi.Result] = phiValue;
            }

            foreach (var instruction in block.Instructions.Select(pair => pair.Item1))
            {
                if (instruction is Phi)
                    continue;

                if (!TryEvaluateInstruction(instruction, values, definitions, memory, out var result))
                {
                    return;
                }
                if (instruction is InstructionValue value)
                    values[value.Result] = result;
            }

            if (!TryEvaluate(branch.Cmp, values, definitions, memory, out var condition)
                || condition.IsPointer)
            {
                return;
            }

            final = values;
            var continues = branch.TrueTarget == block
                ? condition.Scalar != 0
                : condition.Scalar == 0;
            if (!continues)
            {
                break;
            }

            previous = values;
            if (iteration == 1023)
                return;
        }

        var outsideResults = block.Instructions
            .Select(pair => pair.Item1)
            .OfType<InstructionValue>()
            .Where(instruction => instruction.Result.UsedBy.Any(user =>
                !ReferenceEquals(user, instruction)
                && !block.Instructions.Any(pair => ReferenceEquals(pair.Item1, user))))
            .ToArray();

        foreach (var instruction in outsideResults)
        {
            if (!final.TryGetValue(instruction.Result, out var value) || value.IsPointer)
                continue;

            var constant = new Const(false, instruction.Result.Type.Size, unchecked((long)value.Scalar));
            foreach (var user in instruction.Result.UsedBy.ToArray())
            {
                if (!block.Instructions.Any(pair => ReferenceEquals(pair.Item1, user)))
                    user.UpdateOperand(instruction.Result, constant);
            }
            function.Values.Add(constant);
        }
    }

    private static Dictionary<long, byte> BuildConstantMemory(
        Function function,
        BasicBlock loop,
        IReadOnlyDictionary<NamedValue, InstructionValue> definitions)
    {
        var memory = new Dictionary<long, byte>();
        foreach (var block in function.Blocks.TakeWhile(candidate => !ReferenceEquals(candidate, loop)))
        {
            foreach (var instruction in block.Instructions.Select(pair => pair.Item1).OfType<Store>())
            {
                if (!TryRelativeOffset(instruction.Address, definitions, out _, out var offset)
                    || !TryEvaluate(instruction.Data, new Dictionary<Value, EvalValue>(), definitions, memory, out var data)
                    || data.IsPointer)
                {
                    continue;
                }

                var bytes = Math.Min(instruction.Data.Type.Size, (byte)8);
                var raw = data.Scalar;
                for (var index = 0; index < bytes; index++)
                    memory[offset + index] = unchecked((byte)(raw >> (index * 8)));
            }
        }

        return memory;
    }

    private static bool TryEvaluateInstruction(
        Instruction instruction,
        IReadOnlyDictionary<Value, EvalValue> values,
        IReadOnlyDictionary<NamedValue, InstructionValue> definitions,
        IReadOnlyDictionary<long, byte> memory,
        out EvalValue result)
    {
        switch (instruction)
        {
            case Load load when TryEvaluate(load.Address, values, definitions, memory, out var address)
                && address.IsPointer:
                result = EvalValue.ScalarValue(ReadMemory(memory, address.Pointer, load.Result.Type.Size));
                return true;
            case Copy copy:
                return TryEvaluate(copy.Src, values, definitions, memory, out result);
            case BinaryOperation operation
                when TryEvaluate(operation.Lhs, values, definitions, memory, out var lhs)
                && TryEvaluate(operation.Rhs, values, definitions, memory, out var rhs):
                result = EvaluateBinary(operation.Op, lhs, rhs);
                return true;
            case ZeroExtend extension when TryEvaluate(extension.Int, values, definitions, memory, out var extended):
                result = EvalValue.ScalarValue(extended.Scalar);
                return true;
            case SignExtend extension when TryEvaluate(extension.Int, values, definitions, memory, out var signed):
                result = EvalValue.ScalarValue(signed.Scalar);
                return true;
            case Comparison comparison
                when TryEvaluate(comparison.Lhs, values, definitions, memory, out var left)
                && TryEvaluate(comparison.Rhs, values, definitions, memory, out var right):
                result = EvalValue.ScalarValue(EvaluateComparison(comparison, left, right) ? 1UL : 0UL);
                return true;
            default:
                result = default;
                return false;
        }
    }

    private static bool TryEvaluate(
        Value value,
        IReadOnlyDictionary<Value, EvalValue> values,
        IReadOnlyDictionary<NamedValue, InstructionValue> definitions,
        IReadOnlyDictionary<long, byte> memory,
        out EvalValue result,
        HashSet<NamedValue>? visiting = null)
    {
        if (values.TryGetValue(value, out result))
            return true;
        if (value is Const constant)
        {
            result = EvalValue.ScalarValue(unchecked((ulong)constant.Immediate));
            return true;
        }
        if (value is NamedValue named
            && (named.Name.StartsWith("rsp", StringComparison.Ordinal)
                || named.Name.StartsWith("rbp", StringComparison.Ordinal)
                || named.Name.StartsWith("phi_rsp", StringComparison.Ordinal)
                || named.Name.StartsWith("phi_rbp", StringComparison.Ordinal)))
        {
            result = EvalValue.PointerValue(0);
            return true;
        }
        if (value is not NamedValue defined || !definitions.TryGetValue(defined, out var instruction))
        {
            result = default;
            return false;
        }

        visiting ??= [];
        if (!visiting.Add(defined))
        {
            result = default;
            return false;
        }

        var evaluated = TryEvaluateInstruction(instruction, values, definitions, memory, out result);
        visiting.Remove(defined);
        return evaluated;
    }

    private static bool TryRelativeOffset(
        Value value,
        IReadOnlyDictionary<NamedValue, InstructionValue> definitions,
        out NamedValue baseValue,
        out long offset)
    {
        if (value is NamedValue namedCopy
            && definitions.TryGetValue(namedCopy, out var definitionCopy)
            && definitionCopy is Copy copy
            && TryRelativeOffset(copy.Src, definitions, out baseValue, out offset))
            return true;

        if (value is NamedValue named
            && definitions.TryGetValue(named, out var definitionBinary)
            && definitionBinary is BinaryOperation definedOperation
            && definedOperation.Rhs is Const { Immediate: var definedDisplacement }
            && TryRelativeOffset(definedOperation.Lhs, definitions, out baseValue, out var definedBaseOffset))
        {
            offset = definedOperation.Op == BinaryOperation.Operator.Sub
                ? definedBaseOffset - definedDisplacement
                : definedBaseOffset + definedDisplacement;
            return definedOperation.Op is BinaryOperation.Operator.Add or BinaryOperation.Operator.Sub;
        }
        if (value is NamedValue named2)
        {
            baseValue = named2;
            offset = 0;
            return true;
        }

        baseValue = null!;
        offset = 0;
        return false;
    }

    private static EvalValue EvaluateBinary(BinaryOperation.Operator op, EvalValue lhs, EvalValue rhs)
    {
        if (lhs.IsPointer && !rhs.IsPointer && op is BinaryOperation.Operator.Add or BinaryOperation.Operator.Sub)
            return EvalValue.PointerValue(op == BinaryOperation.Operator.Add
                ? lhs.Pointer + unchecked((long)rhs.Scalar)
                : lhs.Pointer - unchecked((long)rhs.Scalar));

        var left = lhs.Scalar;
        var right = rhs.Scalar;
        var value = op switch
        {
            BinaryOperation.Operator.Add => left + right,
            BinaryOperation.Operator.Sub => left - right,
            BinaryOperation.Operator.Mul => left * right,
            BinaryOperation.Operator.Div when right != 0 => left / right,
            BinaryOperation.Operator.And => left & right,
            BinaryOperation.Operator.Or => left | right,
            BinaryOperation.Operator.Xor => left ^ right,
            BinaryOperation.Operator.LShift => left << (int)(right & 63),
            BinaryOperation.Operator.RShift or BinaryOperation.Operator.RShiftLogical => left >> (int)(right & 63),
            _ => 0UL,
        };
        return EvalValue.ScalarValue(value);
    }

    private static bool EvaluateComparison(Comparison comparison, EvalValue lhs, EvalValue rhs)
    {
        var left = lhs.IsPointer ? unchecked((ulong)lhs.Pointer) : lhs.Scalar;
        var right = rhs.IsPointer ? unchecked((ulong)rhs.Pointer) : rhs.Scalar;
        return comparison.Op switch
        {
            Comparison.Operand.Equal => left == right,
            Comparison.Operand.NotEqual => left != right,
            Comparison.Operand.Greater => left > right,
            Comparison.Operand.GreaterEqual => left >= right,
            Comparison.Operand.Less => left < right,
            Comparison.Operand.LessEqual => left <= right,
            _ => false,
        };
    }

    private static ulong ReadMemory(IReadOnlyDictionary<long, byte> memory, long offset, byte size)
    {
        ulong value = 0;
        for (var index = 0; index < size; index++)
            value |= (ulong)memory.GetValueOrDefault(offset + index) << (index * 8);
        return value;
    }
}
