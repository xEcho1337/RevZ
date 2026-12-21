using System.Collections.Generic;

namespace RevZ.Core.IR.IRBuilder.Steps;

public static class ControlFlowSimplification
{
    public static void Run(Function function)
    {
        if (function.Blocks.Count == 0)
            return;

        var changed = SimplifyConstantBranches(function);
        changed |= RemoveUnreachableBlocks(function);

        if (changed)
            function.Loops.Clear();
    }

    private static bool SimplifyConstantBranches(Function function)
    {
        var changed = false;

        foreach (var block in function.Blocks)
        {
            if (block.Terminator.Item1 is not CBranch branch
                || branch.Cmp is not Const condition)
                continue;

            var target = condition.Immediate != 0
                ? branch.TrueTarget
                : branch.FalseTarget;

            foreach (var operand in branch.Operands)
                operand.UsedBy.Remove(branch);

            if (condition.Immediate == 0 && target == null)
            {
                block.Terminator = (new Unreachable(), block.Terminator.Item2);
                changed = true;
                continue;
            }

            var branchTarget = condition.Immediate != 0
                ? branch.Target
                : new TargetAbsolute(new Const(
                    false,
                    branch.Target.Value.Type.Size,
                    unchecked((long)target!.EntryAddress)));

            var jump = new Branch(branchTarget, target);
            branchTarget.Value.UsedBy.Add(jump);
            block.Terminator = (jump, block.Terminator.Item2);
            changed = true;
        }

        return changed;
    }

    private static bool RemoveUnreachableBlocks(Function function)
    {
        var reachable = new HashSet<BasicBlock>();
        var pending = new Stack<BasicBlock>();
        pending.Push(function.Blocks[0]);

        while (pending.Count > 0)
        {
            var block = pending.Pop();
            if (!reachable.Add(block))
                continue;

            switch (block.Terminator.Item1)
            {
                case Branch { BlockTarget: { } target }:
                    pending.Push(target);
                    break;

                case CBranch branch:
                    if (branch.TrueTarget != null)
                        pending.Push(branch.TrueTarget);
                    if (branch.FalseTarget != null)
                        pending.Push(branch.FalseTarget);
                    break;
            }
        }

        if (reachable.Count == function.Blocks.Count)
            return false;

        function.Blocks = function.Blocks.FindAll(reachable.Contains);
        return true;
    }
}
