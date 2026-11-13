using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RevZ.Core.IR;

namespace RevZ.Core.AST;

public class AstBuilder(Module mod, Func<ulong, string?>? resolveString = null)
{
    private readonly SymbolTable _rootSyms = new(null);
    private readonly List<Node> _rootNodes = [];

    private sealed record LoopLayout(int Start, int End, BasicBlock Header, bool NegateCondition, bool Infinite, 
        BasicBlock? ImplicitBackEdge, BasicBlock? ExitBlock);

    private Node Translate(SymbolTable symbolTable, OperatorTarget target)
    {
        return target switch
        {
            TargetAbsolute t => new MemAddressNode(Translate(symbolTable, t.Value)),
            TargetRegister t => Translate(symbolTable, t.Value),
            TargetMemAddress t => new MemAddressNode(Translate(symbolTable, t.Address)),

            _ => throw new Exception("unreachable"),
        };
    }

    private Node Translate(SymbolTable symbolTable, Value val)
    {
        switch (val)
        {
            case InlineLoadValue v:
                {
                    var address = Translate(symbolTable, v.Address);
                    return address is SegmentMemoryNode
                        ? address
                        : StackSlotNode.IsAddress(address)
                        ? new StackSlotNode(address)
                        : new MemAddressNode(address);
                }
            case InlineCallValue v:
                var call = v.Call;
                var arguments = call.Arguments
                    .Select(argument => TranslateArgument(symbolTable, argument))
                    .ToImmutableArray();
                return call.FunctionTarget != null
                    ? new CallFunctionNode(symbolTable.Get(call.FunctionTarget.Name), null, arguments)
                    : new CallFunctionNode(null, Translate(symbolTable, call.Target), arguments);

            case Const v:
                switch (v.Type)
                {
                    case IntType { Size: TypeInfo.Bit8, Signed: false }:
                        return new CharLiteral((byte)v.Immediate);
                    case IntType:
                        return new NumberLiteral(v.Immediate);
                }

                goto default;

            case SegmentMemoryAddress v:
                return new SegmentMemoryNode(new NumberLiteral(v.Displacement), v.Segment);

            case InitialRegisterValue v:
                {
                    // TODO: search for function params
                    var sym = symbolTable.Get(v.ToString());
                    if (sym != null)
                    {
                        return new IdentifierNode(sym);
                    }

                    sym = new Symbol(SymbolKind.Variable, v.ToString(), v.Type);
                    symbolTable.Add(sym);
                    return new IdentifierNode(sym);
                }

            case NamedValue v:
                {
                    var sym = symbolTable.Get(v.ToString());
                    if (sym != null)
                        return new IdentifierNode(sym);

                    // Values coming from an SSA back-edge (in particular memory
                    // temporaries) can be encountered while emitting a structured
                    // loop before the block that first assigns them.  Treat the
                    // value like an initial register and install it in the current
                    // scope so translation remains order-independent.
                    sym = new Symbol(SymbolKind.Variable, v.ToString(), v.Type);
                    symbolTable.Add(sym);
                    return new IdentifierNode(sym);
                }

            default:
                throw new NotImplementedException($"{val.GetType().Name}: {val}");
        }
    }

    private Node TranslateArgument(SymbolTable syms, Value argument)
    {
        if (argument is Const { Immediate: >= 0 } constant
            && resolveString?.Invoke((ulong)constant.Immediate) is { } text)
        {
            return new StringLiteral(text);
        }

        return Translate(syms, argument);
    }

    private Node Translate(SymbolTable symbolTable, Instruction instr)
    {
        switch (instr)
        {
            case Copy v:
                {
                    var val = Translate(symbolTable, v.Src);
                    var sym = symbolTable.Get(v.Result.ToString());

                    if (sym != null)
                    {
                        return new AssignNode(Translate(symbolTable, v.Result), val);
                    }

                    sym = new(SymbolKind.Variable, v.Result.ToString(), v.Result.Type);
                    symbolTable.Add(sym);

                    // Phi copies may define the same symbol in several predecessors.
                    return new VarDeclNode(sym, false, val);

                }
            case Load v:
                {
                    var address = Translate(symbolTable, v.Address);
                    Node loaded = address is SegmentMemoryNode
                        ? address
                        : StackSlotNode.IsAddress(address)
                        ? new StackSlotNode(address)
                        : new MemAddressNode(address);
                    var sym = symbolTable.Get(v.Result.ToString());
                    if (sym != null)
                    {
                        return new AssignNode(
                            Translate(symbolTable, v.Result),
                            loaded);
                    }

                    sym = new Symbol(SymbolKind.Variable, v.Result.ToString(), v.Result.Type);
                    symbolTable.Add(sym);
                    return new VarDeclNode(
                        sym,
                        false,
                        loaded);
                }
            case Store v:
                {
                    var address = Translate(symbolTable, v.Address);
                    Node destination = address is SegmentMemoryNode
                        ? address
                        : StackSlotNode.IsAddress(address)
                        ? new StackSlotNode(address)
                        : new MemAddressNode(address);
                    return new AssignNode(destination, Translate(symbolTable, v.Data));
                }
            case Comparison v:
                {
                    var condition = new ConditionNode(
                        v.Op,
                        Translate(symbolTable, v.Lhs),
                        Translate(symbolTable, v.Rhs)
                    );

                    var sym = symbolTable.Get(v.Result.ToString());
                    if (sym != null)
                        return new AssignNode(new IdentifierNode(sym), condition);

                    sym = new(SymbolKind.Variable, v.Result.ToString(), v.Result.Type);
                    symbolTable.Add(sym);

                    // Comparisons are re-evaluated by the loop tail.
                    return new VarDeclNode(sym, false, condition);
                }
            case Call v:
                {
                    var arguments = v.Arguments
                        .Select(argument => TranslateArgument(symbolTable, argument))
                        .ToImmutableArray();

                    Symbol? result = null;
                    // If the result isn't used, don't print it
                    if (v.Result is NamedValue value && value.UsedBy.Count > 0)
                    {
                        result = symbolTable.GetOrAdd(new Symbol(
                            SymbolKind.Variable,
                            value.ToString(),
                            value.Type));
                    }

                    if (v.FunctionTarget != null)
                        return new CallFunctionNode(symbolTable.Get(v.FunctionTarget.Name), null, arguments, result);

                    return new CallFunctionNode(null, Translate(symbolTable, v.Target), arguments, result);
                }
            case IR.BinaryOperation v:
                {
                    var sym = symbolTable.Get(v.Result.ToString());
                    var node = new BinaryOperationNode(
                            v.Op,
                            Translate(symbolTable, v.Lhs),
                            Translate(symbolTable, v.Rhs)
                        );

                    if (sym != null)
                    {
                        return new AssignNode(new IdentifierNode(sym), node);
                    }

                    sym = new(SymbolKind.Variable, v.Result.ToString(), v.Result.Type);
                    symbolTable.Add(sym);
                    return new VarDeclNode(sym, /*TODO:*/ false, node);
                }
            case ZeroExtend v:
                return TranslateValueAssignment(symbolTable, v.Result, v.Int);
            case SignExtend v:
                return TranslateValueAssignment(symbolTable, v.Result, v.Int);
            case Branch v:
                {
                    Node node;
                    if (v.BlockTarget != null)
                        node = new IdentifierNode(symbolTable.GetOrAdd(new Symbol(SymbolKind.Label, v.BlockTarget.GetLabel(), new VoidType())));
                    else
                        node = Translate(symbolTable, v.Target);

                    return new GotoNode(node);
                }
            case CBranch v:
                {
                    Node trueNode;
                    if (v.TrueTarget != null)
                        trueNode = new IdentifierNode(symbolTable.GetOrAdd(new Symbol(SymbolKind.Label, v.TrueTarget.GetLabel(), new VoidType())));
                    else
                        trueNode = new GotoNode(Translate(symbolTable, v.Target));

                    Node? falseNode;
                    if (v.FalseTarget != null)
                        falseNode = new IdentifierNode(symbolTable.GetOrAdd(new Symbol(SymbolKind.Label, v.FalseTarget.GetLabel(), new VoidType())));
                    else
                        falseNode = null;

                    return new IfStmtNode(
                        Translate(symbolTable, v.Cmp),
                        trueNode,
                        falseNode
                    );
                }

            case IR.Return:
                return new ReturnNode(null);

            case IR.Unreachable:
                return new UnreachableNode();

            default:
                throw new NotImplementedException($"{instr.GetType().Name}: {instr}");
        }
    }

    private Node TranslateValueAssignment(SymbolTable syms, NamedValue result, Value source)
    {
        var value = Translate(syms, source);
        var symbol = syms.Get(result.ToString());
        if (symbol is not null)
            return new AssignNode(new IdentifierNode(symbol), value);

        symbol = new Symbol(SymbolKind.Variable, result.ToString(), result.Type);
        syms.Add(symbol);
        return new VarDeclNode(symbol, false, value);
    }

    private static LabelNode CreateLabel(SymbolTable syms, BasicBlock block)
        => new(syms.GetOrAdd(new Symbol(SymbolKind.Label, block.GetLabel(), new VoidType())));

    private List<LoopLayout> SelectLoops(IR.Function func)
    {
        var candidates = new List<LoopLayout>();
        foreach (var loop in func.Loops)
        {
            if (TryCreateLoopLayout(func, loop, out var layout))
                candidates.Add(layout);
        }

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

        layout = new LoopLayout(
            start,
            end,
            loop.Header,
            !trueInside,
            infinite,
            implicitBackEdge,
            exitBlock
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

        // Structured form is preferred; the labeled fallback keeps irreducible CFGs correct.
        if (loop.Infinite
            && TryEmitStructuredInfiniteLoop(syms, func, loop, loopsByStart, out var structured)
            && structured != null)
        {
            nodes.Add(structured);
            return;
        }

        nodes.Add(CreateLabel(syms, header));

        if (header.Terminator.Item1 is not CBranch branch)
            throw new InvalidOperationException("A while loop header must end with a conditional branch");

        var bodyNodes = new List<Node>();
        var bodyHeaders = new HashSet<BasicBlock>(enclosingHeaders) { header };

        if (loop.Infinite)
        {
            // Header instructions stay before the while so their symbols remain visible.
            nodes.AddRange(header.Instructions.Select(instr => Translate(syms, instr.Item1)));
            bodyNodes.Add(Translate(syms, branch));

            if (header == func.Blocks[loop.Start])
            EmitLoopRange(syms, func, loop, loop.Start + 1, loop.End, loopsByStart, bodyNodes, bodyHeaders, null);
            else
                EmitLoopRange(syms, func, loop, loop.Start, loop.End - 1, loopsByStart, bodyNodes, bodyHeaders, null);

            nodes.Add(new WhileStmtNode(null, new BlockNode(syms, bodyNodes.ToImmutableArray())));
            return;
        }

        Node condition = Translate(syms, branch.Cmp);
        if (loop.NegateCondition)
            condition = new LogicalNotNode(condition);

        // Keep a side-effecting entry header inside the loop and model its exit as break.
        if (loop.ExitBlock != null
            && header == func.Blocks[loop.Start]
            && header.Instructions.Count > 0)
        {
            bodyNodes.AddRange(header.Instructions.Select(instr => Translate(syms, instr.Item1)));
            VarDeclNode? loopInitializer = null;
            if (loop.Start == loop.End)
                loopInitializer = AddSelfLoopCarriedUpdate(bodyNodes);
            bodyNodes.Add(new IfStmtNode(new LogicalNotNode(condition), new BreakStmtNode(), null));

            EmitLoopRange(syms, func, loop, loop.Start + 1, loop.End, loopsByStart, bodyNodes, bodyHeaders, loop.ImplicitBackEdge);
            if (loopInitializer != null)
                nodes.Add(loopInitializer);
            nodes.Add(new WhileStmtNode(null, new BlockNode(syms, bodyNodes.ToImmutableArray())));

            var exitIndex = func.Blocks.IndexOf(loop.ExitBlock);
            if (exitIndex > loop.Start && exitIndex <= loop.End)
                EmitBlock(syms, func, exitIndex, exitIndex, loopsByStart, nodes, enclosingHeaders, null);
            return;
        }

        nodes.AddRange(header.Instructions.Select(instr => Translate(syms, instr.Item1)));

        if (header == func.Blocks[loop.Start])
            EmitLoopRange(syms, func, loop, loop.Start + 1, loop.End, loopsByStart, bodyNodes, bodyHeaders, loop.ImplicitBackEdge);
        else
            EmitLoopRange(syms, func, loop, loop.Start, loop.End - 1, loopsByStart, bodyNodes, bodyHeaders, loop.ImplicitBackEdge);

        // Re-evaluate the header at the end of the body.
        if (loop.ImplicitBackEdge != null)
            bodyNodes.AddRange(header.Instructions.Select(instr => Translate(syms, instr.Item1)));

        nodes.Add(new WhileStmtNode(condition, new BlockNode(syms, bodyNodes.ToImmutableArray())));

        if (loop.ExitBlock is { } exitBlock)
        {
            var exitIndex = func.Blocks.IndexOf(exitBlock);
            if (exitIndex > loop.Start && exitIndex <= loop.End)
                EmitBlock(syms, func, exitIndex, exitIndex, loopsByStart, nodes, enclosingHeaders, null);
        }
    }

    private static VarDeclNode? AddSelfLoopCarriedUpdate(List<Node> nodes)
    {
        var condition = nodes
            .Select(node => node switch
            {
                VarDeclNode declaration => declaration.Value,
                AssignNode { Rhs: var rhs } => rhs,
                _ => null,
            })
            .OfType<ConditionNode>()
            .LastOrDefault();
        if (condition == null)
            return null;

        VarDeclNode? initializer = null;
        foreach (var declaration in nodes.OfType<VarDeclNode>())
        {
            if (declaration.Value is not BinaryOperationNode
                {
                    Op: IR.BinaryOperation.Operator.Add or IR.BinaryOperation.Operator.Sub,
                    Lhs: IdentifierNode { Symbol: var baseSymbol },
                    Rhs: NumberLiteral
                }
                || CountSymbolReferences(condition, declaration.Symbol) == 0)
                continue;

            var declarationIndex = nodes.IndexOf(declaration);
            var update = declaration.Value;
            for (var index = declarationIndex + 1; index < nodes.Count; index++)
                nodes[index] = ReplaceSymbol(nodes[index], declaration.Symbol, new IdentifierNode(baseSymbol));

            nodes[declarationIndex] = new AssignNode(new IdentifierNode(baseSymbol), update);
            initializer = RewriteSelfLoopAccumulator(nodes);
            break;
        }

        return initializer;
    }

    private static VarDeclNode? RewriteSelfLoopAccumulator(List<Node> nodes)
    {
        var declarations = nodes.OfType<VarDeclNode>().ToArray();
        var first = declarations.FirstOrDefault(declaration =>
            declaration.Value is BinaryOperationNode
            {
                Op: IR.BinaryOperation.Operator.Xor,
                Lhs: NumberLiteral,
                Rhs: MemAddressNode
            });
        if (first?.Value is not BinaryOperationNode
            {
                Lhs: NumberLiteral { Number: var seed },
                Rhs: MemAddressNode
            })
            return null;

        var values = declarations.ToDictionary(declaration => declaration.Symbol);
        var final = declarations
            .Where(declaration => declaration.Symbol != first.Symbol)
            .LastOrDefault(declaration => ContainsSymbol(values, declaration.Value, first.Symbol));
        if (final == null)
            return null;

        var expanded = ExpandValue(final.Value, values, final.Symbol);
        expanded = ReplaceHashSeed(expanded, seed, final.Symbol);

        var firstIndex = nodes.IndexOf(first);
        var finalIndex = nodes.IndexOf(final);
        if (firstIndex < 0 || finalIndex < firstIndex)
            return null;

        nodes.RemoveRange(firstIndex, finalIndex - firstIndex + 1);
        nodes.Insert(firstIndex, new AssignNode(new IdentifierNode(final.Symbol), expanded));
        return new VarDeclNode(final.Symbol, false, new NumberLiteral(seed));
    }

    private static bool ContainsSymbol(
        IReadOnlyDictionary<Symbol, VarDeclNode> declarations,
        Node node,
        Symbol target)
        => node switch
        {
            IdentifierNode identifier when identifier.Symbol == target => true,
            IdentifierNode identifier when declarations.TryGetValue(identifier.Symbol, out var declaration)
                => ContainsSymbol(declarations, declaration.Value, target),
            BinaryOperationNode operation => ContainsSymbol(declarations, operation.Lhs, target)
                || ContainsSymbol(declarations, operation.Rhs, target),
            ConditionNode condition => ContainsSymbol(declarations, condition.Lhs, target)
                || ContainsSymbol(declarations, condition.Rhs, target),
            MemAddressNode address => ContainsSymbol(declarations, address.Value, target),
            StackSlotNode slot => ContainsSymbol(declarations, slot.Address, target),
            _ => false,
        };

    private static Node ExpandValue(
        Node node,
        IReadOnlyDictionary<Symbol, VarDeclNode> declarations,
        Symbol accumulator)
        => node switch
        {
            IdentifierNode identifier
                when identifier.Symbol != accumulator
                    && declarations.TryGetValue(identifier.Symbol, out var declaration)
                => ExpandValue(declaration.Value, declarations, accumulator),
            BinaryOperationNode operation => operation with
            {
                Lhs = ExpandValue(operation.Lhs, declarations, accumulator),
                Rhs = ExpandValue(operation.Rhs, declarations, accumulator)
            },
            MemAddressNode address => address with { Value = ExpandValue(address.Value, declarations, accumulator) },
            _ => node,
        };

    private static Node ReplaceHashSeed(Node node, long seed, Symbol accumulator)
        => node switch
        {
            BinaryOperationNode
            {
                Op: IR.BinaryOperation.Operator.Xor,
                Lhs: NumberLiteral { Number: var value } lhs,
                Rhs: MemAddressNode
            } operation when value == seed
                => operation with { Lhs = new IdentifierNode(accumulator) },
            BinaryOperationNode operation => operation with
            {
                Lhs = ReplaceHashSeed(operation.Lhs, seed, accumulator),
                Rhs = ReplaceHashSeed(operation.Rhs, seed, accumulator)
            },
            MemAddressNode address => address with { Value = ReplaceHashSeed(address.Value, seed, accumulator) },
            _ => node,
        };

    private void EmitLoopRange(
        SymbolTable syms,
        IR.Function func,
        LoopLayout loop,
        int start,
        int end,
        IReadOnlyDictionary<int, LoopLayout> loopsByStart,
        List<Node> nodes,
        IReadOnlySet<BasicBlock> enclosingHeaders,
        BasicBlock? implicitBackEdge)
    {
        for (var index = start; index <= end; index++)
        {
            if (ReferenceEquals(func.Blocks[index], loop.ExitBlock))
                continue;

            EmitBlock(syms, func, index, end, loopsByStart, nodes, enclosingHeaders, implicitBackEdge);
        }
    }

    private bool TryEmitStructuredInfiniteLoop(
        SymbolTable syms,
        IR.Function func,
        LoopLayout loop,
        IReadOnlyDictionary<int, LoopLayout> loopsByStart,
        out WhileStmtNode? statement)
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

        // Every exit becomes a break, so all must leave through the block after the loop.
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
            condition = new LogicalNotNode(condition);

        bodyNodes.Add(new IfStmtNode(
            condition,
            new BlockNode(loopSyms, branchNodes.ToImmutableArray()),
            null));
        bodyNodes.AddRange(latch.Instructions.Select(instr => Translate(loopSyms, instr.Item1)));

        statement = new WhileStmtNode(null, new BlockNode(loopSyms, bodyNodes.ToImmutableArray()));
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
            nodes.Add(new BreakStmtNode());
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
            nodes.Add(new IfStmtNode(
                new LogicalNotNode(condition),
                new BreakStmtNode(),
                null));
            return true;
        }

        if (trueIsExit && falseIsStop)
        {
            nodes.Add(new IfStmtNode(
                condition,
                new BreakStmtNode(),
                null));
            return true;
        }

        if (trueIsStop)
        {
            return EmitConditionalPath(
                syms,
                func,
                new LogicalNotNode(condition),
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
            nodes.Add(new IfStmtNode(
                condition,
                new BreakStmtNode(),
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
            nodes.Add(new IfStmtNode(
                new LogicalNotNode(condition),
                new BreakStmtNode(),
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

        // When the other edge falls through, emit the short path as if-then.
        if (blockIndex + 1 < func.Blocks.Count
            && ReferenceEquals(falseTarget, func.Blocks[blockIndex + 1])
            && allowed.Contains(trueTarget))
        {
            return EmitConditionalPath(
                    syms,
                    func,
                    new LogicalNotNode(condition),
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

        nodes.Add(new IfStmtNode(
            condition,
            new BlockNode(syms, branchNodes.ToImmutableArray()),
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

        // The latch falls through to the re-emitted header.
        if (ReferenceEquals(block, implicitBackEdge))
            return;

        if (block.Terminator.Item1 is Branch { BlockTarget: { } target })
        {
            // Only a branch to the next block in this range is a fall-through.
            var isFallThrough = blockIndex + 1 <= rangeEnd
                && ReferenceEquals(target, func.Blocks[blockIndex + 1]);

            // A preheader can fall through into the while.
            var entersLoopByFallthrough = !isFallThrough
                && blockIndex + 1 <= rangeEnd
                && loopsByStart.TryGetValue(blockIndex + 1, out var nextLoop)
                && ReferenceEquals(nextLoop.Header, target);

            // Jumps to an enclosing loop header stay explicit.
            if ((isFallThrough || entersLoopByFallthrough) && !enclosingHeaders.Contains(target))
                return;
        }

        nodes.Add(Translate(syms, block.Terminator.Item1));
    }

    private FunctionNode BuildFunc(IR.Function func)
    {
        SymbolTable syms = new(_rootSyms);
        for (var index = 0; index < func.Parameters.Length; index++)
        {
            var param = func.Parameters[index];
            var symbol = new Symbol(SymbolKind.FunctionParam, param.Item2, param.Item1);
            syms.Add(symbol);
            if (func.CallConv is { } callConv && index < callConv.Arguments.Length)
                syms.AddAlias(callConv.Arguments[index].Name, symbol);
        }

        var nodes = new List<Node>();
        AddUnboundValueDeclarations(syms, func, nodes);
        nodes.AddRange(BuildFunctionNodes(syms, func));
        var body = new BlockNode(syms, nodes.ToImmutableArray());

        var references = CollectLabelReferences(body);
        body = StructureBlock(body, syms, references, true);
        body = CollapseConsecutiveLabels(body);
        body = InlineUniqueGotoTargets(body);
        body = InlineTerminalLabels(body);

        references = CollectLabelReferences(body);
        body = (BlockNode)RemoveUnreferencedLabels(body, references.Keys.ToHashSet());
        body = InlineAddressAliases(body);
        body = RemoveDeadPhiAssignments(body);
        body = RemoveRedundantTerminalBlock(body);
        body = ConditionSimplification.Run(body);
        body = RepairPointerWalkLoops(body);

        return new FunctionNode(
            _rootSyms.Get(func.Name)!,
            func.Parameters,
            func.CallConv!,
            body
        );
    }

    private static BlockNode RepairPointerWalkLoops(BlockNode block)
    {
        var nodes = block.Nodes.Select(node => node switch
        {
            WhileStmtNode loop => RepairPointerWalkLoop(loop),
            IfStmtNode statement => statement with
            {
                True = statement.True is BlockNode t ? RepairPointerWalkLoops(t) : statement.True,
                False = statement.False is BlockNode f ? RepairPointerWalkLoops(f) : statement.False,
            },
            _ => node,
        }).ToImmutableArray();
        return block with { Nodes = nodes };
    }

    private static WhileStmtNode RepairPointerWalkLoop(WhileStmtNode loop)
    {
        var body = RepairPointerWalkLoops(loop.Body);
        if (body.Nodes is not [IfStmtNode
            {
                Condition: ConditionNode condition,
                True: BreakStmtNode,
                False: null
            }])
            return loop with { Body = body };

        if (!TryGetSingleStepAddress(condition.Lhs, out var baseSymbol)
            && !TryGetSingleStepAddress(condition.Rhs, out baseSymbol))
            return loop with { Body = body };

        var update = new AssignNode(
            new IdentifierNode(baseSymbol),
            new BinaryOperationNode(
                IR.BinaryOperation.Operator.Add,
                new IdentifierNode(baseSymbol),
                new NumberLiteral(1)));
        return loop with
        {
            Body = body with { Nodes = body.Nodes.Add(update) }
        };
    }

    private static bool TryGetSingleStepAddress(Node node, out Symbol symbol)
    {
        if (node is MemAddressNode
            {
                Value: BinaryOperationNode
                {
                    Op: IR.BinaryOperation.Operator.Add,
                    Lhs: IdentifierNode { Symbol: var baseSymbol },
                    Rhs: NumberLiteral { Number: 1 }
                }
            })
        {
            symbol = baseSymbol;
            return true;
        }

        symbol = null!;
        return false;
    }

    private static BlockNode RemoveRedundantTerminalBlock(BlockNode body)
    {
        if (body.Nodes is not [.. var prefix, BlockNode { Nodes: [ReturnNode terminal] }]
            || terminal.Value != null)
            return body;

        return body with { Nodes = prefix.Append(terminal).ToImmutableArray() };
    }

    private static void AddUnboundValueDeclarations(SymbolTable syms, IR.Function func, List<Node> nodes)
    {
        var definitions = new HashSet<NamedValue>();
        var uses = new HashSet<NamedValue>();

        foreach (var block in func.Blocks)
        {
            foreach (var (instruction, _) in block.Instructions)
            {
                if (instruction is InstructionValue value)
                    definitions.Add(value.Result);
                else if (instruction is Call { Result: NamedValue result })
                    definitions.Add(result);

                foreach (var operand in instruction.Operands)
                {
                    if (operand is NamedValue named)
                        uses.Add(named);
                }
            }

            foreach (var operand in block.Terminator.Item1.Operands)
            {
                if (operand is NamedValue named)
                    uses.Add(named);
            }
        }

        foreach (var value in uses
                     .Where(value => !definitions.Contains(value)
                         && value is not InitialRegisterValue { Register.StackPointer: true })
                     .OrderBy(value => value.ToString(), StringComparer.Ordinal))
        {
            if (syms.Get(value.ToString()) is not null)
                continue;

            var symbol = new Symbol(SymbolKind.Variable, value.ToString(), value.Type);
            syms.Add(symbol);
            nodes.Add(new VarDeclNode(symbol, false, new NumberLiteral(0)));
        }
    }

    private static BlockNode InlineAddressAliases(BlockNode blockNode)
    {
        // Alias inlining scans the suffix of the block for every declaration and
        // recursively rewrites that suffix. On generated or flattened functions
        // this is quadratic and can dominate the complete decompilation. Keeping
        // the aliases is semantically equivalent and avoids an unbounded cleanup
        // pass for very large blocks.
        const int maxAliasInliningNodes = 4096;
        if (blockNode.Nodes.Length > maxAliasInliningNodes)
            return blockNode;

        var result = new List<Node>();
        var source = blockNode.Nodes
            .SelectMany(node => node is BlockNode nested && nested.Nodes.All(IsSimpleDeclaration)
                ? nested.Nodes
                : [node])
            .ToArray();
        for (var i = 0; i < source.Length; i++)
        {
            var current = InlineAddressAliasesNode(source[i]);
            Symbol? symbol = current switch
            {
                VarDeclNode decl => decl.Symbol,
                AssignNode { Lhs: IdentifierNode id } => id.Symbol,
                _ => null,
            };
            Node? value = current switch
            {
                VarDeclNode decl => decl.Value,
                AssignNode { Rhs: var rhs } => rhs,
                _ => null,
            };

            var references = value is null || symbol is null
                ? 0
                : source.Skip(i + 1).Sum(n => CountSymbolReferences(n, symbol));
            var isStaticAddressAlias = symbol is not null && IsStaticAddressAlias(value);
            var pointerAliasIsStoreAddress = symbol is { Type: PointerType }
                && PointerAliasOnlyUsedAsStoreAddress(source, i + 1, symbol);
            var canInlineAlias = symbol is { Type: PointerType }
                ? pointerAliasIsStoreAddress
                    || references == 1
                    && IsInlineSafe(value)
                    && !PointerAliasHasUnsafeUse(source, i + 1, symbol)
                : isStaticAddressAlias || IsInlineSafe(value);
            if (canInlineAlias
                && value is not null
                && references > 0
                && symbol != null
                && (symbol is { Type: PointerType } || isStaticAddressAlias || references == 1))
            {
                for (var j = i + 1; j < source.Length; j++)
                    source[j] = ReplaceSymbol(source[j], symbol, value);
                continue;
            }

            result.Add(current);
        }

        return new BlockNode(blockNode.SymbolTable, result.ToImmutableArray());
    }

    private static bool IsSimpleDeclaration(Node node)
        => node is VarDeclNode or AssignNode;

    private static bool PointerAliasOnlyUsedAsStoreAddress(
        IReadOnlyList<Node> nodes,
        int start,
        Symbol symbol)
    {
        for (var i = start; i < nodes.Count; i++)
        {
            var node = nodes[i];
            switch (node)
            {
                case AssignNode assign when ContainsStoreAddressUse(assign.Lhs, symbol):
                    if (CountSymbolReferences(assign.Rhs, symbol) != 0)
                        return false;
                    break;
                case VarDeclNode declaration when CountSymbolReferences(declaration.Value, symbol) != 0:
                    // Pointer arithmetic is represented by a scalar temporary in
                    // the AST.  Follow that temporary when it is subsequently
                    // used only as the address of a store.
                    if (!PointerAliasOnlyUsedAsStoreAddress(nodes, i + 1, declaration.Symbol))
                        return false;
                    break;
                default:
                    if (CountSymbolReferences(node, symbol) != 0)
                        return false;
                    break;
            }
        }

        return true;
    }

    private static bool ContainsStoreAddressUse(Node node, Symbol symbol)
        => node switch
        {
            MemAddressNode address => CountSymbolReferences(address.Value, symbol) != 0,
            SegmentMemoryNode memory => CountSymbolReferences(memory.Address, symbol) != 0,
            _ => false,
        };

    private static bool PointerAliasHasUnsafeUse(
        IReadOnlyList<Node> nodes,
        int start,
        Symbol symbol)
    {
        for (var i = start; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (CountSymbolReferences(node, symbol) == 0)
                continue;

            switch (node)
            {
                case AssignNode assign:
                    if (CountSymbolReferences(assign.Lhs, symbol) != 0
                        && !ContainsStoreAddressUse(assign.Lhs, symbol))
                        return true;
                    if (ContainsMemoryRead(assign.Rhs, symbol))
                        return true;
                    break;
                case VarDeclNode declaration:
                    if (ContainsMemoryRead(declaration.Value, symbol))
                        return true;
                    break;
                default:
                    return true;
            }
        }

        return false;
    }

    private static bool ContainsMemoryRead(Node node, Symbol symbol)
        => node switch
        {
            MemAddressNode address => CountSymbolReferences(address.Value, symbol) != 0,
            SegmentMemoryNode memory => CountSymbolReferences(memory.Address, symbol) != 0,
            BinaryOperationNode operation => ContainsMemoryRead(operation.Lhs, symbol)
                || ContainsMemoryRead(operation.Rhs, symbol),
            ConditionNode condition => CountSymbolReferences(condition, symbol) != 0,
            LogicalNotNode logicalNot => ContainsMemoryRead(logicalNot.Value, symbol),
            _ => false,
        };

    private static bool IsInlineSafe(Node? node)
        => node switch
        {
            null => false,
            IdentifierNode or StringLiteral or CharLiteral or NumberLiteral or BooleanLiteral => true,
            BinaryOperationNode v => IsInlineSafe(v.Lhs) && IsInlineSafe(v.Rhs),
            ConditionNode v => IsInlineSafe(v.Lhs) && IsInlineSafe(v.Rhs),
            LogicalNotNode v => IsInlineSafe(v.Value),
            MemAddressNode v => IsInlineSafe(v.Value),
            SegmentMemoryNode v => IsInlineSafe(v.Address),
            StackSlotNode v => IsInlineSafe(v.Address),
            _ => false,
        };

    private static bool IsStaticAddressAlias(Node? node)
        => node is StackSlotNode
            || node is MemAddressNode { Value: var address } && IsStaticAddressAlias(address)
            || node != null && StackSlotNode.IsAddress(node);

    private static BlockNode RemoveDeadPhiAssignments(BlockNode blockNode)
    {
        var reads = new HashSet<Symbol>();
        CollectPhiReads(blockNode, reads, null);
        return RemoveDeadPhiAssignments(blockNode, reads);
    }

    private static void CollectPhiReads(Node node, HashSet<Symbol> reads, Symbol? writeTarget)
    {
        switch (node)
        {
            case IdentifierNode id when id.Symbol.Name.StartsWith("phi_", StringComparison.Ordinal)
                && !ReferenceEquals(id.Symbol, writeTarget):
                reads.Add(id.Symbol);
                break;
            case AssignNode a:
                CollectPhiReads(a.Lhs, reads, a.Lhs is IdentifierNode lhs ? lhs.Symbol : null);
                CollectPhiReads(a.Rhs, reads, null);
                break;
            case VarDeclNode v:
                CollectPhiReads(v.Value, reads, null);
                break;
            case BlockNode b:
                foreach (var child in b.Nodes) CollectPhiReads(child, reads, null);
                break;
            case IfStmtNode v:
                CollectPhiReads(v.Condition, reads, null); CollectPhiReads(v.True, reads, null);
                if (v.False != null) CollectPhiReads(v.False, reads, null);
                break;
            case WhileStmtNode v:
                if (v.Condition != null) CollectPhiReads(v.Condition, reads, null);
                CollectPhiReads(v.Body, reads, null);
                break;
            case ConditionNode v:
                CollectPhiReads(v.Lhs, reads, null); CollectPhiReads(v.Rhs, reads, null); break;
            case BinaryOperationNode v:
                CollectPhiReads(v.Lhs, reads, null); CollectPhiReads(v.Rhs, reads, null); break;
            case LogicalNotNode v: CollectPhiReads(v.Value, reads, null); break;
            case MemAddressNode v: CollectPhiReads(v.Value, reads, null); break;
            case StackSlotNode v: CollectPhiReads(v.Address, reads, null); break;
            case CallFunctionNode v:
                if (v.Node != null) CollectPhiReads(v.Node, reads, null);
                foreach (var arg in v.Arguments) CollectPhiReads(arg, reads, null);
                break;
            case ReturnNode v when v.Value != null: CollectPhiReads(v.Value, reads, null); break;
        }
    }

    private static BlockNode RemoveDeadPhiAssignments(BlockNode blockNode, HashSet<Symbol> reads)
    {
        var nodes = new List<Node>();
        foreach (var node in blockNode.Nodes)
        {
            if (node is VarDeclNode { Symbol: var symbol } 
                && symbol.Name.StartsWith("phi_", StringComparison.Ordinal) 
                && !reads.Contains(symbol))
                continue;

            if (node is AssignNode { Lhs: IdentifierNode { Symbol: var assignedSymbol } }
                && assignedSymbol.Name.StartsWith("phi_", StringComparison.Ordinal)
                && !reads.Contains(assignedSymbol))
                continue;

            nodes.Add(node switch
            {
                IfStmtNode v => v with
                {
                    True = v.True is BlockNode t ? RemoveDeadPhiAssignments(t, reads) : v.True,
                    False = v.False is BlockNode f ? RemoveDeadPhiAssignments(f, reads) : v.False
                },
                WhileStmtNode v => v with { Body = RemoveDeadPhiAssignments(v.Body, reads) },
                _ => node
            });
        }
        return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
    }

    // A label with one explicit incoming edge can be folded into that edge when
    // it is a forward, terminal block.  Requiring the preceding node to end
    // control flow prevents us from changing an implicit fall-through edge.
    private static BlockNode CollapseConsecutiveLabels(BlockNode blockNode)
    {
        var nodes = blockNode.Nodes
            .Select(node => node switch
            {
                IfStmtNode statement => statement with
                {
                    True = statement.True is BlockNode t ? CollapseConsecutiveLabels(t) : statement.True,
                    False = statement.False is BlockNode f ? CollapseConsecutiveLabels(f) : statement.False,
                },
                WhileStmtNode loop => loop with { Body = CollapseConsecutiveLabels(loop.Body) },
                _ => node,
            })
            .ToList();

        for (var index = 0; index + 1 < nodes.Count; index++)
        {
            if (nodes[index] is not LabelNode { Symbol: var first }
                || nodes[index + 1] is not LabelNode { Symbol: var second })
                continue;

            nodes = nodes
                .Select(node => ReplaceLabel(node, first, second))
                .ToList();
            nodes.RemoveAt(index);
            index--;
        }

        return blockNode with { Nodes = nodes.ToImmutableArray() };
    }

    private static Node ReplaceLabel(Node node, Symbol oldLabel, Symbol newLabel)
        => node switch
        {
            IdentifierNode { Symbol: var symbol } identifier when Equals(symbol, oldLabel)
                => new IdentifierNode(newLabel),
            GotoNode @goto => new GotoNode(ReplaceLabel(@goto.Node, oldLabel, newLabel)),
            IfStmtNode statement => statement with
            {
                Condition = ReplaceLabel(statement.Condition, oldLabel, newLabel),
                True = ReplaceLabel(statement.True, oldLabel, newLabel),
                False = statement.False == null ? null : ReplaceLabel(statement.False, oldLabel, newLabel),
            },
            BlockNode block => block with
            {
                Nodes = block.Nodes.Select(child => ReplaceLabel(child, oldLabel, newLabel)).ToImmutableArray()
            },
            WhileStmtNode loop => loop with { Body = (BlockNode)ReplaceLabel(loop.Body, oldLabel, newLabel) },
            _ => node,
        };

    private static BlockNode InlineUniqueGotoTargets(BlockNode blockNode)
    {
        var nodes = blockNode.Nodes
            .Select(node => node switch
            {
                IfStmtNode v => v with
                {
                    True = v.True is BlockNode t ? InlineUniqueGotoTargets(t) : v.True,
                    False = v.False is BlockNode f ? InlineUniqueGotoTargets(f) : v.False,
                },
                WhileStmtNode v => v with { Body = InlineUniqueGotoTargets(v.Body) },
                _ => node,
            })
            .ToList();

        while (true)
        {
            var references = CollectLabelReferences(new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray()));
            var changed = false;

            for (var gotoIndex = 0; gotoIndex < nodes.Count; gotoIndex++)
            {
                var target = FindInlineTarget(nodes, gotoIndex, references);
                if (target == null)
                    continue;

                var labelIndex = nodes.FindIndex(gotoIndex + 1, node =>
                    node is LabelNode { Symbol: var label } && Equals(label, target));
                if (labelIndex <= gotoIndex)
                    continue;

                var end = NextLabelIndex(nodes, labelIndex);
                var targetNodes = nodes.GetRange(labelIndex + 1, end - labelIndex - 1);
                if (targetNodes.Count == 0
                    || ContainsLabel(targetNodes)
                    || targetNodes.Any(ContainsLoop)
                        && !(targetNodes.Count == 1 && targetNodes[0] is WhileStmtNode)
                    || !CanInlineTarget(nodes, end, blockNode.SymbolTable, targetNodes))
                    continue;

                var replacement = new BlockNode(blockNode.SymbolTable, targetNodes.ToImmutableArray());
                nodes = nodes
                    .Select((node, index) => index == gotoIndex
                        ? node is GotoNode ? replacement : ReplaceControlTarget(node, target, replacement)
                        : ReplaceControlTarget(node, target, replacement))
                    .ToList();
                nodes.RemoveRange(labelIndex, end - labelIndex);
                changed = true;
                break;
            }

            if (!changed)
                break;
        }

        return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
    }

    private static BlockNode InlineTerminalLabels(BlockNode blockNode)
    {
        var nodes = blockNode.Nodes.ToList();
        var labels = nodes
            .Select((node, index) => (node, index))
            .Where(pair => pair.node is LabelNode)
            .ToArray();

        foreach (var (node, labelIndex) in labels.Reverse())
        {
            if (node is not LabelNode { Symbol: var label })
                continue;

            var end = NextLabelIndex(nodes, labelIndex);
            if (end - labelIndex - 1 != 1 || nodes[labelIndex + 1] is not ReturnNode)
                continue;

            nodes = nodes
                .Select(child => ReplaceGotoWithReturn(child, label))
                .ToList();
            nodes.RemoveRange(labelIndex, end - labelIndex);
        }

        return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
    }

    private static Node ReplaceGotoWithReturn(Node node, Symbol label)
        => node switch
        {
            // Conditional branches are represented as bare label identifiers;
            // SourceCodeBuilder renders those identifiers as `goto` statements.
            // Treat them like explicit Goto nodes when folding a terminal label.
            IdentifierNode { Symbol: var target } when Equals(target, label)
                => new ReturnNode(null),
            GotoNode { Node: IdentifierNode { Symbol: var target } } when Equals(target, label)
                => new ReturnNode(null),
            IfStmtNode v => v with
            {
                True = ReplaceGotoWithReturn(v.True, label),
                False = v.False == null ? null : ReplaceGotoWithReturn(v.False, label),
            },
            BlockNode block => new BlockNode(block.SymbolTable, block.Nodes
                .Select(child => ReplaceGotoWithReturn(child, label))
                .ToImmutableArray()),
            _ => node,
        };

    private static bool CanInlineTarget(
        List<Node> nodes,
        int end,
        SymbolTable syms,
        List<Node> targetNodes)
    {
        if (targetNodes.Count == 1 && targetNodes[0] is WhileStmtNode)
            return true;

        if (EndsControlFlow(new BlockNode(syms, targetNodes.ToImmutableArray())))
            return true;

        // A block may fall through to the next label.  Permit that only when
        // the fall-through region itself is terminal, such as a shared return.
        if (end >= nodes.Count || nodes[end] is not LabelNode)
            return false;

        var nextEnd = NextLabelIndex(nodes, end);
        var fallThrough = nodes.GetRange(end + 1, nextEnd - end - 1);
        return fallThrough.Count > 0
            && !ContainsLabel(fallThrough)
            && !fallThrough.Any(ContainsLoop)
            && EndsControlFlow(new BlockNode(syms, fallThrough.ToImmutableArray()));
    }

    private static Symbol? FindInlineTarget(
        List<Node> nodes,
        int index,
        Dictionary<Symbol, int> references)
    {
        var target = FindControlTarget(nodes[index], references);

        return target?.Kind == SymbolKind.Label
            && references.GetValueOrDefault(target) == 1
            ? target
            : null;
    }

    private static Node ReplaceControlTarget(Node node, Symbol target, BlockNode replacement)
        => node switch
        {
            GotoNode @goto when IsTarget(@goto, target) => UnwrapReplacement(replacement),
            IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier when Equals(identifier.Symbol, target)
                => UnwrapReplacement(replacement),
            IfStmtNode v => v with
            {
                True = ReplaceBranchTarget(v.True, target, replacement),
                False = v.False == null ? null : ReplaceBranchTarget(v.False, target, replacement),
            },
            BlockNode block => new BlockNode(block.SymbolTable, block.Nodes
                .Select(child => ReplaceControlTarget(child, target, replacement))
                .ToImmutableArray()),
            _ => node,
        };

    private static Node UnwrapReplacement(BlockNode replacement)
        => replacement.Nodes.Length == 1 ? replacement.Nodes[0] : replacement;

    private static Symbol? GetDirectLabelTarget(Node node)
    {
        if (node is IdentifierNode { Symbol: var identifier }
            && identifier.Kind == SymbolKind.Label)
            return identifier;

        if (node is GotoNode @goto)
            return GetDirectLabelTarget(@goto.Node);

        if (node is not BlockNode { Nodes.Length: > 0 } block)
            return null;

        return block.Nodes.Length == 1
            ? GetDirectLabelTarget(block.Nodes[0])
            : null;
    }

    private static Symbol? FindControlTarget(Node node, Dictionary<Symbol, int> references)
    {
        return node switch
        {
            IdentifierNode { Symbol: { Kind: SymbolKind.Label } symbol } 
                when references.GetValueOrDefault(symbol) == 1 => symbol,
            GotoNode @goto => GetDirectLabelTarget(@goto.Node) is { } target
                && references.GetValueOrDefault(target) == 1
                ? target
                : null,
            IfStmtNode v => FindControlTarget(v.True, references)
                ?? (v.False == null ? null : FindControlTarget(v.False, references)),
            BlockNode block => block.Nodes.Select(child => FindControlTarget(child, references))
                .FirstOrDefault(symbol => symbol != null),
            _ => null,
        };
    }

    private static bool IsTarget(Node node, Symbol target)
        => GetDirectLabelTarget(node) is { } symbol && Equals(symbol, target);

    private static Node ReplaceBranchTarget(Node branch, Symbol target, BlockNode replacement)
    {
        if (!IsTarget(branch, target))
            return ReplaceControlTarget(branch, target, replacement);

        if (branch is not BlockNode block || block.Nodes.Length == 1)
            return replacement;

        return new BlockNode(
            block.SymbolTable,
            block.Nodes[..^1].AddRange(replacement.Nodes));
    }

    private static bool ContainsLoop(Node node)
        => node switch
        {
            WhileStmtNode => true,
            BlockNode block => block.Nodes.Any(ContainsLoop),
            IfStmtNode ifStmt => ContainsLoop(ifStmt.True)
                || (ifStmt.False != null && ContainsLoop(ifStmt.False)),
            _ => false,
        };

    private static Node InlineAddressAliasesNode(Node node)
        => node switch
        {
            BlockNode v => InlineAddressAliases(v),
            IfStmtNode v => v with
            {
                True = v.True is BlockNode t ? InlineAddressAliases(t) : v.True,
                False = v.False is BlockNode f ? InlineAddressAliases(f) : v.False
            },
            WhileStmtNode v => v with { Body = InlineAddressAliases(v.Body) },
            _ => node
        };

    private static int CountSymbolReferences(Node node, Symbol symbol)
        => node switch
        {
            null => 0,
            IdentifierNode v when ReferenceEquals(v.Symbol, symbol) => 1,
            IdentifierNode => 0,
            BlockNode v => v.Nodes.Sum(n => CountSymbolReferences(n, symbol)),
            ConditionNode v => CountSymbolReferences(v.Lhs, symbol) + CountSymbolReferences(v.Rhs, symbol),
            BinaryOperationNode v => CountSymbolReferences(v.Lhs, symbol) + CountSymbolReferences(v.Rhs, symbol),
            VarDeclNode v => CountSymbolReferences(v.Value, symbol),
            AssignNode v => CountSymbolReferences(v.Lhs, symbol) + CountSymbolReferences(v.Rhs, symbol),
            IfStmtNode v => CountSymbolReferences(v.Condition, symbol)
                + CountSymbolReferences(v.True, symbol) + CountSymbolReferences(v.False!, symbol),
            WhileStmtNode v => CountSymbolReferences(v.Body, symbol)
                + (v.Condition == null ? 0 : CountSymbolReferences(v.Condition, symbol)),
            LogicalNotNode v => CountSymbolReferences(v.Value, symbol),
            CallFunctionNode v => v.Arguments.Sum(a => CountSymbolReferences(a, symbol))
                + (v.Node == null ? 0 : CountSymbolReferences(v.Node, symbol)),
            ReturnNode v => v.Value == null ? 0 : CountSymbolReferences(v.Value, symbol),
            GotoNode v => CountSymbolReferences(v.Node, symbol),
            MemAddressNode v => CountSymbolReferences(v.Value, symbol),
            SegmentMemoryNode v => CountSymbolReferences(v.Address, symbol),
            StackSlotNode v => CountSymbolReferences(v.Address, symbol),
            _ => 0
        };

    private static int CountSymbolWrites(Node node, Symbol symbol)
        => node switch
        {
            AssignNode { Lhs: IdentifierNode lhs } when ReferenceEquals(lhs.Symbol, symbol) => 1,
            BlockNode v => v.Nodes.Sum(n => CountSymbolWrites(n, symbol)),
            AssignNode v => CountSymbolWrites(v.Lhs, symbol) + CountSymbolWrites(v.Rhs, symbol),
            IfStmtNode v => CountSymbolWrites(v.Condition, symbol)
                + CountSymbolWrites(v.True, symbol)
                + (v.False == null ? 0 : CountSymbolWrites(v.False, symbol)),
            WhileStmtNode v => CountSymbolWrites(v.Body, symbol)
                + (v.Condition == null ? 0 : CountSymbolWrites(v.Condition, symbol)),
            ConditionNode v => CountSymbolWrites(v.Lhs, symbol) + CountSymbolWrites(v.Rhs, symbol),
            BinaryOperationNode v => CountSymbolWrites(v.Lhs, symbol) + CountSymbolWrites(v.Rhs, symbol),
            LogicalNotNode v => CountSymbolWrites(v.Value, symbol),
            CallFunctionNode v => v.Arguments.Sum(a => CountSymbolWrites(a, symbol))
                + (v.Node == null ? 0 : CountSymbolWrites(v.Node, symbol)),
            ReturnNode v => v.Value == null ? 0 : CountSymbolWrites(v.Value, symbol),
            GotoNode v => CountSymbolWrites(v.Node, symbol),
            MemAddressNode v => CountSymbolWrites(v.Value, symbol),
            SegmentMemoryNode v => CountSymbolWrites(v.Address, symbol),
            StackSlotNode v => CountSymbolWrites(v.Address, symbol),
            _ => 0
        };

    private static Node ReplaceSymbol(Node node, Symbol symbol, Node replacement)
        => node switch
        {
            IdentifierNode v when ReferenceEquals(v.Symbol, symbol) => replacement,
            ConditionNode v => v with
            {
                Lhs = ReplaceSymbol(v.Lhs, symbol, replacement),
                Rhs = ReplaceSymbol(v.Rhs, symbol, replacement)
            },
            BinaryOperationNode v => v with {
                Lhs = ReplaceSymbol(v.Lhs, symbol, replacement),
                Rhs = ReplaceSymbol(v.Rhs, symbol, replacement)
            },
            VarDeclNode v => v with
            {
                Value = ReplaceSymbol(v.Value, symbol, replacement)
            },
            AssignNode v => new AssignNode(ReplaceSymbol(
                v.Lhs, symbol, replacement), 
                ReplaceSymbol(v.Rhs, symbol, replacement)
                ),
            IfStmtNode v => new IfStmtNode(
                ReplaceSymbol(v.Condition, symbol, replacement),
                ReplaceSymbol(v.True, symbol, replacement),
                v.False == null ? null : ReplaceSymbol(v.False, symbol, replacement)
                ),
            WhileStmtNode v => new WhileStmtNode(
                v.Condition == null ? null : ReplaceSymbol(v.Condition, symbol, replacement),
                (BlockNode)ReplaceSymbol(v.Body, symbol, replacement)
                ),
            LogicalNotNode v => new LogicalNotNode(ReplaceSymbol(v.Value, symbol, replacement)),
            CallFunctionNode v => v with
            {
                Node = v.Node == null ? null : ReplaceSymbol(v.Node, symbol, replacement),
                Arguments = v.Arguments.Select(a => ReplaceSymbol(a, symbol, replacement)).ToImmutableArray()
            },
            ReturnNode v => new ReturnNode(v.Value == null ? null : ReplaceSymbol(v.Value, symbol, replacement)),
            GotoNode v => new GotoNode(ReplaceSymbol(v.Node, symbol, replacement)),
            MemAddressNode v => new MemAddressNode(ReplaceSymbol(v.Value, symbol, replacement)),
            SegmentMemoryNode v => new SegmentMemoryNode(ReplaceSymbol(v.Address, symbol, replacement), v.Segment),
            StackSlotNode v => new StackSlotNode(ReplaceSymbol(v.Address, symbol, replacement)),
            BlockNode v => new BlockNode(v.SymbolTable, v.Nodes.Select(n => ReplaceSymbol(n, symbol, replacement)).ToImmutableArray()),
            _ => node
        };

    private static Dictionary<Symbol, int> CollectLabelReferences(Node node)
    {
        var references = new Dictionary<Symbol, int>();
        var pending = new Stack<Node?>();
        pending.Push(node);

        while (pending.Count > 0)
        {
            switch (pending.Pop())
            {
                case null:
                    continue;

                case GotoNode { Node: IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier }:
                    Add(identifier.Symbol);
                    continue;

                case GotoNode @goto:
                    pending.Push(@goto.Node);
                    continue;

                // Structured branches may contain a bare label identifier;
                // SourceCodeBuilder renders it as a goto as well.
                case IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier:
                    Add(identifier.Symbol);
                    continue;

                case IfStmtNode ifStmt:
                    PushBranch(ifStmt.False);
                    PushBranch(ifStmt.True);
                    continue;

                case BlockNode block:
                    for (var index = block.Nodes.Length - 1; index >= 0; index--)
                        pending.Push(block.Nodes[index]);
                    continue;

                case WhileStmtNode whileStmt:
                    pending.Push(whileStmt.Body);
                    continue;
            }
        }

        return references;

        void PushBranch(Node? branch)
        {
            if (branch is IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier)
                Add(identifier.Symbol);
            else if (branch != null)
                pending.Push(branch);
        }

        void Add(Symbol symbol)
            => references[symbol] = references.GetValueOrDefault(symbol) + 1;
    }

    private static BlockNode StructureBlock(
        BlockNode blockNode,
        SymbolTable symbolTable,
        Dictionary<Symbol, int> references,
        bool allowDiamondInlining)
    {
        var nodes = blockNode.Nodes.ToList();

        for (var i = 0; i < nodes.Count; i++)
        {
            nodes[i] = nodes[i] switch
            {
                IfStmtNode ifStmt => ifStmt with
                {
                    True = ReplaceChild(ifStmt.True, symbolTable, references, allowDiamondInlining),
                    False = ifStmt.False == null
                        ? null
                        : ReplaceChild(ifStmt.False, symbolTable, references, allowDiamondInlining),
                },
                WhileStmtNode whileStmt => whileStmt with
                {
                    Body = StructureBlock(whileStmt.Body, symbolTable, references, true),
                },
                _ => nodes[i],
            };
        }

        if (!allowDiamondInlining)
        {
            SimplifyTerminalIfs(nodes);
            return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
        }

        var changed = true;
        while (changed)
        {
            changed = false;
            for (var i = 0; i < nodes.Count; i++)
            {
                if (!TryInlineGotoDiamond(nodes, i, symbolTable, references))
                    continue;

                changed = true;
                break;
            }
        }

        SimplifyTerminalIfs(nodes);
        return new BlockNode(blockNode.SymbolTable, nodes.ToImmutableArray());
    }

    private static void SimplifyTerminalIfs(List<Node> nodes)
    {
        var changed = true;
        while (changed)
        {
            changed = false;
            for (var i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] is not IfStmtNode ifStmt
                    || ifStmt.False == null
                    || !TryGetReturn(ifStmt.True, out var terminal)
                    || !EndsControlFlow(ifStmt.False))
                    continue;

                // if (cond) return; else X;  ->  if (!cond) X; return;
                nodes[i] = new IfStmtNode(new LogicalNotNode(ifStmt.Condition), ifStmt.False, null);
                nodes.Insert(i + 1, terminal);
                changed = true;
                break;
            }
        }
    }

    private static bool TryGetReturn(Node node, out ReturnNode terminal)
    {
        switch (node)
        {
            case ReturnNode @return:
                terminal = @return;
                return true;

            case BlockNode { Nodes.Length: 1 } block when block.Nodes[0] is ReturnNode @return:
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
            case BlockNode block:
                return EndsControlFlow(block.Nodes);

            case IdentifierNode identifier:
                return identifier.Symbol.Kind == SymbolKind.Label;

            case ReturnNode or UnreachableNode or GotoNode or BreakStmtNode:
                return true;

            case CallFunctionNode call:
                return IsNoReturnCall(call.Symbol?.Name);

            case IfStmtNode ifStmt:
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
        => node is BlockNode block
            ? StructureBlock(block, syms, references, allowDiamondInlining)
            : node;

    private static bool TryInlineGotoDiamond(
        List<Node> nodes,
        int ifIndex,
        SymbolTable syms,
        Dictionary<Symbol, int> references)
    {
        if (nodes[ifIndex] is not IfStmtNode ifStmt
            || ifStmt.True is not IdentifierNode trueIdentifier
            || ifStmt.False is not IdentifierNode falseIdentifier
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
            if (nodes[i] is not LabelNode label)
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

            var replacement = new IfStmtNode(
                ifStmt.Condition,
                new BlockNode(syms, trueNodes.ToImmutableArray()),
                new BlockNode(syms, falseNodes.ToImmutableArray()));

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

            var replacement = new IfStmtNode(
                ifStmt.Condition,
                new BlockNode(syms, trueNodes.ToImmutableArray()),
                new BlockNode(syms, falseNodes.ToImmutableArray()));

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
            if (nodes[i] is LabelNode)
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
                case LabelNode:
                    return true;

                case BlockNode block when ContainsLabel(block.Nodes):
                    return true;

                case IfStmtNode ifStmt:
                    if (ContainsLabel([ifStmt.True]))
                        return true;
                    if (ifStmt.False != null && ContainsLabel([ifStmt.False]))
                        return true;
                    break;

                case WhileStmtNode whileStmt when ContainsLabel(whileStmt.Body.Nodes):
                    return true;
            }
        }

        return false;
    }

    private static bool EndsControlFlow(IReadOnlyList<Node> nodes)
    {
        if (nodes.Count == 0)
            return false;

        return EndsControlFlow(nodes[^1]);
    }

    private static bool IsNoReturnCall(string? name)
        => name is "__stack_chk_fail" or "abort" or "exit" or "_exit" or "__assert_fail";

    private static Node RemoveUnreferencedLabels(Node node, HashSet<Symbol> referenced)
    {
        switch (node)
        {
            case BlockNode block:
                {
                    var nodes = new List<Node>();
                    foreach (var child in block.Nodes)
                    {
                        if (child is LabelNode label && !referenced.Contains(label.Symbol))
                            continue;

                        nodes.Add(RemoveUnreferencedLabels(child, referenced));
                    }

                    return new BlockNode(block.SymbolTable, nodes.ToImmutableArray());
                }

            case IfStmtNode ifStmt:
                return ifStmt with
                {
                    True = RemoveUnreferencedLabels(ifStmt.True, referenced),
                    False = ifStmt.False == null
                        ? null
                        : RemoveUnreferencedLabels(ifStmt.False, referenced),
                };

            case WhileStmtNode whileStmt:
                return whileStmt with
                {
                    Body = (BlockNode)RemoveUnreferencedLabels(whileStmt.Body, referenced),
                };

            default:
                return node;
        }
    }

    public Ast Build()
    {
        var timer = Stopwatch.StartNew();
        Console.WriteLine($"[AST] Building symbols for {mod.Functions.Count} functions...");
        foreach (var func in mod.Functions)
            _rootSyms.Add(new Symbol(SymbolKind.Function, func.Name, func.Type));

        var functions = mod.Functions
            .Where(func => !func.IsExternal)
            .ToArray();
        var rootNodes = new FunctionNode[functions.Length];
        var completed = 0;

        Parallel.For(
            0,
            functions.Length,
            index =>
            {
                var functionTimer = index >= functions.Length - 10
                    ? Stopwatch.StartNew()
                    : null;
                rootNodes[index] = BuildFunc(functions[index]);
                if (functionTimer != null)
                    Console.WriteLine($"[AST] Function {index + 1}/{functions.Length} '{functions[index].Name}' completed in {functionTimer.Elapsed.TotalSeconds:F3}s");
                var count = Interlocked.Increment(ref completed);
                if (count % 1000 == 0 || count == functions.Length)
                    Console.WriteLine($"[AST] Functions: {count}/{functions.Length} ({timer.Elapsed.TotalSeconds:F1}s)");
            });
        _rootNodes.AddRange(rootNodes);
        Console.WriteLine($"[AST] Built {functions.Length} functions in {timer.Elapsed.TotalSeconds:F3}s");

        return new Ast(_rootSyms)
        {
            RootNodes = _rootNodes
        };
    }
}
