using System;

namespace Revbro.Core.IR.IRBuilder.Steps;

public static class ControlFlowGraphBuilder
{
    public static BasicBlock? ResolveBasicBlock(OperatorTarget target, Function func)
    {
        switch (target)
        {
            case TargetMemAddress:
                // TODO: if addr does not depend on registers we can get the block
                break;

            case TargetAbsolute v:
                SourceInfo addr = v.Value switch
                {
                    Const c => c.Immediate,
                    _ => throw new NotImplementedException(),
                };

                return func.Blocks.Find(b => b.StartAddress() == addr);
        }

        return null;
    }

    public static void Run(Function func)
    {
        for (int i = 0; i < func.Blocks.Count; i++)
        {
            var block = func.Blocks[i];

            switch (block.Terminator.Item1)
            {
                case Unreachable:
                case Return:
                    break;

                case Branch v:
                    v.BlockTarget = ResolveBasicBlock(v.Target, func);
                    break;

                case CBranch v:
                    v.TrueTarget = ResolveBasicBlock(v.Target, func);

                    if (func.Blocks.Count == (i + 1))
                        throw new NotImplementedException("fallthrough to next function");
                    v.FalseTarget = func.Blocks[i + 1];
                    break;
            }
        }
    }
}
