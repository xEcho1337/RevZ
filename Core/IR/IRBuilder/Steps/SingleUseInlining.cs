using System.Linq;

namespace RevZ.Core.IR.IRBuilder.Steps;

public static class SingleUseInlining
{
    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            foreach (var (instruction, _) in block.Instructions)
            {
                if (instruction is not Copy copy
                    || copy.Result.UsedBy.Count != 1)
                {
                    if (instruction is Load load && load.Result.UsedBy.Count == 1)
                    {
                        var loadUser = load.Result.UsedBy[0];
                        if (loadUser.Operands.Count(value => ReferenceEquals(value, load.Result)) == 1)
                        {
                            loadUser.UpdateOperand(load.Result,
                                new InlineLoadValue(load.Address, load.Result.Type));
                        }
                    }

                    continue;
                }

                var user = copy.Result.UsedBy[0];
                var occurrences = user.Operands.Count(operand => ReferenceEquals(operand, copy.Result));

                if (occurrences != 1)
                    continue;

                // Only copies can be replaced by another Value. Arithmetic,
                // comparisons, loads and phis must remain in the IR.
                user.UpdateOperand(copy.Result, copy.Src);
            }
        }
    }
}
