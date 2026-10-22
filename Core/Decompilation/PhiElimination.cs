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
                var funcBlock = func.Blocks[i];
                for (int j = funcBlock.Instructions.Count - 1; j >= 0; j--)
                {
                    if (funcBlock.Instructions[j].Item1 is not Phi phi)
                        continue;

                    for (var idx = 0; idx < phi.Inputs.Length; idx++)
                        phi.Blocks[idx].Instructions.Add(
                            (new Copy(phi.Result, phi.Inputs[idx]), SourceInfo.MaxValue /* TODO: choose what address to use */)
                        );

                    funcBlock.Instructions.RemoveAt(j);
                }
            }
        }
    }
}
