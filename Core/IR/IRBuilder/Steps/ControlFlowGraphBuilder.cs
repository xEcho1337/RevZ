using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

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

                var exact = func.Blocks.Find(b => b.StartAddress() == addr);
                if (exact != null)
                    return exact;

                // Jump targets can point at NOP padding that the IR builder skips. In that
                // case the real destination is the next basic block.
                if (func.Blocks.Count == 0 || addr < func.Blocks[0].StartAddress())
                    return null;

                return func.Blocks
                    .Where(block => block.StartAddress() > addr)
                    .MinBy(block => block.StartAddress());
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

    private static IEnumerable<BasicBlock> GetSuccessors(BasicBlock block)
    {
        switch (block.Terminator.Item1)
        {
            case Branch { BlockTarget: { } target }:
                yield return target;
                break;

            case CBranch branch:
                if (branch.TrueTarget != null)
                    yield return branch.TrueTarget;
                if (branch.FalseTarget != null)
                    yield return branch.FalseTarget;
                break;
        }
    }

    public void FindLoops()
    {
        foreach (var func in functions)
            FindLoops(func);
    }

    /// <summary>
    /// Finds the natural loops of <paramref name="func"/> using dominators and back edges.
    /// </summary>
    private static void FindLoops(Function func)
    {
        var blocks = func.Blocks;
        if (blocks.Count == 0)
            return;

        var indexByBlock = new Dictionary<BasicBlock, int>();
        for (var i = 0; i < blocks.Count; i++)
            indexByBlock[blocks[i]] = i;

        var successors = new List<int>[blocks.Count];
        var predecessors = new List<int>[blocks.Count];
        for (var i = 0; i < blocks.Count; i++)
        {
            successors[i] = [];
            predecessors[i] = [];
        }

        for (var i = 0; i < blocks.Count; i++)
        {
            foreach (var target in GetSuccessors(blocks[i]))
            {
                if (!indexByBlock.TryGetValue(target, out var targetIndex))
                    continue;

                if (!successors[i].Contains(targetIndex))
                    successors[i].Add(targetIndex);
                if (!predecessors[targetIndex].Contains(i))
                    predecessors[targetIndex].Add(i);
            }
        }

        // Only blocks reachable from the function entry can be part of a loop.
        var reachable = new bool[blocks.Count];
        var work = new Stack<int>();
        reachable[0] = true;
        work.Push(0);

        while (work.Count > 0)
        {
            var current = work.Pop();
            foreach (var next in successors[current])
            {
                if (reachable[next])
                    continue;

                reachable[next] = true;
                work.Push(next);
            }
        }

        var reachableBlocks = Enumerable.Range(0, blocks.Count)
            .Where(blockIndex => reachable[blockIndex])
            .ToArray();

        // dominators[n] is the set of blocks that dominate n.
        var dominators = new HashSet<int>[blocks.Count];
        foreach (var blockIndex in reachableBlocks)
            dominators[blockIndex] = [.. reachableBlocks];

        dominators[0] = [0];

        var changed = true;
        while (changed)
        {
            changed = false;

            foreach (var blockIndex in reachableBlocks)
            {
                if (blockIndex == 0)
                    continue;

                HashSet<int>? newDominators = null;
                foreach (var predecessor in predecessors[blockIndex])
                {
                    if (!reachable[predecessor])
                        continue;

                    if (newDominators == null)
                        newDominators = new HashSet<int>(dominators[predecessor]);
                    else
                        newDominators.IntersectWith(dominators[predecessor]);
                }

                newDominators ??= [blockIndex];
                newDominators.Add(blockIndex);

                if (newDominators.SetEquals(dominators[blockIndex]))
                    continue;

                dominators[blockIndex] = newDominators;
                changed = true;
            }
        }

        // An edge u -> v is a back edge when v dominates u; v is the loop header.
        var backEdgesByHeader = new Dictionary<int, List<int>>();
        foreach (var source in reachableBlocks)
        {
            foreach (var target in successors[source])
            {
                if (!reachable[target] || !dominators[source].Contains(target))
                    continue;

                if (!backEdgesByHeader.TryGetValue(target, out var latches))
                    backEdgesByHeader[target] = latches = [];
                latches.Add(source);
            }
        }

        foreach (var (headerIndex, latches) in backEdgesByHeader.OrderBy(pair => pair.Key))
        {
            // Collect the natural loop body by walking predecessors backwards from every
            // latch until the header is reached. The header itself belongs to the body.
            var body = new HashSet<int> { headerIndex };
            work = new Stack<int>(latches);

            while (work.Count > 0)
            {
                var current = work.Pop();
                if (current == headerIndex || !body.Add(current))
                    continue;

                foreach (var predecessor in predecessors[current])
                {
                    if (!reachable[predecessor] || predecessor == headerIndex)
                        continue;

                    work.Push(predecessor);
                }
            }

            if (body.Count == 1)
                continue;

            // Reject loops with extra entries: the header must dominate every body block
            // and no edge from outside the body may enter it.
            var isClosed = true;
            foreach (var blockIndex in body)
            {
                if (blockIndex == headerIndex)
                    continue;

                if (!dominators[blockIndex].Contains(headerIndex)
                    || predecessors[blockIndex].Any(predecessor => !body.Contains(predecessor)))
                {
                    isClosed = false;
                    break;
                }
            }

            if (!isClosed)
                continue;

            var bodyBlocks = body
                .OrderBy(blockIndex => blockIndex)
                .Select(blockIndex => blocks[blockIndex])
                .ToImmutableArray();

            var header = blocks[headerIndex];
            var exitTargets = successors[headerIndex]
                .Where(target => !body.Contains(target))
                .Distinct()
                .ToArray();

            func.Loops.Add(new Loop(
                header,
                bodyBlocks,
                blocks[latches.OrderBy(latch => latch).Last()],
                exitTargets.Length == 1 ? blocks[exitTargets[0]] : null
            ));
        }
    }

    public void Run()
    {
        ResolveTargets();
        FindLoops();
    }
}
