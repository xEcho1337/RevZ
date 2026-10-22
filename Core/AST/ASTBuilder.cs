using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Revbro.Core.IR;

namespace Revbro.Core.AST;

public class ASTBuilder(Module mod, Func<ulong, string?>? resolveString = null)
{
    private readonly Module Mod = mod;

    private readonly Func<ulong, string?>? stringResolver = resolveString;

    private readonly SymbolTable _rootSyms = new(null);
    private readonly List<Node> _rootNodes = [];

    private sealed record LoopLayout(
        int Start,
        int End,
        BasicBlock Header,
        bool NegateCondition,
        bool Infinite,
        BasicBlock? ImplicitBackEdge
    );

    private Node Translate(SymbolTable syms, OperatorTarget target)
    {
        return target switch
        {
            TargetAbsolute t => new MemAddress(Translate(syms, t.Value)),
            TargetRegister t => Translate(syms, t.Value),
            TargetMemAddress t => new MemAddress(Translate(syms, t.Address)),

            _ => throw new Exception("unreachable"),
        };
    }

    private Node Translate(SymbolTable syms, Value val)
    {
        switch (val)
        {
            case Const v:
                if (v.Type is IntType { Size: TypeInfo.Bit8, Signed: false })
                    return new CharLiteral((byte)v.Immediate);
                else if (v.Type is IntType)
                    return new NumberLiteral(v.Immediate);
                else
                    goto default;

            case InitialRegisterValue v:
                {
                    // TODO: search for function params
                    var sym = syms.Get(v.GetNameVersion());
                    if (sym != null)
                    {
                        return new Identifier(sym);
                    }
                    else
                    {
                        sym = new(SymbolKind.Variable, v.GetNameVersion(), v.Type);
                        syms.Add(sym);
                        return new Identifier(sym);
                    }
                }

            case NamedValue v:
                {
                    var sym = syms.Get(v.GetNameVersion());
                    if (sym != null)
                        return new Identifier(sym);
                    else
                        throw new Exception($"Cannot find symbol {v.GetNameVersion()}");
                }

            default:
                throw new NotImplementedException($"{val.GetType().Name}: {val}");
        }
    }

    private Node TranslateArgument(SymbolTable syms, Value argument)
    {
        if (argument is Const { Immediate: >= 0 } constant
            && stringResolver?.Invoke((ulong)constant.Immediate) is { } text)
        {
            return new StringLiteral(text);
        }

        return Translate(syms, argument);
    }

    private Node Translate(SymbolTable syms, IR.Instruction instr)
    {
        switch (instr)
        {
            case Copy v:
                {
                    var val = Translate(syms, v.Src);
                    var sym = syms.Get(v.Result.GetNameVersion());

                    if (sym != null)
                    {
                        return new Assign(Translate(syms, v.Result), val);
                    }
                    else
                    {
                        sym = new(SymbolKind.Variable, v.Result.GetNameVersion(), v.Result.Type);
                        syms.Add(sym);

                        // Phi elimination may define the same result in several predecessor
                        // blocks, so the declaration must stay assignable.
                        return new VarDecl(sym, false, val);
                    }

                }
            case Load v:
                {
                    var sym = syms.Get(v.Result.GetNameVersion());
                    if (sym != null)
                    {
                        return new Assign(Translate(syms, v.Result), Translate(syms, v.Address));
                    }
                    else
                    {
                        sym = new(SymbolKind.Variable, v.Result.GetNameVersion(), v.Result.Type);
                        syms.Add(sym);
                        return new VarDecl(sym, /*TODO:*/ false, Translate(syms, v.Address));
                    }
                }
            case Store v:
                return new Assign(
                    new MemAddress(Translate(syms, v.Address)),
                    Translate(syms, v.Data)
                );
            case Comparison v:
                {
                    var condition = new Condition(
                        v.Op,
                        Translate(syms, v.LHS),
                        Translate(syms, v.RHS)
                    );

                    var sym = syms.Get(v.Result.GetNameVersion());
                    if (sym != null)
                        return new Assign(new Identifier(sym), condition);

                    sym = new(SymbolKind.Variable, v.Result.GetNameVersion(), v.Result.Type);
                    syms.Add(sym);

                    // Comparisons are re-evaluated at the end of structured loops, so they
                    // cannot be declared const.
                    return new VarDecl(sym, false, condition);
                }
            case Call v:
                {
                    var arguments = v.Arguments
                        .Select(argument => TranslateArgument(syms, argument))
                        .ToImmutableArray();

                    if (v.FunctionTarget != null)
                        return new CallFunction(syms.Get(v.FunctionTarget.Name), null, arguments);

                    return new CallFunction(null, Translate(syms, v.Target), arguments);
                }
            case IR.BinaryOperation v:
                {
                    var sym = syms.Get(v.Result.GetNameVersion());
                    var node = new BinaryOperation(
                            v.Op,
                            Translate(syms, v.LHS),
                            Translate(syms, v.RHS)
                        );

                    if (sym != null)
                    {
                        return new Assign(new Identifier(sym), node);
                    }
                    else
                    {
                        sym = new(SymbolKind.Variable, v.Result.GetNameVersion(), v.Result.Type);
                        syms.Add(sym);
                        return new VarDecl(sym, /*TODO:*/ false, node);
                    }
                }
            case Branch v:
                {
                    Node node;
                    if (v.BlockTarget != null)
                        node = new Identifier(syms.GetOrAdd(new(SymbolKind.Label, v.BlockTarget.GetLabel(), new VoidType())));
                    else
                        node = Translate(syms, v.Target);

                    return new Goto(node);
                }
            case CBranch v:
                {
                    Node trueNode;
                    if (v.TrueTarget != null)
                        trueNode = new Identifier(syms.GetOrAdd(new(SymbolKind.Label, v.TrueTarget.GetLabel(), new VoidType())));
                    else
                        trueNode = new Goto(Translate(syms, v.Target));

                    Node? falseNode;
                    if (v.FalseTarget != null)
                        falseNode = new Identifier(syms.GetOrAdd(new(SymbolKind.Label, v.FalseTarget.GetLabel(), new VoidType())));
                    else
                        falseNode = null;

                    return new IfStmt(
                        Translate(syms, v.Cmp),
                        trueNode,
                        falseNode
                    );
                }

            case IR.Return:
                return new Return(null);

            case IR.Unreachable:
                return new Unreachable();

            default:
                throw new NotImplementedException($"{instr.GetType().Name}: {instr}");
        }
    }

    private static Label CreateLabel(SymbolTable syms, BasicBlock block)
        => new(syms.GetOrAdd(new Symbol(SymbolKind.Label, block.GetLabel(), new VoidType())));

    /// <summary>
    /// Selects the loops that can be rendered as <c>while</c> statements. Nested loops are
    /// allowed, but partially overlapping (irreducible) loops are ignored.
    /// </summary>
    private List<LoopLayout> SelectLoops(IR.Function func)
    {
        var candidates = new List<LoopLayout>();
        foreach (var loop in func.Loops)
        {
            if (TryCreateLoopLayout(func, loop, out var layout))
                candidates.Add(layout);
        }

        // Prefer outer loops so nested loops are emitted inside their parent body.
        candidates.Sort((a, b) =>
        {
            var length = (b.End - b.Start).CompareTo(a.End - a.Start);
            return length != 0 ? length : a.Start.CompareTo(b.Start);
        });

        var selected = new List<LoopLayout>();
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

    private static bool OverlapsPartially(LoopLayout a, LoopLayout b)
    {
        var disjoint = a.End < b.Start || b.End < a.Start;
        var contains = (a.Start <= b.Start && b.End <= a.End)
            || (b.Start <= a.Start && a.End <= b.End);

        return !disjoint && !contains;
    }

    /// <summary>
    /// Accepts reducible loops laid out in a contiguous block range with the header at one end.
    /// A canonical while must exit to the block immediately after the range; an infinite loop
    /// may have both header edges inside and explicit exits from the body. Exit-only blocks may
    /// sit inside the range as long as they cannot re-enter the loop.
    /// </summary>
    private static bool TryCreateLoopLayout(IR.Function func, Loop loop, out LoopLayout layout)
    {
        layout = null!;

        var blocks = func.Blocks;
        if (blocks.Count < 2 || !loop.Body.Contains(loop.Header))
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

        // Blocks that are not part of the natural loop may still sit between the loop blocks
        // when they are only reachable from inside the loop and lead out of it. Emitting such
        // exit regions inside the while keeps their labels and gotos valid.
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

        if (loop.Header.Terminator.Item1 is not CBranch branch
            || branch.TrueTarget == null
            || branch.FalseTarget == null)
            return false;

        var trueInside = body.Contains(branch.TrueTarget);
        var falseInside = body.Contains(branch.FalseTarget);
        if (!trueInside && !falseInside)
            return false;

        // Both header branches inside the loop describe an infinite loop whose exits are
        // explicit branches inside the body (while (1) ... break/continue).
        var infinite = trueInside && falseInside;

        if (!infinite)
        {
            var insideTarget = trueInside ? branch.TrueTarget : branch.FalseTarget;
            var outsideTarget = trueInside ? branch.FalseTarget : branch.TrueTarget;

            // The false path of the while must continue with the block right after the loop.
            if (end + 1 >= blocks.Count || outsideTarget != blocks[end + 1])
                return false;

            var firstBodyBlock = headerIndex == start ? blocks[start + 1] : blocks[start];
            if (insideTarget != firstBodyBlock)
                return false;
        }

        // When the loop has exactly one latch and that latch is the last body block, the
        // back edge can be represented by the natural fall-through at the end of the while.
        // The header instructions are then emitted again at the bottom to recompute the
        // condition for the next iteration.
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

        layout = new LoopLayout(
            start,
            end,
            loop.Header,
            !trueInside,
            infinite,
            implicitBackEdge
        );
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

    /// <summary>
    /// A block may be located between two loop blocks without belonging to the natural loop
    /// (for example the trampoline generated for a <c>break</c>). It can be emitted inside the
    /// while only when it is reached exclusively from the loop and leaves the loop again.
    /// </summary>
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

        // Exit regions must leave the loop: any edge back into the body would make the
        // supposed exit path part of the natural loop instead.
        return GetSuccessors(block).All(target => !body.Contains(target));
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

    private List<Node> BuildFunctionNodes(SymbolTable syms, IR.Function func)
    {
        var loopsByStart = SelectLoops(func).ToDictionary(loop => loop.Start);
        var nodes = new List<Node>();
        EmitRange(syms, func, 0, func.Blocks.Count - 1, loopsByStart, nodes, new HashSet<BasicBlock>(), null);
        return nodes;
    }

    private void EmitRange(
        SymbolTable syms,
        IR.Function func,
        int start,
        int end,
        IReadOnlyDictionary<int, LoopLayout> loopsByStart,
        List<Node> nodes,
        IReadOnlySet<BasicBlock> enclosingHeaders,
        BasicBlock? implicitBackEdge)
    {
        for (var blockIndex = start; blockIndex <= end;)
        {
            if (loopsByStart.TryGetValue(blockIndex, out var loop) && loop.End <= end)
            {
                EmitWhile(syms, func, loop, loopsByStart, nodes, enclosingHeaders);
                blockIndex = loop.End + 1;
                continue;
            }

            EmitBlock(syms, func, blockIndex, end, loopsByStart, nodes, enclosingHeaders, implicitBackEdge);
            blockIndex++;
        }
    }

    private void EmitWhile(
        SymbolTable syms,
        IR.Function func,
        LoopLayout loop,
        IReadOnlyDictionary<int, LoopLayout> loopsByStart,
        List<Node> nodes,
        IReadOnlySet<BasicBlock> enclosingHeaders)
    {
        var header = loop.Header;

        // Prefer a structured body for the common while (1) shape. Falling back to the
        // labeled form keeps the decompiler correct for CFGs that cannot be reduced to
        // if/else, break and a natural loop back edge.
        if (loop.Infinite
            && TryEmitStructuredInfiniteLoop(syms, func, loop, loopsByStart, out var structured))
        {
            nodes.Add(structured);
            return;
        }

        // The label is emitted before the loop so that back edges can re-enter it and
        // recompute the condition (or the header instructions for an infinite loop).
        nodes.Add(CreateLabel(syms, header));

        if (header.Terminator.Item1 is not CBranch branch)
            throw new InvalidOperationException("A while loop header must end with a conditional branch");

        var bodyNodes = new List<Node>();
        var bodyHeaders = new HashSet<BasicBlock>(enclosingHeaders) { header };

        if (loop.Infinite)
        {
            // Header variables must remain visible after the loop, so the header instructions
            // stay before the while. The header branch is emitted at the top of the body and
            // back edges jump to the header label, re-evaluating it on every iteration.
            nodes.AddRange(header.Instructions.Select(instr => Translate(syms, instr.Item1)));
            bodyNodes.Add(Translate(syms, branch));

            if (header == func.Blocks[loop.Start])
                EmitRange(syms, func, loop.Start + 1, loop.End, loopsByStart, bodyNodes, bodyHeaders, null);
            else
                EmitRange(syms, func, loop.Start, loop.End - 1, loopsByStart, bodyNodes, bodyHeaders, null);

            nodes.Add(new WhileStmt(null, new Block(syms, bodyNodes.ToImmutableArray())));
            return;
        }

        nodes.AddRange(header.Instructions.Select(instr => Translate(syms, instr.Item1)));

        Node condition = Translate(syms, branch.Cmp);
        if (loop.NegateCondition)
            condition = new LogicalNot(condition);

        if (header == func.Blocks[loop.Start])
            EmitRange(syms, func, loop.Start + 1, loop.End, loopsByStart, bodyNodes, bodyHeaders, loop.ImplicitBackEdge);
        else
            EmitRange(syms, func, loop.Start, loop.End - 1, loopsByStart, bodyNodes, bodyHeaders, loop.ImplicitBackEdge);

        // The implicit back edge falls through to the bottom of the body. Re-emit the header
        // instructions so the condition is recomputed before the next while check.
        if (loop.ImplicitBackEdge != null)
            bodyNodes.AddRange(header.Instructions.Select(instr => Translate(syms, instr.Item1)));

        nodes.Add(new WhileStmt(condition, new Block(syms, bodyNodes.ToImmutableArray())));
    }

    private bool TryEmitStructuredInfiniteLoop(
        SymbolTable syms,
        IR.Function func,
        LoopLayout loop,
        IReadOnlyDictionary<int, LoopLayout> loopsByStart,
        out WhileStmt? statement)
    {
        statement = null;

        if (!loop.Infinite
            || !ReferenceEquals(loop.Header, func.Blocks[loop.Start])
            || loop.ImplicitBackEdge is not { } latch
            || !ReferenceEquals(latch, func.Blocks[loop.End])
            || loop.Start + 1 > loop.End
            || loop.End + 1 >= func.Blocks.Count)
            return false;

        var header = loop.Header;
        if (header.Terminator.Item1 is not CBranch headerBranch
            || headerBranch.TrueTarget is null
            || headerBranch.FalseTarget is null)
            return false;

        var bodyEntry = func.Blocks[loop.Start + 1];
        bool bodyOnTrue;
        if (ReferenceEquals(headerBranch.TrueTarget, latch)
            && ReferenceEquals(headerBranch.FalseTarget, bodyEntry))
        {
            bodyOnTrue = false;
        }
        else if (ReferenceEquals(headerBranch.FalseTarget, latch)
            && ReferenceEquals(headerBranch.TrueTarget, bodyEntry))
        {
            bodyOnTrue = true;
        }
        else
        {
            return false;
        }

        if (latch.Terminator.Item1 is not Branch { BlockTarget: { } latchTarget }
            || !ReferenceEquals(latchTarget, header))
            return false;

        // The preheader must fall through to the loop: a goto to the header would need a label.
        if (loop.Start > 0)
        {
            var preheader = func.Blocks[loop.Start - 1];
            if (preheader.Terminator.Item1 is not Branch { BlockTarget: { } preheaderTarget }
                || !ReferenceEquals(preheaderTarget, header))
                return false;
        }

        var naturalLoop = func.Loops.FirstOrDefault(candidate =>
            ReferenceEquals(candidate.Header, loop.Header));
        if (naturalLoop is null)
            return false;

        var exitBlock = func.Blocks[loop.End + 1];
        var bodyBlocks = new HashSet<BasicBlock>();
        for (var i = loop.Start; i <= loop.End; i++)
            bodyBlocks.Add(func.Blocks[i]);

        // The structured emitter handles only a gapless body without nested loops.
        if (bodyBlocks.Count != naturalLoop.Body.Length)
            return false;

        foreach (var other in func.Loops)
        {
            if (ReferenceEquals(other, naturalLoop))
                continue;

            if (other.Body.Any(bodyBlocks.Contains))
                return false;
        }

        // Every outside edge becomes a break, so all of them must leave through the same
        // block immediately after the loop.
        for (var i = loop.Start + 1; i <= loop.End; i++)
        {
            foreach (var target in GetSuccessors(func.Blocks[i]))
            {
                if (ReferenceEquals(target, header) || bodyBlocks.Contains(target))
                    continue;

                if (!ReferenceEquals(target, exitBlock))
                    return false;
            }
        }

        var loopSyms = new SymbolTable(syms);
        var bodyNodes = new List<Node>();
        bodyNodes.AddRange(header.Instructions.Select(instr => Translate(loopSyms, instr.Item1)));

        var allowed = new HashSet<BasicBlock>();
        for (var i = loop.Start + 1; i < loop.End; i++)
            allowed.Add(func.Blocks[i]);

        var branchNodes = new List<Node>();
        if (!TryEmitStructuredPath(
                loopSyms,
                func,
                bodyEntry,
                latch,
                exitBlock,
                allowed,
                new HashSet<BasicBlock>(),
                branchNodes,
                loopsByStart))
            return false;

        Node condition = Translate(loopSyms, headerBranch.Cmp);
        if (!bodyOnTrue)
            condition = new LogicalNot(condition);

        bodyNodes.Add(new IfStmt(
            condition,
            new Block(loopSyms, branchNodes.ToImmutableArray()),
            null));
        bodyNodes.AddRange(latch.Instructions.Select(instr => Translate(loopSyms, instr.Item1)));

        statement = new WhileStmt(null, new Block(loopSyms, bodyNodes.ToImmutableArray()));
        return true;
    }

    private bool TryEmitStructuredPath(
        SymbolTable syms,
        IR.Function func,
        BasicBlock current,
        BasicBlock stop,
        BasicBlock exitBlock,
        HashSet<BasicBlock> allowed,
        HashSet<BasicBlock> path,
        List<Node> nodes,
        IReadOnlyDictionary<int, LoopLayout> loopsByStart)
    {
        if (ReferenceEquals(current, stop))
            return true;

        if (!allowed.Contains(current) || !path.Add(current))
            return false;

        var blockIndex = func.Blocks.IndexOf(current);
        if (blockIndex < 0 || loopsByStart.ContainsKey(blockIndex))
        {
            path.Remove(current);
            return false;
        }

        var firstNode = nodes.Count;
        nodes.AddRange(current.Instructions.Select(instr => Translate(syms, instr.Item1)));

        var success = current.Terminator.Item1 switch
        {
            Branch branch => TryEmitStructuredBranch(
                syms,
                func,
                blockIndex,
                branch,
                stop,
                exitBlock,
                allowed,
                path,
                nodes,
                loopsByStart),
            CBranch branch => TryEmitStructuredCBranch(
                syms,
                func,
                blockIndex,
                branch,
                stop,
                exitBlock,
                allowed,
                path,
                nodes,
                loopsByStart),
            _ => false,
        };

        if (!success)
        {
            nodes.RemoveRange(firstNode, nodes.Count - firstNode);
            path.Remove(current);
            return false;
        }

        path.Remove(current);
        return true;
    }

    private bool TryEmitStructuredBranch(
        SymbolTable syms,
        IR.Function func,
        int blockIndex,
        Branch branch,
        BasicBlock stop,
        BasicBlock exitBlock,
        HashSet<BasicBlock> allowed,
        HashSet<BasicBlock> path,
        List<Node> nodes,
        IReadOnlyDictionary<int, LoopLayout> loopsByStart)
    {
        if (branch.BlockTarget is not { } target)
            return false;

        if (ReferenceEquals(target, stop))
            return true;

        if (ReferenceEquals(target, exitBlock))
        {
            nodes.Add(new BreakStmt());
            return true;
        }

        if (!allowed.Contains(target)
            || blockIndex + 1 >= func.Blocks.Count
            || !ReferenceEquals(target, func.Blocks[blockIndex + 1]))
            return false;

        return TryEmitStructuredPath(
            syms,
            func,
            target,
            stop,
            exitBlock,
            allowed,
            path,
            nodes,
            loopsByStart);
    }

    private bool TryEmitStructuredCBranch(
        SymbolTable syms,
        IR.Function func,
        int blockIndex,
        CBranch branch,
        BasicBlock stop,
        BasicBlock exitBlock,
        HashSet<BasicBlock> allowed,
        HashSet<BasicBlock> path,
        List<Node> nodes,
        IReadOnlyDictionary<int, LoopLayout> loopsByStart)
    {
        if (branch.TrueTarget is not { } trueTarget
            || branch.FalseTarget is not { } falseTarget)
            return false;

        Node condition = Translate(syms, branch.Cmp);

        var trueIsStop = ReferenceEquals(trueTarget, stop);
        var falseIsStop = ReferenceEquals(falseTarget, stop);
        var trueIsExit = ReferenceEquals(trueTarget, exitBlock);
        var falseIsExit = ReferenceEquals(falseTarget, exitBlock);

        if (trueIsStop && falseIsExit)
        {
            nodes.Add(new IfStmt(
                new LogicalNot(condition),
                new BreakStmt(),
                null));
            return true;
        }

        if (trueIsExit && falseIsStop)
        {
            nodes.Add(new IfStmt(
                condition,
                new BreakStmt(),
                null));
            return true;
        }

        if (trueIsStop)
        {
            return EmitConditionalPath(
                syms,
                func,
                new LogicalNot(condition),
                falseTarget,
                stop,
                exitBlock,
                allowed,
                path,
                nodes,
                loopsByStart);
        }

        if (falseIsStop)
        {
            return EmitConditionalPath(
                syms,
                func,
                condition,
                trueTarget,
                stop,
                exitBlock,
                allowed,
                path,
                nodes,
                loopsByStart);
        }

        if (trueIsExit)
        {
            nodes.Add(new IfStmt(
                condition,
                new BreakStmt(),
                null));
            return TryEmitStructuredPath(
                syms,
                func,
                falseTarget,
                stop,
                exitBlock,
                allowed,
                path,
                nodes,
                loopsByStart);
        }

        if (falseIsExit)
        {
            nodes.Add(new IfStmt(
                new LogicalNot(condition),
                new BreakStmt(),
                null));
            return TryEmitStructuredPath(
                syms,
                func,
                trueTarget,
                stop,
                exitBlock,
                allowed,
                path,
                nodes,
                loopsByStart);
        }

        // A branch to the physically next block is a fall-through. When the other branch
        // joins that block after a short path, emit the path as an if-then instead of gotos.
        if (blockIndex + 1 < func.Blocks.Count
            && ReferenceEquals(falseTarget, func.Blocks[blockIndex + 1])
            && allowed.Contains(trueTarget))
        {
            return EmitConditionalPath(
                    syms,
                    func,
                    new LogicalNot(condition),
                    falseTarget,
                    trueTarget,
                    exitBlock,
                    allowed,
                    path,
                    nodes,
                    loopsByStart)
                && TryEmitStructuredPath(
                    syms,
                    func,
                    trueTarget,
                    stop,
                    exitBlock,
                    allowed,
                    path,
                    nodes,
                    loopsByStart);
        }

        if (blockIndex + 1 < func.Blocks.Count
            && ReferenceEquals(trueTarget, func.Blocks[blockIndex + 1])
            && allowed.Contains(falseTarget))
        {
            return EmitConditionalPath(
                    syms,
                    func,
                    condition,
                    trueTarget,
                    falseTarget,
                    exitBlock,
                    allowed,
                    path,
                    nodes,
                    loopsByStart)
                && TryEmitStructuredPath(
                    syms,
                    func,
                    falseTarget,
                    stop,
                    exitBlock,
                    allowed,
                    path,
                    nodes,
                    loopsByStart);
        }

        return false;
    }

    private bool EmitConditionalPath(
        SymbolTable syms,
        IR.Function func,
        Node condition,
        BasicBlock target,
        BasicBlock stop,
        BasicBlock exitBlock,
        HashSet<BasicBlock> allowed,
        HashSet<BasicBlock> path,
        List<Node> nodes,
        IReadOnlyDictionary<int, LoopLayout> loopsByStart)
    {
        var branchNodes = new List<Node>();
        if (!TryEmitStructuredPath(
                syms,
                func,
                target,
                stop,
                exitBlock,
                allowed,
                path,
                branchNodes,
                loopsByStart))
            return false;

        nodes.Add(new IfStmt(
            condition,
            new Block(syms, branchNodes.ToImmutableArray()),
            null));
        return true;
    }

    private void EmitBlock(
        SymbolTable syms,
        IR.Function func,
        int blockIndex,
        int rangeEnd,
        IReadOnlyDictionary<int, LoopLayout> loopsByStart,
        List<Node> nodes,
        IReadOnlySet<BasicBlock> enclosingHeaders,
        BasicBlock? implicitBackEdge)
    {
        var block = func.Blocks[blockIndex];
        nodes.Add(CreateLabel(syms, block));
        nodes.AddRange(block.Instructions.Select(instr => Translate(syms, instr.Item1)));

        // The latch of a natural while falls through to the repeated header instructions at
        // the end of the body instead of jumping back explicitly.
        if (ReferenceEquals(block, implicitBackEdge))
            return;

        if (block.Terminator.Item1 is Branch { BlockTarget: { } target })
        {
            // A branch is only a fall-through when its target is the next block emitted in
            // this range. At the end of a loop body the physical next block is outside the
            // while, so the branch must stay explicit or the loop would run again.
            var isFallThrough = blockIndex + 1 <= rangeEnd
                && ReferenceEquals(target, func.Blocks[blockIndex + 1]);

            // The preheader of a loop whose header is the last block of the loop can jump
            // directly to the header label. Since the while is emitted right after the
            // preheader, that jump is just a fall-through as well.
            var entersLoopByFallthrough = !isFallThrough
                && blockIndex + 1 <= rangeEnd
                && loopsByStart.TryGetValue(blockIndex + 1, out var nextLoop)
                && ReferenceEquals(nextLoop.Header, target);

            // A branch back to the header of an enclosing loop must stay explicit: the label
            // before the while has to be reached so that the condition is evaluated again.
            if ((isFallThrough || entersLoopByFallthrough) && !enclosingHeaders.Contains(target))
                return;
        }

        nodes.Add(Translate(syms, block.Terminator.Item1));
    }

    private void BuildFunc(IR.Function func)
    {
        SymbolTable syms = new(_rootSyms);
        foreach (var param in func.Parameters)
            syms.Add(new Symbol(SymbolKind.FunctionParam, param.Item2, param.Item1));

        var nodes = BuildFunctionNodes(syms, func);
        var body = new Block(syms, nodes.ToImmutableArray());

        var references = CollectLabelReferences(body);
        body = StructureBlock(body, syms, references, true);

        references = CollectLabelReferences(body);
        body = (Block)RemoveUnreferencedLabels(body, references.Keys.ToHashSet());

        _rootNodes.Add(
            new Function(
                _rootSyms.Get(func.Name)!,
                func.Parameters,
                func.CallConv!,
                body
            )
        );
    }

    private static Dictionary<Symbol, int> CollectLabelReferences(Node node)
    {
        var references = new Dictionary<Symbol, int>();

        void Add(Symbol symbol)
            => references[symbol] = references.GetValueOrDefault(symbol) + 1;

        void VisitBranch(Node? branch)
        {
            if (branch is Identifier identifier && identifier.Symbol.Kind == SymbolKind.Label)
                Add(identifier.Symbol);
            else if (branch != null)
                Visit(branch);
        }

        void Visit(Node? current)
        {
            switch (current)
            {
                case null:
                    return;

                case Goto { Node: Identifier identifier } when identifier.Symbol.Kind == SymbolKind.Label:
                    Add(identifier.Symbol);
                    return;

                case Goto @goto:
                    Visit(@goto.Node);
                    return;

                case IfStmt ifStmt:
                    VisitBranch(ifStmt.True);
                    VisitBranch(ifStmt.False);
                    return;

                case Block block:
                    foreach (var child in block.Nodes)
                        Visit(child);
                    return;

                case WhileStmt whileStmt:
                    Visit(whileStmt.Body);
                    return;
            }
        }

        Visit(node);
        return references;
    }

    private static Block StructureBlock(
        Block block,
        SymbolTable syms,
        Dictionary<Symbol, int> references,
        bool allowDiamondInlining)
    {
        var nodes = block.Nodes.ToList();

        for (var i = 0; i < nodes.Count; i++)
        {
            nodes[i] = nodes[i] switch
            {
                IfStmt ifStmt => ifStmt with
                {
                    True = ReplaceChild(ifStmt.True, syms, references, allowDiamondInlining),
                    False = ifStmt.False == null
                        ? null
                        : ReplaceChild(ifStmt.False, syms, references, allowDiamondInlining),
                },
                WhileStmt whileStmt => whileStmt with
                {
                    Body = StructureBlock(whileStmt.Body, syms, references, false),
                },
                _ => nodes[i],
            };
        }

        if (!allowDiamondInlining)
        {
            SimplifyTerminalIfs(nodes);
            return new Block(block.SymbolTable, nodes.ToImmutableArray());
        }

        var changed = true;
        while (changed)
        {
            changed = false;
            for (var i = 0; i < nodes.Count; i++)
            {
                if (!TryInlineGotoDiamond(nodes, i, syms, references))
                    continue;

                changed = true;
                break;
            }
        }

        SimplifyTerminalIfs(nodes);
        return new Block(block.SymbolTable, nodes.ToImmutableArray());
    }

    private static void SimplifyTerminalIfs(List<Node> nodes)
    {
        var changed = true;
        while (changed)
        {
            changed = false;
            for (var i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] is not IfStmt ifStmt
                    || ifStmt.False == null
                    || !TryGetReturn(ifStmt.True, out var terminal)
                    || !EndsControlFlow(ifStmt.False))
                    continue;

                // if (cond) return; else X;  ->  if (!cond) X; return;
                nodes[i] = new IfStmt(new LogicalNot(ifStmt.Condition), ifStmt.False, null);
                nodes.Insert(i + 1, terminal);
                changed = true;
                break;
            }
        }
    }

    private static bool TryGetReturn(Node node, out Return terminal)
    {
        switch (node)
        {
            case Return @return:
                terminal = @return;
                return true;

            case Block { Nodes.Length: 1 } block when block.Nodes[0] is Return @return:
                terminal = @return;
                return true;

            default:
                terminal = null!;
                return false;
        }
    }

    private static bool EndsControlFlow(Node node)
    {
        switch (node)
        {
            case Block block:
                return EndsControlFlow(block.Nodes);

            case Identifier identifier:
                return identifier.Symbol.Kind == SymbolKind.Label;

            case Return or Unreachable or Goto or BreakStmt:
                return true;

            case CallFunction call:
                return IsNoReturnCall(call.Symbol?.Name);

            case IfStmt ifStmt:
                return EndsControlFlow(ifStmt.True)
                    && ifStmt.False != null
                    && EndsControlFlow(ifStmt.False);

            default:
                return false;
        }
    }

    private static Node ReplaceChild(
        Node node,
        SymbolTable syms,
        Dictionary<Symbol, int> references,
        bool allowDiamondInlining)
        => node is Block block
            ? StructureBlock(block, syms, references, allowDiamondInlining)
            : node;

    private static bool TryInlineGotoDiamond(
        List<Node> nodes,
        int ifIndex,
        SymbolTable syms,
        Dictionary<Symbol, int> references)
    {
        if (nodes[ifIndex] is not IfStmt ifStmt
            || ifStmt.True is not Identifier trueIdentifier
            || ifStmt.False is not Identifier falseIdentifier
            || trueIdentifier.Symbol.Kind != SymbolKind.Label
            || falseIdentifier.Symbol.Kind != SymbolKind.Label)
            return false;

        if (references.GetValueOrDefault(trueIdentifier.Symbol) != 1
            || references.GetValueOrDefault(falseIdentifier.Symbol) != 1)
            return false;

        var trueLabelIndex = -1;
        var falseLabelIndex = -1;
        for (var i = ifIndex + 1; i < nodes.Count; i++)
        {
            if (nodes[i] is not Label label)
                continue;

            if (label.Symbol == trueIdentifier.Symbol)
                trueLabelIndex = i;
            if (label.Symbol == falseIdentifier.Symbol)
                falseLabelIndex = i;
        }

        if (trueLabelIndex < 0 || falseLabelIndex < 0)
            return false;

        if (falseLabelIndex == ifIndex + 1 && trueLabelIndex > falseLabelIndex)
        {
            var falseNodes = nodes.GetRange(
                falseLabelIndex + 1,
                trueLabelIndex - falseLabelIndex - 1);
            if (!EndsControlFlow(falseNodes) || ContainsLabel(falseNodes))
                return false;

            var trueEnd = NextLabelIndex(nodes, trueLabelIndex);
            var trueNodes = nodes.GetRange(
                trueLabelIndex + 1,
                trueEnd - trueLabelIndex - 1);
            if (ContainsLabel(trueNodes))
                return false;

            var replacement = new IfStmt(
                ifStmt.Condition,
                new Block(syms, trueNodes.ToImmutableArray()),
                new Block(syms, falseNodes.ToImmutableArray()));

            nodes.RemoveRange(ifIndex, trueEnd - ifIndex);
            nodes.Insert(ifIndex, replacement);
            return true;
        }

        if (trueLabelIndex == ifIndex + 1 && falseLabelIndex > trueLabelIndex)
        {
            var trueNodes = nodes.GetRange(
                trueLabelIndex + 1,
                falseLabelIndex - trueLabelIndex - 1);
            if (!EndsControlFlow(trueNodes) || ContainsLabel(trueNodes))
                return false;

            var falseEnd = NextLabelIndex(nodes, falseLabelIndex);
            var falseNodes = nodes.GetRange(
                falseLabelIndex + 1,
                falseEnd - falseLabelIndex - 1);
            if (ContainsLabel(falseNodes))
                return false;

            var replacement = new IfStmt(
                ifStmt.Condition,
                new Block(syms, trueNodes.ToImmutableArray()),
                new Block(syms, falseNodes.ToImmutableArray()));

            nodes.RemoveRange(ifIndex, falseEnd - ifIndex);
            nodes.Insert(ifIndex, replacement);
            return true;
        }

        return false;
    }

    private static int NextLabelIndex(List<Node> nodes, int labelIndex)
    {
        for (var i = labelIndex + 1; i < nodes.Count; i++)
        {
            if (nodes[i] is Label)
                return i;
        }

        return nodes.Count;
    }

    private static bool ContainsLabel(IEnumerable<Node> nodes)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case Label:
                    return true;

                case Block block when ContainsLabel(block.Nodes):
                    return true;

                case IfStmt ifStmt:
                    if (ContainsLabel([ifStmt.True]))
                        return true;
                    if (ifStmt.False != null && ContainsLabel([ifStmt.False]))
                        return true;
                    break;

                case WhileStmt whileStmt when ContainsLabel(whileStmt.Body.Nodes):
                    return true;
            }
        }

        return false;
    }

    private static bool EndsControlFlow(IReadOnlyList<Node> nodes)
    {
        if (nodes.Count == 0)
            return false;

        return nodes[^1] switch
        {
            Return or Unreachable or Goto or BreakStmt => true,
            CallFunction call => IsNoReturnCall(call.Symbol?.Name),
            _ => false,
        };
    }

    private static bool IsNoReturnCall(string? name)
        => name is "__stack_chk_fail" or "abort" or "exit" or "_exit" or "__assert_fail";

    private static Node RemoveUnreferencedLabels(Node node, HashSet<Symbol> referenced)
    {
        switch (node)
        {
            case Block block:
                {
                    var nodes = new List<Node>();
                    foreach (var child in block.Nodes)
                    {
                        if (child is Label label && !referenced.Contains(label.Symbol))
                            continue;

                        nodes.Add(RemoveUnreferencedLabels(child, referenced));
                    }

                    return new Block(block.SymbolTable, nodes.ToImmutableArray());
                }

            case IfStmt ifStmt:
                return ifStmt with
                {
                    True = RemoveUnreferencedLabels(ifStmt.True, referenced),
                    False = ifStmt.False == null
                        ? null
                        : RemoveUnreferencedLabels(ifStmt.False, referenced),
                };

            case WhileStmt whileStmt:
                return whileStmt with
                {
                    Body = (Block)RemoveUnreferencedLabels(whileStmt.Body, referenced),
                };

            default:
                return node;
        }
    }

    public AST Build()
    {
        foreach (var func in Mod.Functions)
            _rootSyms.Add(new Symbol(SymbolKind.Function, func.Name, func.Type));

        foreach (var func in Mod.Functions)
            BuildFunc(func);

        return new AST(_rootSyms)
        {
            RootNodes = _rootNodes
        };
    }
}
