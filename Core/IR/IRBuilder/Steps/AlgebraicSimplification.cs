namespace RevZ.Core.IR.IRBuilder.Steps;

public static class AlgebraicSimplification
{
    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            for (var i = block.Instructions.Count - 1; i >= 0; i--)
            {
                if (block.Instructions[i].Item1 is not BinaryOperation
                    { Op: BinaryOperation.Operator.And } operation
                    || !IsIdentityAnd(operation))
                    continue;

                // x & x is exactly x. Replace every consumer before removing
                // the temporary result from the function and its use lists.
                foreach (var used in operation.Result.UsedBy.ToArray())
                    used.UpdateOperand(operation.Result, operation.Lhs);

                foreach (var operand in operation.Operands)
                    operand.UsedBy.Remove(operation);

                function.Values.Remove(operation.Result);
                block.Instructions.RemoveAt(i);
            }
        }
    }

    private static bool IsIdentityAnd(BinaryOperation operation)
    {
        if (ReferenceEquals(operation.Lhs, operation.Rhs))
            return true;

        return IsFullWidthMask(operation.Lhs, operation.Rhs)
            || IsFullWidthMask(operation.Rhs, operation.Lhs);
    }

    private static bool IsFullWidthMask(Value value, Value mask)
    {
        if (value.Type is not IntType { Size: var size }
            || mask is not Const constant)
            return false;

        var bits = size * 8;
        var expected = bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;
        var actual = unchecked((ulong)constant.Immediate);
        return (actual & expected) == expected;
    }
}
