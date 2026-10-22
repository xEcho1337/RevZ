using System.Collections.Generic;

namespace Revbro.Core.IR.IRBuilder.Steps;

public static class DeadCodeElimination
{
    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            List<int> indiciesToRemove = [];

            for (var i = block.Instructions.Count - 1; i >= 0; i--)
            {
                if (block.Instructions[i].Item1 is not InstructionValue instr)
                    continue;

                if (instr.Result.UsedBy.Count != 0 || instr.HasSideEffects)
                    continue;

                foreach (var op in instr.Operands)
                    op.UsedBy.Remove(instr);

                function.Values.Remove(instr.Result);
                block.Instructions.RemoveAt(i);
            }

            indiciesToRemove.Sort();
            indiciesToRemove.Reverse();

            foreach (var i in indiciesToRemove)
                block.Instructions.RemoveAt(i);
        }
    }
}

