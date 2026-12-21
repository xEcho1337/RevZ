using System.Collections.Generic;
using System.Linq;
using RevZ.Core.IR;
using IR = RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder.Steps;

// CFG analysis is prepared before AST emission and does not create AST nodes.
internal sealed class AstControlFlowAnalysis
{
    private readonly Dictionary<BasicBlock, AstLoopRegion> _loops = [];
    private readonly Dictionary<BasicBlock, HashSet<BasicBlock>> _postDominators;
    private readonly Dictionary<BasicBlock, HashSet<BasicBlock>> _predecessors;

    public AstControlFlowAnalysis(Function function)
    {
        _predecessors = function.Blocks.ToDictionary(block => block, _ => new HashSet<BasicBlock>());

        foreach (var block in function.Blocks)
            foreach (var successor in GetSuccessors(block))
                if (_predecessors.TryGetValue(successor, out var predecessors))
                    predecessors.Add(block);

        foreach (var loop in function.Loops)
            _loops.Add(loop.Header, new AstLoopRegion(loop, loop.Body.ToHashSet()));

        _postDominators = _loops.Count == 0 ? [] : ComputePostDominators(function);

        foreach (var (header, region) in _loops.ToArray())
        {
            var exits = region.Body.SelectMany(GetSuccessors)
                .Where(block => !region.Body.Contains(block)).Distinct().ToArray();
            _loops[header] = region with { Continuation = FindCommonPostDominator(exits) };
        }
    }

    public bool TryGetLoop(BasicBlock header, out AstLoopRegion region)
        => _loops.TryGetValue(header, out region!);

    public BasicBlock? FindLoopContinuation(AstLoopRegion region)
    {
        if (region.Continuation != null)
            return region.Continuation;

        // Other exits may return directly. Keep an externally shared exit after
        // the loop when structuring the entire function by control flow.
        return region.Body.SelectMany(GetSuccessors)
            .Where(block => !region.Body.Contains(block))
            .Distinct()
            .OrderByDescending(exit => _predecessors[exit].Count(block => !region.Body.Contains(block)))
            .ThenBy(exit => exit.EntryAddress)
            .FirstOrDefault();
    }

    public bool CanInlineLoopExit(BasicBlock block, AstLoopRegion region, IReadOnlySet<BasicBlock> inlinedExits)
        => _predecessors.TryGetValue(block, out var predecessors)
            && predecessors.Count > 0
            && predecessors.All(predecessor => region.Body.Contains(predecessor) || inlinedExits.Contains(predecessor));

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
            .Where(candidate => stop == null
                || stop.Instructions.Count == 0 && stop.Terminator.Item1 is Return or Unreachable
                || !BypassesJoin(left, candidate) && !BypassesJoin(right, candidate))
            .OrderBy(block => leftDistances[block] + rightDistances[block])
            .FirstOrDefault();

        bool BypassesJoin(BasicBlock start, BasicBlock join)
        {
            var pending = new Stack<BasicBlock>();
            var visited = new HashSet<BasicBlock>();
            pending.Push(start);

            while (pending.TryPop(out var block))
            {
                if (ReferenceEquals(block, join) || path.Contains(block) || ReferenceEquals(block, follow)
                    || !visited.Add(block))
                    continue;

                if (ReferenceEquals(block, stop))
                    return true;

                foreach (var successor in GetSuccessors(block))
                    pending.Push(successor);
            }

            return false;
        }
    }
}
