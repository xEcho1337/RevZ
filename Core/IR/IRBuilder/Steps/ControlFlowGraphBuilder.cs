using System;
using System.Collections.Generic;
using System.Linq;

namespace Revbro.Core.IR.IRBuilder.Steps;

public class ControlFlowGraphBuilder(List<Function> _functions)
{
    private List<Function> functions = _functions;

    public static BasicBlock? ResolveBasicBlock(OperatorTarget target, Function func)
    {
        switch (target)
        {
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

    public Function? ResolveFunction(OperatorTarget target)
    {
        switch (target)
        {
            // TODO: implement the others

            case TargetAbsolute v:
                SourceInfo addr = v.Value switch
                {
                    Const c => c.Immediate,
                    _ => throw new NotImplementedException(),
                };

                return functions.Find(f => f.StartAddress() == addr);
        }

        return null;
    }

    public void Run()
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

                        if (func.Blocks.Count == (i + 1))
                            throw new NotImplementedException("fallthrough to next function");
                        v.FalseTarget = func.Blocks[i + 1];
                        break;
                }
            }
        }
    }
}
