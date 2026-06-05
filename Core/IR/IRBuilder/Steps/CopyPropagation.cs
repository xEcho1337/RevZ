using System;

namespace Revbro.Core.IR.IRBuilder.Steps;

public static class CopyPropagation
{
    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            foreach (var (instr, _) in block.Instructions)
            {
                if (instr is not Copy copy || copy.Result.UsedBy.Count == 0)
                    continue;

                foreach (var used in copy.Result.UsedBy.ToArray())
                    used.UpdateOperand(copy.Result, copy.Src);

                Console.WriteLine($"CopyP {function.Name}: {copy.Result} = {instr.GetType().Name}");
                copy.Result.UsedBy.Clear();
            }
        }
    }
}
