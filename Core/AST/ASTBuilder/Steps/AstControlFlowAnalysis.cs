using System;
using System.Collections.Generic;
using System.Linq;
using RevZ.Core.IR;
using IR = RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder.Steps;

// CFG analysis is prepared before AST emission and does not create AST nodes.
internal sealed class AstControlFlowAnalysis
{
    private readonly IR.Function _function;
    private readonly Dictionary<BasicBlock, AstLoopRegion> _loops = [];
    private readonly Dictionary<BasicBlock, HashSet<BasicBlock>> _postDominators;

    public IReadOnlyDictionary<int, AstLoopRegion> LoopsByStart { get; }

    public AstControlFlowAnalysis(Function function)
    {
        _function = function;

        foreach (var loop in function.Loops)
            if (TryCreateAstLoopRegion(function, loop, out var region))
                _loops.Add(loop.Header, region);

        _postDominators = _loops.Count == 0 ? [] : ComputePostDominators(function);

        foreach (var (header, region) in _loops.ToArray())
        {
            var exits = region.Body.SelectMany(GetSuccessors)
                .Where(block => !region.Body.Contains(block)).Distinct().ToArray();
            _loops[header] = region with { Continuation = FindCommonPostDominator(exits) };
        }

        LoopsByStart = SelectLoops(_loops.Values).ToDictionary(region => region.Start);
    }

    public bool TryGetLoop(BasicBlock header, out AstLoopRegion region)
        => _loops.TryGetValue(header, out region!);

    public Loop? FindNestedLoop(BasicBlock header, AstLoopRegion enclosing)
        => _function.Loops.FirstOrDefault(candidate => !ReferenceEquals(candidate, enclosing.Loop)
            && ReferenceEquals(candidate.Header, header)
            && candidate.Body.All(enclosing.Body.Contains));

    private static List<AstLoopRegion> SelectLoops(IEnumerable<AstLoopRegion> regions)
    {
        var candidates = regions.ToList();

        candidates.Sort((a, b) =>
        {
            var length = (b.End - b.Start).CompareTo(a.End - a.Start);
            return length != 0 ? length : a.Start.CompareTo(b.Start);
        });

        var selected = new List<AstLoopRegion>();
        foreach (var candidate in candidates)
        {
            if (selected.Any(loop => loop.Start == candidate.Start && loop.End == candidate.End))
                continue;

            if (selected.Any(loop => OverlapsPartially(loop, candidate)))
                continue;

            selected.Add(candidate);
        }

        selected.Sort((a, b) => a.Start.CompareTo(b.Start));
        return selected;
    }

    private static bool OverlapsPartially(AstLoopRegion a, AstLoopRegion b)
    {
        var disjoint = a.End < b.Start || b.End < a.Start;
        var contains = (a.Start <= b.Start && b.End <= a.End)
            || (b.Start <= a.Start && a.End <= b.End);

        return !disjoint && !contains;
    }

    private static bool TryCreateAstLoopRegion(IR.Function func, Loop loop, out AstLoopRegion layout)
    {
        layout = null!;

        var blocks = func.Blocks;
        if (blocks.Count == 0 || !loop.Body.Contains(loop.Header))
            return false;

        var body = loop.Body.ToHashSet();
        var start = int.MaxValue;
        var end = -1;

        foreach (var block in body)
        {
            var blockIndex = blocks.IndexOf(block);
            if (blockIndex < 0)
                return false;

            start = Math.Min(start, blockIndex);
            end = Math.Max(end, blockIndex);
        }

        if (start == int.MaxValue)
            return false;

        var headerIndex = blocks.IndexOf(loop.Header);

        // Exit-only blocks between loop blocks are emitted inside the while.
        var exitRegion = new HashSet<BasicBlock>();
        for (var i = start; i <= end; i++)
        {
            if (!body.Contains(blocks[i]))
                exitRegion.Add(blocks[i]);
        }

        foreach (var block in exitRegion)
        {
            if (!IsExitRegionBlock(func, block, body, exitRegion))
                return false;
        }

        if (headerIndex != start && headerIndex != end)
            return false;

        if (headerIndex == start && exitRegion.Count == 0
            && Enumerable.Range(start, end - start + 1).All(index =>
                blocks[index].Terminator.Item1 is Branch { BlockTarget: { } target }
                && ReferenceEquals(target, index == end ? loop.Header : blocks[index + 1])))
        {
            layout = new AstLoopRegion(start, end, loop.Header, false, true, blocks[end], null)
            {
                Loop = loop,
                Body = body
            };
            return true;
        }

        if (loop.Header.Terminator.Item1 is not CBranch branch
            || branch.TrueTarget == null
            || branch.FalseTarget == null)
            return false;

        var trueInside = body.Contains(branch.TrueTarget);
        var falseInside = body.Contains(branch.FalseTarget);
        if (!trueInside && !falseInside)
            return false;

        // Both header edges stay inside: while (1) with explicit breaks.
        var infinite = trueInside && falseInside;

        BasicBlock? exitBlock = null;
        if (!infinite)
        {
            var insideTarget = trueInside ? branch.TrueTarget : branch.FalseTarget;
            var outsideTarget = trueInside ? branch.FalseTarget : branch.TrueTarget;
            if (!body.Contains(insideTarget))
                return false;

            exitBlock = outsideTarget;
        }

        // A single latch at the end of the body becomes the implicit back edge.
        var lastBodyIndex = headerIndex == start ? end : end - 1;
        var lastBodyBlock = blocks[lastBodyIndex];
        var backEdgeSources = body
            .Where(block => !ReferenceEquals(block, loop.Header) && TargetsHeader(block, loop.Header))
            .Select(block => blocks.IndexOf(block))
            .ToArray();

        BasicBlock? implicitBackEdge = null;
        if (backEdgeSources.Length == 1
            && backEdgeSources[0] == lastBodyIndex
            && lastBodyBlock.Terminator.Item1 is Branch { BlockTarget: { } backEdgeTarget }
            && ReferenceEquals(backEdgeTarget, loop.Header))
        {
            implicitBackEdge = lastBodyBlock;
        }

        layout = new AstLoopRegion(
            start,
            end,
            loop.Header,
            !trueInside,
            infinite,
            implicitBackEdge,
            exitBlock
        )
        {
            Loop = loop,
            Body = body
        };
        return true;
    }

    private static bool TargetsHeader(BasicBlock block, BasicBlock header)
        => block.Terminator.Item1 switch
        {
            Branch branch => ReferenceEquals(branch.BlockTarget, header),
            CBranch branch => ReferenceEquals(branch.TrueTarget, header)
                || ReferenceEquals(branch.FalseTarget, header),
            _ => false,
        };

    private static bool IsExitRegionBlock(
        IR.Function func,
        BasicBlock block,
        HashSet<BasicBlock> body,
        HashSet<BasicBlock> exitRegion)
    {
        if (func.Loops.Any(loop => ReferenceEquals(loop.Header, block)
            || loop.Body.Contains(block)))
            return false;

        var hasPredecessor = false;
        foreach (var candidate in func.Blocks)
        {
            foreach (var target in GetSuccessors(candidate))
            {
                if (!ReferenceEquals(target, block))
                    continue;

                hasPredecessor = true;
                if (!body.Contains(candidate) && !exitRegion.Contains(candidate))
                    return false;
            }
        }

        if (!hasPredecessor)
            return false;

        // Exit regions must not re-enter the loop.
        return GetSuccessors(block).All(target => !body.Contains(target));
    }

    public static IEnumerable<BasicBlock> GetSuccessors(BasicBlock block)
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

    private static Dictionary<BasicBlock, HashSet<BasicBlock>> ComputePostDominators(IR.Function function)
    {
        var terminating = function.Blocks.Where(block => !GetSuccessors(block).Any()).ToHashSet();
        var changed = true;

        while (changed)
        {
            changed = false;

            foreach (var block in function.Blocks)
                if (GetSuccessors(block).Any(terminating.Contains))
                    changed |= terminating.Add(block);
        }

        var postDominators = function.Blocks.ToDictionary(block => block,
            block => !terminating.Contains(block) ? new HashSet<BasicBlock>()
                : GetSuccessors(block).Any() ? terminating.ToHashSet() : new HashSet<BasicBlock> { block });
        changed = true;

        while (changed)
        {
            changed = false;

            foreach (var block in function.Blocks)
            {
                var successors = GetSuccessors(block).ToArray();

                if (successors.Length == 0 || !terminating.Contains(block))
                    continue;

                var common = postDominators[successors[0]].ToHashSet();

                foreach (var successor in successors.Skip(1))
                    common.IntersectWith(postDominators[successor]);

                common.Add(block);

                if (common.SetEquals(postDominators[block]))
                    continue;

                postDominators[block] = common;
                changed = true;
            }
        }

        return postDominators;
    }

    private BasicBlock? FindCommonPostDominator(BasicBlock[] exits)
    {
        if (exits.Length == 0)
            return null;

        var candidates = _postDominators[exits[0]].ToHashSet();

        foreach (var exit in exits.Skip(1))
            candidates.IntersectWith(_postDominators[exit]);

        return candidates.OrderByDescending(block => _postDominators[block].Count).FirstOrDefault();
    }


    public BasicBlock? FindJoin(BasicBlock left, BasicBlock right, BasicBlock? follow,
        BasicBlock? stop, IReadOnlySet<BasicBlock> path)
    {
        Dictionary<BasicBlock, int> Reachable(BasicBlock start)
        {
            var distances = new Dictionary<BasicBlock, int>();
            var work = new Queue<(BasicBlock Block, int Distance)>();
            work.Enqueue((start, 0));

            while (work.TryDequeue(out var item))
            {
                if (path.Contains(item.Block) || ReferenceEquals(item.Block, follow)
                    || !distances.TryAdd(item.Block, item.Distance))
                    continue;

                if (ReferenceEquals(item.Block, stop))
                    continue;

                foreach (var successor in GetSuccessors(item.Block))
                    work.Enqueue((successor, item.Distance + 1));
            }

            return distances;
        }

        var leftDistances = Reachable(left);
        var rightDistances = Reachable(right);
        return leftDistances.Keys.Where(rightDistances.ContainsKey)
            .OrderBy(block => leftDistances[block] + rightDistances[block])
            .FirstOrDefault();
    }
}
