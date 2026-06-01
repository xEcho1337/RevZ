using Revbro.Core.IR;

namespace Revbro.Core.Decompilation;

public static class PhiElimination
{
    public static void Run(Module mod)
    {
        foreach (var func in mod.Functions)
        {
            // Loop in reverse order, so we can remove the instructions at the
            // end for the iteration without any problem.
            for (int i = func.Blocks.Count - 1; i >= 0; i--)
            {
                var func_block = func.Blocks[i];
                for (int j = func_block.Instructions.Count - 1; j >= 0; j--)
                {
                    if (func_block.Instructions[j].Item1 is not Phi)
                        continue;

                    var phi = (Phi)func_block.Instructions[j].Item1;
                    foreach (var (block, val) in phi.Inputs)
                        block.Instructions.Add((new Copy(phi.Result, val), SourceInfo.MaxValue /* TODO: choose what address to use */));

                    func_block.Instructions.RemoveAt(j);
                }
            }
        }
    }
}
