namespace RevZ.Core.IR.IRBuilder.Steps;

public static class ConstantPropagation
{
    public static void Run(Function function)
    {
        foreach (var val in function.Values)
        {
            if (val is not Const v)
                continue;

            foreach (var used in v.UsedBy.ToArray())
                used.UpdateOperand(v, v);
        }
    }
}
