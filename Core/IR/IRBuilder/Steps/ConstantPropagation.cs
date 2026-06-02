namespace Revbro.Core.IR.IRBuilder.Steps;

public static class ConstantPropagation
{
    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            for (var i = 0; i < block.Instructions.Count; i++)
            {
                var instr = block.Instructions[i].Item1;

                switch (instr)
                {
                    case Copy v:
                        break;
                }

                //block.Instructions.RemoveAt(i);
                //i--;
            }
        }
    }
}
