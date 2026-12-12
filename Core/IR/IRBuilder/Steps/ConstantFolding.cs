using System;
using System.Linq;

namespace RevZ.Core.IR.IRBuilder.Steps;

public static class ConstantFolding
{
    private static bool IsLoopBlock(Function function, BasicBlock block)
        => function.Loops.Any(loop => loop.Body.Contains(block));

    private static bool TryGetConstant(BinaryOperation operation, out long value)
    {
        if (operation.Lhs is Const lhs && operation.Rhs is Const rhs)
        {
            if (operation.Op == BinaryOperation.Operator.Div && rhs.Immediate == 0)
            {
                value = 0;
                return false;
            }

            value = operation.Op switch
            {
                BinaryOperation.Operator.Add => lhs.Immediate + rhs.Immediate,
                BinaryOperation.Operator.Sub => lhs.Immediate - rhs.Immediate,
                BinaryOperation.Operator.Mul => lhs.Immediate * rhs.Immediate,
                BinaryOperation.Operator.Div => lhs.Immediate / rhs.Immediate,
                BinaryOperation.Operator.LShift => lhs.Immediate << (int)rhs.Immediate,
                BinaryOperation.Operator.RShift => lhs.Immediate >> (int)rhs.Immediate,
                BinaryOperation.Operator.RShiftLogical => (long)(unchecked((ulong)lhs.Immediate) >> (int)rhs.Immediate),
                BinaryOperation.Operator.And => lhs.Immediate & rhs.Immediate,
                BinaryOperation.Operator.Or => lhs.Immediate | rhs.Immediate,
                BinaryOperation.Operator.Xor => lhs.Immediate ^ rhs.Immediate,
                _ => throw new ArgumentOutOfRangeException(),
            };

            return true;
        }

        // The IR keeps register values in SSA form, so `xor reg, reg` and `sub reg, reg`
        // are visible through the same value instance and can be folded to zero.
        if (operation.Op is BinaryOperation.Operator.Xor or BinaryOperation.Operator.Sub
            && operation.Lhs == operation.Rhs)
        {
            value = 0;
            return true;
        }

        value = 0;
        return false;
    }

    private static ulong ToUnsigned(Const value)
    {
        var bits = value.Size * 8;
        if (bits >= 64)
            return unchecked((ulong)value.Immediate);

        var mask = (1UL << bits) - 1;
        return unchecked((ulong)value.Immediate) & mask;
    }

    private static long ToSigned(Const value)
    {
        var bits = value.Size * 8;
        var raw = ToUnsigned(value);
        if (bits >= 64)
            return unchecked((long)raw);

        var signBit = 1UL << (bits - 1);
        return unchecked((long)((raw ^ signBit) - signBit));
    }

    private static bool TryGetConstant(Comparison comparison, out long value)
    {
        if (comparison.Lhs is not Const lhs || comparison.Rhs is not Const rhs)
        {
            value = 0;
            return false;
        }

        var result = comparison.Signed
            ? comparison.Op switch
            {
                Comparison.Operand.Equal => ToSigned(lhs) == ToSigned(rhs),
                Comparison.Operand.NotEqual => ToSigned(lhs) != ToSigned(rhs),
                Comparison.Operand.Greater => ToSigned(lhs) > ToSigned(rhs),
                Comparison.Operand.GreaterEqual => ToSigned(lhs) >= ToSigned(rhs),
                Comparison.Operand.Less => ToSigned(lhs) < ToSigned(rhs),
                Comparison.Operand.LessEqual => ToSigned(lhs) <= ToSigned(rhs),
                _ => throw new ArgumentOutOfRangeException(),
            }
            : comparison.Op switch
            {
                Comparison.Operand.Equal => ToUnsigned(lhs) == ToUnsigned(rhs),
                Comparison.Operand.NotEqual => ToUnsigned(lhs) != ToUnsigned(rhs),
                Comparison.Operand.Greater => ToUnsigned(lhs) > ToUnsigned(rhs),
                Comparison.Operand.GreaterEqual => ToUnsigned(lhs) >= ToUnsigned(rhs),
                Comparison.Operand.Less => ToUnsigned(lhs) < ToUnsigned(rhs),
                Comparison.Operand.LessEqual => ToUnsigned(lhs) <= ToUnsigned(rhs),
                _ => throw new ArgumentOutOfRangeException(),
            };

        value = result ? 1 : 0;
        return true;
    }

    private static bool TryGetConstant(ZeroExtend extension, out long value)
    {
        if (extension.Int is not Const input)
        {
            value = 0;
            return false;
        }

        value = unchecked((long)ToUnsigned(input));
        return true;
    }

    private static bool TryGetConstant(SignExtend extension, out long value)
    {
        if (extension.Int is not Const input)
        {
            value = 0;
            return false;
        }

        value = ToSigned(input);
        return true;
    }

    private static void ReplaceWithConstant(
        Function function,
        BasicBlock block,
        int instructionIndex,
        InstructionValue instruction,
        long value)
    {
        var folded = new Const(false, instruction.Result.Type.Size, value);
        function.Values.Add(folded);
        ReplaceWithValue(function, block, instructionIndex, instruction, folded);
    }

    private static void ReplaceWithValue(
        Function function,
        BasicBlock block,
        int instructionIndex,
        InstructionValue instruction,
        Value replacement)
    {
        foreach (var used in instruction.Result.UsedBy.ToArray())
            used.UpdateOperand(instruction.Result, replacement);

        foreach (var operand in instruction.Operands)
            operand.UsedBy.Remove(instruction);

        function.Values.Remove(instruction.Result);
        block.Instructions.RemoveAt(instructionIndex);
    }

    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            for (var i = block.Instructions.Count - 1; i >= 0; i--)
            {
                if (block.Instructions[i].Item1 is not InstructionValue instruction)
                    continue;

                // Keep branch predicates as explicit comparisons. Folding a
                // predicate that feeds a terminator lets the later CFG pass
                // erase real paths from the recovered control flow, even when
                // the current operands happen to be constants.
                // Loop-carried predicates must remain explicit until the loop
                // is structured; otherwise the back edge can be folded using
                // the wrong iteration value. Other provably constant branch
                // predicates are safe to fold and let CFG/DCE remove the
                // impossible path.
                if (IsLoopBlock(function, block)
                    && instruction.Result.UsedBy.Any(user => user is CBranch))
                    continue;

                if (instruction is Select { Condition: Const condition } select)
                {
                    var selected = condition.Immediate != 0 ? select.TrueValue : select.FalseValue;

                    if (selected is Const constant)
                    {
                        var bits = select.Result.Type.Size * 8;
                        var mask = bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;
                        var selectedValue = unchecked((long)(unchecked((ulong)constant.Immediate) & mask));
                        ReplaceWithConstant(function, block, i, select, selectedValue);
                    }
                    else if (selected.Type.Size == select.Result.Type.Size)
                    {
                        ReplaceWithValue(function, block, i, select, selected);
                    }

                    continue;
                }

                long value = 0;
                var canFold = instruction switch
                {
                    BinaryOperation operation => TryGetConstant(operation, out value),
                    Comparison comparison => TryGetConstant(comparison, out value),
                    ZeroExtend extension => TryGetConstant(extension, out value),
                    SignExtend extension => TryGetConstant(extension, out value),
                    _ => false
                };

                if (!canFold)
                    continue;

                ReplaceWithConstant(function, block, i, instruction, value);
            }
        }
    }
}
