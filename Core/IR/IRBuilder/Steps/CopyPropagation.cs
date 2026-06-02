namespace Revbro.Core.IR.IRBuilder.Steps;

public static class CopyPropagation
{
    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            foreach (var (instr, _) in block.Instructions)
            {
                if (instr is not Copy copy)
                    continue;

                for (var j = copy.Result.UsedBy.Count - 1; j >= 0; j--)
                    copy.Result.UsedBy[j].UpdateOperand(copy.Result, copy.Src);

                copy.Result.UsedBy.Clear();
            }
        }
    }
}
