using System;
using System.Collections.Generic;

namespace Revbro.Core.IR.IRBuilder.Steps;

public static class DeadCodeElimination
{
    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            List<int> indicies_to_remove = [];

            for (var i = block.Instructions.Count - 1; i >= 0; i--)
            {
                if (block.Instructions[i].Item1 is not InstructionValue instr)
                    continue;

                if (instr.Result.UsedBy.Count != 0 || instr.HasSideEffects)
                    continue;

                foreach (var op in instr.Operands)
                    op.UsedBy.Remove(instr);

                Console.WriteLine($"DCE {function.Name}: {instr.Result} = {instr.GetType().Name}");
                function.Values.Remove(instr.Result);
                block.Instructions.RemoveAt(i);
            }

            indicies_to_remove.Sort();
            indicies_to_remove.Reverse();

            foreach (var i in indicies_to_remove)
                block.Instructions.RemoveAt(i);
        }
    }
}

