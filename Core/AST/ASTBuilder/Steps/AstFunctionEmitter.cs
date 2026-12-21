using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder.Steps;

internal sealed partial class AstFunctionEmitter(AstControlFlowAnalysis controlFlow, Func<ulong, string?>? resolveString,
    Func<Call, ImmutableArray<string>>? getCallComments = null)
{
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
        return node with
        {
            Comments = getCallComments?.Invoke(call) ?? [],
            ParameterTypes = call.FunctionTarget is { HasSignature: true } function
                ? function.Parameters.Select(parameter => parameter.Item1).ToImmutableArray() : [],
        };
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
                    var call = new CallFunctionNode(new Symbol(SymbolKind.Function, "__syscall", v.Result.Type),
                        null, v.Operands.Select(operand => Translate(symbolTable, operand)).ToImmutableArray(),
                        v.Result.UsedBy.Count > 0 ? result : null);
                    // Linux x64 exit and exit_group consume a 32-bit status.
                    if (v.Result.Type.Size == TypeInfo.Bit64
                        && v.Operands is [Const { Immediate: 60 or 231 }, _])
                        call = call with
                        {
                            ParameterTypes = [new IntType(false, TypeInfo.Bit64), new IntType(true, TypeInfo.Bit32)]
                        };

                    return call;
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
                    var source = v.Lhs is Const ? v.Rhs : v.Lhs;
                    var mask = v.Lhs is Const ? v.Lhs : v.Rhs;
                    if (v.Op == BinaryOperation.Operator.And
                        && source.Type is IntType { Size: TypeInfo.Bit8 or TypeInfo.Bit16 or TypeInfo.Bit32 } type
                        && v.Result.Type is IntType && type.Size == v.Result.Type.Size
                        && mask is Const constant && constant.Size >= type.Size
                        && constant.Immediate == (1L << (type.Size * 8)) - 1)
                        return TranslateValueAssignment(symbolTable, v.Result, source);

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
        var nodes = new List<Node>();
        var emitted = new HashSet<BasicBlock>();

        for (var index = 0; index < func.Blocks.Count; index++)
        {
            var block = func.Blocks[index];
            if (emitted.Contains(block))
                continue;

            var next = index + 1 < func.Blocks.Count ? func.Blocks[index + 1] : null;
            if (controlFlow.TryGetLoop(block, out var layout) && !layout.Body.Overlaps(emitted)
                && TryEmitNaturalLoop(syms, layout, out var loop, out var follow, emitted))
            {
                nodes.Add(loop);
                // A break follows a CFG edge, which need not be next in address order.
                if (follow != null && !ReferenceEquals(follow, func.Blocks.Skip(index + 1).FirstOrDefault(b => !emitted.Contains(b))))
                    nodes.Add(new GotoNode(new IdentifierNode(CreateLabel(syms, follow).Symbol)));
                continue;
            }

            emitted.Add(block);
            nodes.Add(CreateLabel(syms, block));
            AddTranslatedInstructions(nodes, syms, block.Instructions);
            if (block.Terminator.Item1 is Branch { BlockTarget: { } target }
                && ReferenceEquals(target, next) && !emitted.Contains(target))
                continue;

            nodes.Add(Translate(syms, block.Terminator.Item1));
        }

        return nodes;
    }

    private bool TryEmitNaturalLoop(SymbolTable syms, AstLoopRegion layout,
        out WhileStmtNode statement, out BasicBlock? continuation, ISet<BasicBlock> emittedBlocks,
        bool structureFunction = false, BasicBlock? enclosingJoin = null)
    {
        statement = null!;
        continuation = null;
        var loop = layout.Loop;

        var body = layout.Body;
        var follow = layout.Continuation;
        if (structureFunction && follow == null)
            follow = enclosingJoin != null && !body.Contains(enclosingJoin)
                ? enclosingJoin : controlFlow.FindLoopContinuation(layout);
        var path = new HashSet<BasicBlock>();
        var emitted = new HashSet<BasicBlock>();
        var repeatablePrefixes = new Dictionary<BasicBlock, ImmutableArray<Node>>();
        var inlinedExits = new HashSet<BasicBlock>();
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

            if (!body.Contains(block) && (!structureFunction || !controlFlow.CanInlineLoopExit(block, layout, inlinedExits)))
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

            if (--budget < 0 || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()
                || !path.Add(block))
                return false;

            if (controlFlow.TryGetLoop(block, out var nestedLayout) && !ReferenceEquals(nestedLayout, layout)
                && nestedLayout.Body.IsSubsetOf(body))
            {
                var nestedBlocks = new HashSet<BasicBlock>();
                var nestedSuccess = TryEmitNaturalLoop(loopSymbols, nestedLayout, out var nestedStatement,
                    out var nestedContinuation, nestedBlocks, structureFunction);
                if (nestedSuccess)
                {
                    if (nestedBlocks.Any(candidate => !ReferenceEquals(candidate, block) && emitted.Contains(candidate)))
                        return false;

                    emitted.UnionWith(nestedBlocks);
                    nestedSuccess = EmitNested(nestedStatement, nestedContinuation, output, stop);
                }
                path.Remove(block);
                return nestedSuccess;
            }

            output.Add(CreateLabel(loopSymbols, block));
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
            return false;

        statement = new WhileStmtNode(null, new BlockNode(loopSymbols, nodes.ToImmutableArray()));
        continuation = follow;
        emittedBlocks.UnionWith(emitted);
        return true;
    }

    private static bool IsDirectLoopTransfer(List<Node> nodes)
        => nodes.Count > 0 && nodes[^1] is BreakStmtNode or ContinueStmtNode or ReturnNode or UnreachableNode or GotoNode;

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
