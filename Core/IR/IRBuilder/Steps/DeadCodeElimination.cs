namespace Revbro.Core.IR.IRBuilder.Steps;

public static class DeadCodeElimination
{
    public static void Run(Function function)
    {
        return;

        foreach (var block in function.Blocks)
        {
            for (var i = block.Instructions.Count - 1; i >= 0; i--)
            {
                if (block.Instructions[i].Item1 is not InstructionValue instr)
                    continue;

                if (instr.Result.UsedBy.Count != 0 && instr.HasSideEffects)
                    continue;


                function.Values.Remove(instr.Result);
                block.Instructions.RemoveAt(i);
            }
        }
    }
}

