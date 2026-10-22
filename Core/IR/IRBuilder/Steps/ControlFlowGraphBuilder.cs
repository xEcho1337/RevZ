using System;
using System.Collections.Generic;

namespace Revbro.Core.IR.IRBuilder.Steps;

public class ControlFlowGraphBuilder(List<Function> _functions)
{
    private readonly List<Function> functions = _functions;

    public static BasicBlock? ResolveBasicBlock(OperatorTarget target, Function func)
    {
        switch (target)
        {
            case TargetAbsolute v:
                SourceInfo addr = v.Value switch
                {
                    Const c => (SourceInfo)c.Immediate,
                    _ => throw new NotImplementedException(),
                };

                return func.Blocks.Find(b => b.StartAddress() == addr);
        }

        return null;
    }

    public Function? ResolveFunction(OperatorTarget target)
    {
        switch (target)
        {
            // TODO: implement the others

            case TargetAbsolute v:
                return functions.Find(f => f.StartAddress == (SourceInfo)((Const)v.Value).Immediate);
        }

        return null;
    }

    public void ResolveTargets()
    {
        foreach (var func in functions)
        {
            for (int i = 0; i < func.Blocks.Count; i++)
            {
                var block = func.Blocks[i];

                foreach (var (instr, _) in block.Instructions.FindAll(i => i.Item1 is Call))
                {
                    var call = (Call)instr;
                    call.FunctionTarget = ResolveFunction(call.Target);
                }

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

                        // The fall-through block is the next one in address order. A conditional
                        // jump as the very last instruction of a function has no fall-through.
                        v.FalseTarget = i + 1 < func.Blocks.Count ? func.Blocks[i + 1] : null;
                        break;
                }
            }
        }
    }

    public void FindLoops()
    {

    }

    public void Run()
    {
        ResolveTargets();
        FindLoops();
    }
}
