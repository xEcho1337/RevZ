namespace RevZ.Core.IR.IRBuilder.Steps;

public static class AlgebraicSimplification
{
    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            for (var i = block.Instructions.Count - 1; i >= 0; i--)
            {
                // TODO: support more than just the AND operator
                if (block.Instructions[i].Item1 is not BinaryOperation
                    {
                        Op: BinaryOperation.Operator.And
                    } operation
                    || !ReferenceEquals(operation.Lhs, operation.Rhs))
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
}
