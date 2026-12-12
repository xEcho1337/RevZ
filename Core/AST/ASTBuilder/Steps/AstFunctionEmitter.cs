using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using RevZ.Core.IR;
using static RevZ.Core.AST.ASTBuilder.Steps.AstControlFlowAnalysis;

namespace RevZ.Core.AST.ASTBuilder.Steps;

internal sealed partial class AstFunctionEmitter(AstControlFlowAnalysis controlFlow, Func<ulong, string?>? resolveString,
    Func<Call, ImmutableArray<string>>? getCallComments = null)
{
    private readonly HashSet<BasicBlock> _inlinedLoopExits = [];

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
                return TranslateCall(symbolTable, call, arguments);

            case StringLiteralValue v:
                return new StringLiteral(v.Text);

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

                    sym = new Symbol(SymbolKind.Variable, v.ToString(), v.Type);
                    symbolTable.Add(sym);
                    return new IdentifierNode(sym);
                }

            default:
                throw new NotImplementedException($"{val.GetType().Name}: {val}");
        }
    }

    private CallFunctionNode TranslateCall(SymbolTable symbols, Call call, ImmutableArray<Node> arguments,
        Symbol? result = null)
    {
        var node = call.FunctionTarget is { } target
            ? new CallFunctionNode(symbols.Get(target.Name), null, arguments, result)
            : new CallFunctionNode(null, Translate(symbols, call.Target), arguments, result);
        return node with { Comments = getCallComments?.Invoke(call) ?? [] };
    }

    private Node TranslateArgument(SymbolTable syms, Value argument, List<Node>? declarations = null)
    {
        if (argument is Const { Immediate: >= 0 } constant
            && resolveString?.Invoke((ulong)constant.Immediate) is { } text)
        {
            return new StringLiteral(text);
        }

        if (argument is StringLiteralValue stringValue)
        {
            if (declarations == null)
                return new StringLiteral(stringValue.Text);

            var name = "text";
            for (var suffix = 2; syms.Get(name) != null; suffix++)
                name = $"text{suffix}";

            var symbol = new Symbol(SymbolKind.Variable, name, stringValue.Type);
            syms.Add(symbol);
            declarations.Add(new VarDeclNode(
                symbol,
                true,
                new StringLiteral(stringValue.Text)));
            return new IdentifierNode(symbol);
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
                    Node Operand(Value value)
                    {
                        var translated = Translate(symbolTable, value);
                        return v.Signed && v.Op is not (Comparison.Operand.Equal or Comparison.Operand.NotEqual)
                            ? new CastNode(new IntType(true, value.Type.Size), translated)
                            : translated;
                    }

                    var condition = new ConditionNode(
                        v.Op,
                        Operand(v.Lhs),
                        Operand(v.Rhs)
                    );

                    var sym = symbolTable.Get(v.Result.ToString());
                    if (sym != null)
                        return new AssignNode(new IdentifierNode(sym), condition);

                    sym = new(SymbolKind.Variable, v.Result.ToString(), v.Result.Type);
                    symbolTable.Add(sym);

                    // Comparisons are re-evaluated by the loop tail.
                    return new VarDeclNode(sym, false, condition);
                }
            case Syscall v:
                {
                    var result = symbolTable.GetOrAdd(new Symbol(SymbolKind.Variable,
                        v.Result.ToString(), v.Result.Type));
                    return new CallFunctionNode(new Symbol(SymbolKind.Function, "__syscall", v.Result.Type),
                        null, v.Operands.Select(operand => Translate(symbolTable, operand)).ToImmutableArray(),
                        v.Result.UsedBy.Count > 0 ? result : null);
                }
            case Call v:
                {
                    var declarations = new List<Node>();
                    var arguments = v.Arguments
                        .Select(argument => TranslateArgument(symbolTable, argument, declarations))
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

                    var call = TranslateCall(symbolTable, v, arguments, result);

                    if (declarations.Count == 0)
                        return call;

                    declarations.Add(call);
                    return new BlockNode(symbolTable, declarations.ToImmutableArray());
                }
            case BinaryOperation v:
                {
                    var sym = symbolTable.Get(v.Result.ToString());
                    var node = new BinaryOperationNode(
                            v.Op,
                            Translate(symbolTable, v.Lhs),
                            v.Op is BinaryOperation.Operator.LShift or BinaryOperation.Operator.RShift
                                or BinaryOperation.Operator.RShiftLogical && v.Rhs is Const shift
                                ? new NumberLiteral(shift.Immediate) : Translate(symbolTable, v.Rhs)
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
                return TranslateNodeAssignment(symbolTable, v.Result,
                    new CastNode(new IntType(true, v.Int.Type.Size), Translate(symbolTable, v.Int)));
            case Select v:
                return TranslateNodeAssignment(symbolTable, v.Result, new ConditionalExpressionNode(
                    Translate(symbolTable, v.Condition), Translate(symbolTable, v.TrueValue), Translate(symbolTable, v.FalseValue)));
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

            case Return ir:
                return new ReturnNode(ir.Value == null ? null : Translate(symbolTable, ir.Value));

            case Unreachable:
                return new UnreachableNode();

            default:
                throw new NotImplementedException($"{instr.GetType().Name}: {instr}");
        }
    }

    private Node TranslateValueAssignment(SymbolTable syms, NamedValue result, Value source)
        => TranslateNodeAssignment(syms, result, Translate(syms, source));

    private static Node TranslateNodeAssignment(SymbolTable syms, NamedValue result, Node value)
    {
        var symbol = syms.Get(result.ToString());
        if (symbol is not null)
            return new AssignNode(new IdentifierNode(symbol), value);

        symbol = new Symbol(SymbolKind.Variable, result.ToString(), result.Type);
        syms.Add(symbol);
        return new VarDeclNode(symbol, false, value);
    }

    private static LabelNode CreateLabel(SymbolTable syms, BasicBlock block)
        => new(syms.GetOrAdd(new Symbol(SymbolKind.Label, block.GetLabel(), new VoidType())));

    private List<Node> BuildFunctionNodes(SymbolTable syms, IR.Function func)
    {
        var loopsByStart = controlFlow.LoopsByStart;
        var nodes = new List<Node>();
        EmitRange(syms, func, 0, func.Blocks.Count - 1, loopsByStart, nodes, new HashSet<BasicBlock>(), null);
        return nodes;
    }

    private void EmitRange(
        SymbolTable syms,
        IR.Function func,
        int start,
        int end,
        IReadOnlyDictionary<int, AstLoopRegion> loopsByStart,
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
        AstLoopRegion loop,
        IReadOnlyDictionary<int, AstLoopRegion> loopsByStart,
        List<Node> nodes,
        IReadOnlySet<BasicBlock> enclosingHeaders)
    {
        var header = loop.Header;

        if (TryEmitNaturalLoop(syms, func, loop, out var naturalLoop, out _))
        {
            nodes.Add(naturalLoop);
            var body = loop.Body;

            for (var index = loop.Start; index <= loop.End; index++)
                if (!body.Contains(func.Blocks[index]))
                    EmitBlock(syms, func, index, loop.End, loopsByStart, nodes, enclosingHeaders, null);

            return;
        }

        if (header.Terminator.Item1 is Branch)
        {
            nodes.Add(CreateLabel(syms, header));
            var body = new List<Node>();
            AddTranslatedInstructions(body, syms, header.Instructions);
            var headers = new HashSet<BasicBlock>(enclosingHeaders) { header };
            EmitRange(syms, func, loop.Start + 1, loop.End, loopsByStart, body, headers, loop.ImplicitBackEdge);
            nodes.Add(new WhileStmtNode(null, new BlockNode(syms, body.ToImmutableArray())));
            return;
        }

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
            AddTranslatedInstructions(nodes, syms, header.Instructions);
            bodyNodes.Add(Translate(syms, branch));

            if (header == func.Blocks[loop.Start])
            EmitLoopRange(syms, func, loop, loop.Start + 1, loop.End, loopsByStart, bodyNodes, bodyHeaders, null);
            else
                EmitLoopRange(syms, func, loop, loop.Start, loop.End - 1, loopsByStart, bodyNodes, bodyHeaders, null);

            nodes.Add(new WhileStmtNode(null, new BlockNode(syms, bodyNodes.ToImmutableArray())));
            return;
        }

        // Keep a side-effecting entry header inside the loop and model its exit as break.
        if (loop.ExitBlock != null
            && header.Instructions.Count > 0)
        {
            AddTranslatedInstructions(bodyNodes, syms, header.Instructions);
            Node exitCondition = Translate(syms, branch.Cmp);
            if (!loop.NegateCondition)
                exitCondition = new LogicalNotNode(exitCondition);
            bodyNodes.Add(new IfStmtNode(exitCondition, new BreakStmtNode(), null));

            if (header == func.Blocks[loop.Start])
                EmitLoopRange(syms, func, loop, loop.Start + 1, loop.End, loopsByStart, bodyNodes, bodyHeaders, loop.ImplicitBackEdge);
            else
                EmitLoopRange(syms, func, loop, loop.Start, loop.End - 1, loopsByStart, bodyNodes, bodyHeaders, loop.ImplicitBackEdge);
            nodes.Add(new WhileStmtNode(null, new BlockNode(syms, bodyNodes.ToImmutableArray())));

            var exitIndex = func.Blocks.IndexOf(loop.ExitBlock);
            if (exitIndex > loop.Start && exitIndex <= loop.End)
                EmitBlock(syms, func, exitIndex, exitIndex, loopsByStart, nodes, enclosingHeaders, null);
            return;
        }

        AddTranslatedInstructions(nodes, syms, header.Instructions);
        Node condition = Translate(syms, branch.Cmp);
        if (loop.NegateCondition)
            condition = new LogicalNotNode(condition);

        if (header == func.Blocks[loop.Start])
            EmitLoopRange(syms, func, loop, loop.Start + 1, loop.End, loopsByStart, bodyNodes, bodyHeaders, loop.ImplicitBackEdge);
        else
            EmitLoopRange(syms, func, loop, loop.Start, loop.End - 1, loopsByStart, bodyNodes, bodyHeaders, loop.ImplicitBackEdge);

        // Re-evaluate the header at the end of the body.
        if (loop.ImplicitBackEdge != null)
            AddTranslatedInstructions(bodyNodes, syms, header.Instructions);

        nodes.Add(new WhileStmtNode(condition, new BlockNode(syms, bodyNodes.ToImmutableArray())));

        if (loop.ExitBlock is { } exitBlock)
        {
            var exitIndex = func.Blocks.IndexOf(exitBlock);
            if (exitIndex > loop.Start && exitIndex <= loop.End)
                EmitBlock(syms, func, exitIndex, exitIndex, loopsByStart, nodes, enclosingHeaders, null);
        }
    }

    private bool TryEmitNaturalLoop(SymbolTable syms, IR.Function func, AstLoopRegion layout,
        out WhileStmtNode statement, out BasicBlock? continuation, ISet<BasicBlock>? emittedBlocks = null,
        bool structureFunction = false)
    {
        statement = null!;
        continuation = null;
        var loop = layout.Loop;

        if (!structureFunction && !ReferenceEquals(layout.Header, func.Blocks[layout.Start]))
            return false;

        var body = layout.Body;
        var follow = structureFunction ? controlFlow.FindLoopContinuation(layout) : layout.Continuation;
        var path = new HashSet<BasicBlock>();
        var emitted = new HashSet<BasicBlock>();
        var repeatablePrefixes = new Dictionary<BasicBlock, ImmutableArray<Node>>();
        var inlinedExits = new HashSet<BasicBlock>();
        var previousInlinedExits = _inlinedLoopExits.ToHashSet();
        var budget = 4096;
        var loopSymbols = new SymbolTable(syms);

        bool Emit(BasicBlock block, List<Node> output, bool entry = false, BasicBlock? stop = null)
        {
            if (ReferenceEquals(block, stop))
                return true;

            if (!entry && ReferenceEquals(block, loop.Header))
            {
                output.Add(new ContinueStmtNode());
                return true;
            }

            if (ReferenceEquals(block, follow))
            {
                output.Add(new BreakStmtNode());
                return true;
            }

            if (!body.Contains(block) && !controlFlow.CanInlineLoopExit(block, layout, inlinedExits))
            {
                if (block.Instructions.Count == 0 && block.Terminator.Item1 is Return or Unreachable)
                {
                    output.Add(Translate(loopSymbols, block.Terminator.Item1));
                    return true;
                }

                // A shared exit must keep one definition in the containing function.
                if (structureFunction)
                    return false;

                output.Add(new GotoNode(new IdentifierNode(CreateLabel(syms, block).Symbol)));
                return true;
            }

            if (!emitted.Add(block))
            {
                if (structureFunction && block.Terminator.Item1 is Branch { BlockTarget: { } target }
                    && (ReferenceEquals(target, stop) || ReferenceEquals(target, loop.Header) || ReferenceEquals(target, follow))
                    && repeatablePrefixes.TryGetValue(block, out var prefix))
                {
                    output.AddRange(prefix);
                    return Emit(target, output, stop: stop);
                }

                output.Add(new GotoNode(new IdentifierNode(CreateLabel(loopSymbols, block).Symbol)));
                return true;
            }

            if (--budget < 0 || !path.Add(block))
                return false;

            output.Add(CreateLabel(loopSymbols, block));
            var nested = controlFlow.FindNestedLoop(block, layout);

            if (nested is not null)
            {
                var nestedSuccess = controlFlow.TryGetLoop(nested.Header, out var nestedLayout)
                    && TryEmitNaturalLoop(loopSymbols, func, nestedLayout, out var nestedStatement, out var nestedContinuation,
                        emitted, structureFunction)
                    && EmitNested(nestedStatement, nestedContinuation, output, stop);
                path.Remove(block);
                return nestedSuccess;
            }

            if (!body.Contains(block))
                inlinedExits.Add(block);

            var prefixStart = output.Count;
            AddTranslatedInstructions(output, loopSymbols, block.Instructions);

            if (block.Instructions.All(pair => pair.Item1 is not (Call or Syscall)
                    && (pair.Item1 is not InstructionValue value || value.Result.UsedBy.All(user =>
                        ReferenceEquals(user, block.Terminator.Item1) || block.Instructions.Any(candidate => ReferenceEquals(candidate.Item1, user))))))
                repeatablePrefixes[block] = output.Skip(prefixStart).ToImmutableArray();

            var success = false;

            switch (block.Terminator.Item1)
            {
                case Branch { BlockTarget: { } target }:
                    success = Emit(target, output, stop: stop);
                    break;
                case CBranch { TrueTarget: { } trueTarget, FalseTarget: { } falseTarget } branch:
                    var trueNodes = new List<Node>();
                    var falseNodes = new List<Node>();
                    var join = controlFlow.FindJoin(trueTarget, falseTarget, follow, stop, path) ?? stop;

                    success = Emit(trueTarget, trueNodes, stop: join) && Emit(falseTarget, falseNodes, stop: join);

                    if (success)
                    {
                        Node condition = Translate(loopSymbols, branch.Cmp);

                        if (trueNodes.Count == 0 && falseNodes.Count > 0
                            || IsDirectLoopTransfer(falseNodes) && (!IsDirectLoopTransfer(trueNodes) || falseNodes.Count < trueNodes.Count))
                        {
                            condition = new LogicalNotNode(condition);
                            (trueNodes, falseNodes) = (falseNodes, trueNodes);
                        }

                        output.Add(new IfStmtNode(condition,
                            new BlockNode(loopSymbols, trueNodes.ToImmutableArray()),
                            falseNodes.Count == 0 || IsDirectLoopTransfer(trueNodes)
                                ? null : new BlockNode(loopSymbols, falseNodes.ToImmutableArray())));

                        if (IsDirectLoopTransfer(trueNodes))
                            output.AddRange(falseNodes);

                        if (join is not null && !ReferenceEquals(join, stop))
                            success = Emit(join, output, stop: stop);
                    }

                    break;
                case Return or Unreachable:
                    output.Add(Translate(loopSymbols, block.Terminator.Item1));
                    success = true;
                    break;
            }

            path.Remove(block);
            return success;
        }

        bool EmitNested(WhileStmtNode nested, BasicBlock? continuation, List<Node> output, BasicBlock? stop)
        {
            output.Add(nested);
            return continuation is null || Emit(continuation, output, stop: stop);
        }

        var nodes = new List<Node>();

        if (!Emit(loop.Header, nodes, entry: true))
        {
            _inlinedLoopExits.IntersectWith(previousInlinedExits);
            return false;
        }

        foreach (var terminal in inlinedExits)
            if (func.Blocks.Where(block => GetSuccessors(block).Contains(terminal))
                .All(block => body.Contains(block) || inlinedExits.Contains(block)))
                _inlinedLoopExits.Add(terminal);

        statement = new WhileStmtNode(null, new BlockNode(loopSymbols, nodes.ToImmutableArray()));
        continuation = follow;
        emittedBlocks?.UnionWith(emitted);
        return true;
    }

    private static bool IsDirectLoopTransfer(List<Node> nodes)
        => nodes.Count > 0 && nodes[^1] is BreakStmtNode or ContinueStmtNode or ReturnNode or UnreachableNode or GotoNode;

    private void EmitLoopRange(
        SymbolTable syms,
        IR.Function func,
        AstLoopRegion loop,
        int start,
        int end,
        IReadOnlyDictionary<int, AstLoopRegion> loopsByStart,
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
        AstLoopRegion loop,
        IReadOnlyDictionary<int, AstLoopRegion> loopsByStart,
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
        AddTranslatedInstructions(bodyNodes, loopSyms, header.Instructions);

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
        AddTranslatedInstructions(bodyNodes, loopSyms, latch.Instructions);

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
        IReadOnlyDictionary<int, AstLoopRegion> loopsByStart)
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
        AddTranslatedInstructions(nodes, syms, current.Instructions);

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
        IReadOnlyDictionary<int, AstLoopRegion> loopsByStart)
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
        IReadOnlyDictionary<int, AstLoopRegion> loopsByStart)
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
        IReadOnlyDictionary<int, AstLoopRegion> loopsByStart)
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

    private void AddTranslatedInstructions(
        List<Node> nodes,
        SymbolTable syms,
        IEnumerable<(Instruction, ulong)> instructions)
    {
        foreach (var (instruction, _) in instructions)
        {
            var translated = Translate(syms, instruction);
            if (translated is BlockNode { SymbolTable: var blockSymbols }
                && ReferenceEquals(blockSymbols, syms))
            {
                nodes.AddRange(((BlockNode)translated).Nodes);
            }
            else
            {
                nodes.Add(translated);
            }
        }
    }

    private void EmitBlock(
        SymbolTable syms,
        IR.Function func,
        int blockIndex,
        int rangeEnd,
        IReadOnlyDictionary<int, AstLoopRegion> loopsByStart,
        List<Node> nodes,
        IReadOnlySet<BasicBlock> enclosingHeaders,
        BasicBlock? implicitBackEdge)
    {
        var block = func.Blocks[blockIndex];
        if (_inlinedLoopExits.Contains(block))
            return;

        nodes.Add(CreateLabel(syms, block));
        AddTranslatedInstructions(nodes, syms, block.Instructions);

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

    private static void AddUnboundValueDeclarations(SymbolTable syms, IR.Function func, List<Node> nodes)
    {
        var definitions = new HashSet<NamedValue>();
        var uses = new HashSet<NamedValue>();
        var definitionCounts = new Dictionary<NamedValue, int>(ReferenceEqualityComparer.Instance);
        var escapesLoop = new HashSet<NamedValue>(ReferenceEqualityComparer.Instance);
        foreach (var loop in func.Loops)
        {
            var instructions = loop.Body.SelectMany(block => block.Instructions.Select(pair => pair.Item1)
                .Append(block.Terminator.Item1)).ToHashSet(ReferenceEqualityComparer.Instance);
            foreach (var definition in instructions.OfType<InstructionValue>())
                if (definition.Result.UsedBy.Any(user => !instructions.Contains(user)))
                    escapesLoop.Add(definition.Result);
        }

        foreach (var block in func.Blocks)
        {
            foreach (var (instruction, _) in block.Instructions)
            {
                if (instruction is InstructionValue value)
                {
                    definitions.Add(value.Result);
                    definitionCounts[value.Result] = definitionCounts.GetValueOrDefault(value.Result) + 1;
                }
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
                     .Where(value => (!definitions.Contains(value) || definitionCounts.GetValueOrDefault(value) > 1
                             || escapesLoop.Contains(value))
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

    public BlockNode Build(SymbolTable symbols, IR.Function function)
    {
        var structuredSymbols = new SymbolTable(symbols);
        var structuredNodes = new List<Node>();
        AddUnboundValueDeclarations(structuredSymbols, function, structuredNodes);

        if (TryEmitStructuredFunction(structuredSymbols, function, structuredNodes))
            return new BlockNode(structuredSymbols, structuredNodes.ToImmutableArray());

        var nodes = new List<Node>();
        AddUnboundValueDeclarations(symbols, function, nodes);
        nodes.AddRange(BuildFunctionNodes(symbols, function));
        return new BlockNode(symbols, nodes.ToImmutableArray());
    }
}
