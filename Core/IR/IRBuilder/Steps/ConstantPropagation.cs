using System;

namespace Revbro.Core.IR.IRBuilder.Steps;

public static class ConstantPropagation
{
    public static void Run(Function function)
    {
        foreach (var _val in function.Values)
        {
            if (_val is not Const v)
                return;

            foreach (var used in v.UsedBy)
                used.UpdateOperand(v, v);

            Console.WriteLine("AA");
            v.UsedBy.Clear();
        }
    }
}
