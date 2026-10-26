using System;

namespace Revbro.Core.IR.IRBuilder.Steps;

public static class ConstantFolding
{
    private static bool TryGetConstant(BinaryOperation operation, out long value)
    {
        if (operation.Lhs is Const lhs && operation.Rhs is Const rhs)
        {
            value = operation.Op switch
            {
                BinaryOperation.Operator.Add => lhs.Immediate + rhs.Immediate,
                BinaryOperation.Operator.Sub => lhs.Immediate - rhs.Immediate,
                BinaryOperation.Operator.LShift => lhs.Immediate << (int)rhs.Immediate,
                BinaryOperation.Operator.RShift => lhs.Immediate >> (int)rhs.Immediate,
                BinaryOperation.Operator.And => lhs.Immediate & rhs.Immediate,
                BinaryOperation.Operator.Or => lhs.Immediate | rhs.Immediate,
                BinaryOperation.Operator.Xor => lhs.Immediate ^ rhs.Immediate,
                _ => throw new ArgumentOutOfRangeException(),
            };

            return true;
        }

        // The IR keeps register values in SSA form, so `xor reg, reg` and `sub reg, reg`
        // are visible through the same value instance and can be folded to zero.
        if ((operation.Op == BinaryOperation.Operator.Xor || operation.Op == BinaryOperation.Operator.Sub)
            && operation.Lhs == operation.Rhs)
        {
            value = 0;
            return true;
        }

        value = 0;
        return false;
    }

    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            for (var i = block.Instructions.Count - 1; i >= 0; i--)
            {
                if (block.Instructions[i].Item1 is not BinaryOperation operation)
                    continue;

                if (!TryGetConstant(operation, out var value))
                    continue;

                var folded = new Const(false, operation.Result.Type.Size, value);

                foreach (var used in operation.Result.UsedBy.ToArray())
                    used.UpdateOperand(operation.Result, folded);

                foreach (var operand in operation.Operands)
                    operand.UsedBy.Remove(operation);

                function.Values.Remove(operation.Result);
                function.Values.Add(folded);
                block.Instructions.RemoveAt(i);
            }
        }
    }
}
