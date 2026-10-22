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
    /// Accepts only loops laid out as a contiguous block range with the header at one end, the
    /// condition exiting to the block immediately after the range, and the body entry being the
    /// first body block. This is the shape of a reducible, structured loop.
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
        // when they are only reachable from inside the loop and immediately leave it again.
        // Emitting such exit trampolines inside the while keeps their labels and gotos valid.
        for (var i = start; i <= end; i++)
        {
            if (body.Contains(blocks[i]))
                continue;

            if (!IsExitTrampoline(func, blocks[i], body))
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
        if (trueInside == falseInside)
            return false;

        var insideTarget = trueInside ? branch.TrueTarget : branch.FalseTarget;
        var outsideTarget = trueInside ? branch.FalseTarget : branch.TrueTarget;

        // The false path of the while must continue with the block right after the loop.
        if (end + 1 >= blocks.Count || outsideTarget != blocks[end + 1])
            return false;

        var firstBodyBlock = headerIndex == start ? blocks[start + 1] : blocks[start];
        if (insideTarget != firstBodyBlock)
            return false;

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
    private static bool IsExitTrampoline(IR.Function func, BasicBlock block, HashSet<BasicBlock> body)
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
                if (!body.Contains(candidate))
                    return false;
            }
        }

        if (!hasPredecessor)
            return false;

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

            EmitBlock(syms, func, blockIndex, loopsByStart, nodes, enclosingHeaders, implicitBackEdge);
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

        // The label is emitted before the condition instructions so that back edges can
        // re-enter the loop and recompute the condition on every iteration.
        nodes.Add(CreateLabel(syms, header));
        nodes.AddRange(header.Instructions.Select(instr => Translate(syms, instr.Item1)));

        if (header.Terminator.Item1 is not CBranch branch)
            throw new InvalidOperationException("A while loop header must end with a conditional branch");

        Node condition = Translate(syms, branch.Cmp);
        if (loop.NegateCondition)
            condition = new LogicalNot(condition);

        var bodyNodes = new List<Node>();
        var bodyHeaders = new HashSet<BasicBlock>(enclosingHeaders) { header };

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

    private void EmitBlock(
        SymbolTable syms,
        IR.Function func,
        int blockIndex,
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
            var isFallThrough = blockIndex + 1 < func.Blocks.Count
                && ReferenceEquals(target, func.Blocks[blockIndex + 1]);

            // The preheader of a loop whose header is the last block of the loop can jump
            // directly to the header label. Since the while is emitted right after the
            // preheader, that jump is just a fall-through as well.
            var entersLoopByFallthrough = !isFallThrough
                && blockIndex + 1 < func.Blocks.Count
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

        _rootNodes.Add(
            new Function(
                _rootSyms.Get(func.Name)!,
                func.Parameters,
                func.CallConv!,
                new Block(syms, nodes.ToImmutableArray())
            )
        );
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
