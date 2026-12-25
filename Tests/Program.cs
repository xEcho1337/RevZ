using RevZ.Core.AST;
using RevZ.Core.AST.ASTBuilder.Steps;
using RevZ.Core.Decompilation;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.Elf;
using RevZ.Core.Elf.Parser;
using RevZ.Core.IR;
using RevZ.RegressionTests;

var failures = new List<string>();
var passed = 0;
void Test(string name, Action action)
{
    try
    {
        action();
        Console.WriteLine($"PASS: {name}");
        passed++;
    }
    catch (Exception error)
    {
        failures.Add(name);
        Console.Error.WriteLine($"FAIL: {name}: {error}");
    }
}
void Assert(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

InstructionPatching.Run(Test, Assert);
IntelInstructionAssembly.Run(Test, Assert);
OnDemandDecompilation.Run(Test, Assert);
ComparisonSimplification.Run(Test, Assert);
AliasSimplification.Run(Test, Assert);
SelectSimplification.Run(Test, Assert);
CallResultTypes.Run(Test, Assert);
StackAnalysis.Run(Test, Assert);
ControlFlowGraphs.Run(Test, Assert, args.Contains("--extended-cfg"));
WorldgenControlFlow.Run(Test, Assert);
WorldgenTraceControlFlow.Run(Test, Assert);
AiModelDiscovery.Run(Test, Assert);
RenameEditing.Run(Test, Assert);
CodeEditing.Run(Test, Assert);
MarkdownRendering.Run(Test, Assert);
OverlayDialogs.Run(Test, Assert);
ReasoningSlider.Run(Test, Assert);
ModelPickerSelection.Run(Test, Assert);
StackFrames.Run(Test, Assert);
StackFrameView.Run(Test, Assert);

Test("Disassembly preserves register widths", () =>
{
    using var decoder = Gee.External.Capstone.CapstoneDisassembler.CreateX86Disassembler(
        Gee.External.Capstone.X86.X86DisassembleMode.LittleEndian);
    decoder.EnableInstructionDetails = true;
    var cases = new (string Hex, string Register, byte Size)[]
    {
        ("85C0", "eax", 4), ("4885C0", "rax", 8),
        ("6685C0", "ax", 2), ("84C0", "al", 1), ("84E4", "ah", 1),
        ("85DB", "ebx", 4), ("85C9", "ecx", 4), ("85D2", "edx", 4),
        ("85F6", "esi", 4), ("85FF", "edi", 4), ("85E4", "esp", 4), ("85ED", "ebp", 4)
    };
    foreach (var (hex, register, size) in cases)
    {
        var bytes = Convert.FromHexString(hex);
        var instruction = RevZ.Core.Decompilation.x86.AsmInstruction.Translate(
            decoder.Disassemble(bytes, 0x12AB).Single());
        Assert(instruction.Mnemonic == "test" && instruction.Address == 0x12AB,
            $"{hex}: instruction or address changed.");
        Assert(instruction.Operands.Length == 2 && instruction.Operands.All(operand =>
                operand is RevZ.Core.RegisterOperand actual && actual.Formatted == register && actual.Size == size),
            $"{hex}: expected test {register}, {register} with {size}-byte operands.");
    }
});

Symbol Label(string name) => new(SymbolKind.Label, name, new VoidType());
Node Go(Symbol label) => new GotoNode(new IdentifierNode(label));
Node Call(string name) => new CallFunctionNode(new Symbol(SymbolKind.Function, name, new VoidType()), null, []);
BlockNode Block(params Node[] nodes) => new(new SymbolTable(null), [.. nodes]);
var condition = new IdentifierNode(new Symbol(SymbolKind.FunctionParam, "condition", new IntType(false, 8)));
BlockNode Apply(BlockNode body, params IAstStep[] steps)
{
    var context = new AstFunctionContext(new Function("test", 0), body.SymbolTable, body);
    AstPipeline.Run(context, steps);
    return context.Body;
}
void Equivalent(BlockNode before, BlockNode after)
{
    foreach (var input in new[] { 0, 1 })
    {
        var original = new AstExecution(before, input);
        var rewritten = new AstExecution(after, input);
        Assert(original.Calls.SequenceEqual(rewritten.Calls), $"Input {input}: [{string.Join(",", original.Calls)}] became [{string.Join(",", rewritten.Calls)}]");
        Assert(original.ReturnValue == rewritten.ReturnValue, $"Input {input}: return {original.ReturnValue} became {rewritten.ReturnValue}");
    }
}

Test("Collapsing nested labels retargets jumps from sibling branches", () =>
{
    var first = Label("FIRST");
    var second = Label("SECOND");
    foreach (var target in new[] { first, second })
    {
        var body = Block(new IfStmtNode(condition, Go(target),
            Block(new LabelNode(first), new LabelNode(second), Call("shared"))), new ReturnNode(new NumberLiteral(7)));
        Equivalent(body, Apply(body, new CollapseConsecutiveLabelsStep()));
    }
});

Test("An alias declared inside a branch stays available at a shared label", () =>
{
    var target = Label("SHARED");
    var value = new Symbol(SymbolKind.Variable, "saved", new IntType(false, 8));
    var read = new IdentifierNode(value);
    var body = Block(new IfStmtNode(condition, Block(new VarDeclNode(value, false, new NumberLiteral(7)),
        Call("marker"), new IfStmtNode(read, Go(target), null)), new ReturnNode(new NumberLiteral(3))),
        new LabelNode(target), new ReturnNode(read));
    var rewritten = Apply(body, new HoistEscapingDeclarationsStep(), new InlineAddressAliasesStep());
    Equivalent(body, rewritten);
    Assert(rewritten.Nodes[0] is VarDeclNode { Symbol.Name: "saved" }, "The label needs function-scope storage.");
});

Test("Inlining preserves implicit incoming edges", () =>
{
    var first = Label("FIRST");
    var target = Label("TARGET");
    var body = Block(new IfStmtNode(condition, Go(target), Go(first)),
        new LabelNode(first), Call("first"), new LabelNode(target), Call("target"), new ReturnNode(new NumberLiteral(7)));
    Equivalent(body, Apply(body, new InlineUniqueGotoTargetsStep()));
});

Test("Loop tail continue disappears while an early continue still skips the tail", () =>
{
    var counter = new IdentifierNode(new Symbol(SymbolKind.Variable, "counter", new IntType(false, 8)));
    var body = Block(new VarDeclNode(counter.Symbol, false, new NumberLiteral(3)),
        new WhileStmtNode(new ConditionNode(Comparison.Operand.Greater, counter, new NumberLiteral(0)),
            Block(new AssignNode(counter, new BinaryOperationNode(BinaryOperation.Operator.Sub, counter, new NumberLiteral(1))),
                new IfStmtNode(condition, new ContinueStmtNode(), null), Call("tail"), new ContinueStmtNode())),
        new ReturnNode(counter));
    var after = Apply(body, new StructureControlFlowStep());
    Equivalent(body, after);
    var source = new SourceCodeBuilder().Build(after);
    Assert(source.Split("continue;").Length == 2, "Only the early continue should remain.");
});

Test("Continue at the end of both final branches is implicit", () =>
{
    var counter = new IdentifierNode(new Symbol(SymbolKind.Variable, "counter", new IntType(false, 8)));
    var body = Block(new VarDeclNode(counter.Symbol, false, new NumberLiteral(3)),
        new WhileStmtNode(new ConditionNode(Comparison.Operand.Greater, counter, new NumberLiteral(0)),
            Block(new AssignNode(counter, new BinaryOperationNode(BinaryOperation.Operator.Sub, counter, new NumberLiteral(1))),
                new IfStmtNode(condition, Block(Call("first"), new ContinueStmtNode()),
                    Block(Call("second"), new ContinueStmtNode())))), new ReturnNode(counter));
    var after = Apply(body, new StructureControlFlowStep());
    Equivalent(body, after);
    Assert(!new SourceCodeBuilder().Build(after).Contains("continue;"), "The final branch retained an implicit continue.");
});

Test("An inner loop's continue remains when it skips work in that loop", () =>
{
    var outer = new IdentifierNode(new Symbol(SymbolKind.Variable, "outer", new IntType(false, 8)));
    var inner = new IdentifierNode(new Symbol(SymbolKind.Variable, "inner", new IntType(false, 8)));
    var body = Block(new VarDeclNode(outer.Symbol, false, new NumberLiteral(2)),
        new VarDeclNode(inner.Symbol, false, new NumberLiteral(0)),
        new WhileStmtNode(new ConditionNode(Comparison.Operand.Greater, outer, new NumberLiteral(0)),
            Block(new AssignNode(outer, new BinaryOperationNode(BinaryOperation.Operator.Sub, outer, new NumberLiteral(1))),
                new AssignNode(inner, new NumberLiteral(2)),
                new WhileStmtNode(new ConditionNode(Comparison.Operand.Greater, inner, new NumberLiteral(0)),
                    Block(new AssignNode(inner, new BinaryOperationNode(BinaryOperation.Operator.Sub, inner, new NumberLiteral(1))),
                        new IfStmtNode(condition, new ContinueStmtNode(), null), Call("inner_tail"))),
                Call("outer_tail"), new ContinueStmtNode())), new ReturnNode(outer));
    var after = Apply(body, new StructureControlFlowStep());
    Equivalent(body, after);
    Assert(new SourceCodeBuilder().Build(after).Split("continue;").Length == 2, "A continue changed its enclosing loop.");
});

Test("Inlining preserves outgoing fallthrough", () =>
{
    var alternate = Label("ALTERNATE");
    var target = Label("TARGET");
    var end = Label("END");
    var body = Block(new IfStmtNode(condition, Go(target), Go(alternate)),
        new LabelNode(alternate), Call("alternate"), Go(end),
        new LabelNode(target), Call("target"), new LabelNode(end), Call("end"), new ReturnNode(new NumberLiteral(7)));
    Equivalent(body, Apply(body, new InlineUniqueGotoTargetsStep()));
});

Test("Inlining counts references outside nested blocks", () =>
{
    var target = Label("TARGET");
    var body = Block(Go(target), Block(new IfStmtNode(condition, Go(target), new ReturnNode(new NumberLiteral(9))),
        new LabelNode(target), new ReturnNode(new NumberLiteral(7))));
    Equivalent(body, Apply(body, new InlineUniqueGotoTargetsStep()));
});

Test("Terminal labels preserve return values", () =>
{
    var target = Label("RETURN");
    var body = Block(Go(target), new LabelNode(target), new ReturnNode(new NumberLiteral(42)));
    Equivalent(body, Apply(body, new InlineTerminalLabelsStep()));
});

Test("Alias inlining preserves a snapshot of a subsequently changed parameter", () =>
{
    var parameter = new Symbol(SymbolKind.FunctionParam, "param0", new IntType(false, 8));
    var snapshot = new Symbol(SymbolKind.Variable, "snapshot", new IntType(false, 8));
    var body = Block(new VarDeclNode(snapshot, false, new BinaryOperationNode(BinaryOperation.Operator.And,
            new IdentifierNode(parameter), new NumberLiteral(0xFFFFFFFF))),
        new AssignNode(new IdentifierNode(parameter), new NumberLiteral(0)), new ReturnNode(new IdentifierNode(snapshot)));
    Equivalent(body, Apply(body, new InlineAddressAliasesStep()));
});

Test("Terminal labels preserve fallthrough returns", () =>
{
    var other = Label("OTHER");
    var target = Label("RETURN");
    var later = Label("LATER");
    var body = Block(new IfStmtNode(condition, Go(target), Go(other)), new LabelNode(other), Call("other"),
        new LabelNode(target), new ReturnNode(new NumberLiteral(42)), new LabelNode(later), Call("wrong"), new ReturnNode(new NumberLiteral(9)));
    Equivalent(body, Apply(body, new InlineTerminalLabelsStep()));
});

Test("Terminal labels rewrite jumps from loops", () =>
{
    var target = Label("RETURN");
    var body = Block(new WhileStmtNode(null, Block(Go(target))), Go(target),
        new LabelNode(target), new ReturnNode(new NumberLiteral(42)));
    Equivalent(body, Apply(body, new InlineTerminalLabelsStep()));
});

Test("Terminal labels inside loop branches rewrite references from sibling branches", () =>
{
    var target = Label("NESTED_RETURN");
    var body = Block(new WhileStmtNode(null, Block(new IfStmtNode(condition,
        Block(Go(target)), Block(new LabelNode(target), new ReturnNode(new NumberLiteral(42)))))));
    var after = Apply(body, new InlineTerminalLabelsStep(), new RemoveUnreferencedLabelsStep());
    Equivalent(body, after);
    var source = new SourceCodeBuilder().Build(after);
    Assert(!source.Contains("goto ") && !source.Contains("NESTED_RETURN"), "A nested return needs no goto or label.");
});

Test("Terminal labels resolve backward return chains inside loops", () =>
{
    var first = Label("FIRST_RETURN");
    var second = Label("SECOND_RETURN");
    var body = Block(new WhileStmtNode(null, Block(Go(second),
        new LabelNode(first), new ReturnNode(new NumberLiteral(42)),
        new LabelNode(second), Go(first))));
    var after = Apply(body, new InlineTerminalLabelsStep(), new RemoveUnreferencedLabelsStep());
    Equivalent(body, after);
    var source = new SourceCodeBuilder().Build(after);
    Assert(!source.Contains("goto ") && !source.Contains("RETURN"), "Return chains must be resolved to completion.");
});

Test("Terminal labels recognize a return wrapped in a block", () =>
{
    var target = Label("WRAPPED_RETURN");
    var body = Block(Go(target), new LabelNode(target), Block(new ReturnNode(new NumberLiteral(42))));
    var after = Apply(body, new InlineTerminalLabelsStep(), new RemoveUnreferencedLabelsStep());
    Equivalent(body, after);
    var source = new SourceCodeBuilder().Build(after);
    Assert(!source.Contains("goto ") && !source.Contains("WRAPPED_RETURN"), "A block wrapper must not prevent return inlining.");
});

foreach (var backward in new[] { false, true })
{
    Test($"Unique returning targets are inlined into loops (backward={backward})", () =>
    {
        var target = Label("RETURN_TARGET");
        var start = Label("LOOP_START");
        var loop = new WhileStmtNode(null, Block(Go(target)));
        var body = backward
            ? Block(Go(start), new LabelNode(target), Call("finish"), new ReturnNode(new NumberLiteral(42)),
                new LabelNode(start), loop, new ReturnNode(new NumberLiteral(9)))
            : Block(loop, new ReturnNode(new NumberLiteral(9)),
                new LabelNode(target), Call("finish"), new ReturnNode(new NumberLiteral(42)));
        var after = Apply(body, new InlineUniqueGotoTargetsStep(), new RemoveUnreferencedLabelsStep());
        Equivalent(body, after);
        var source = new SourceCodeBuilder().Build(after);
        Assert(!source.Contains("RETURN_TARGET"), "The loop jump and its unique terminal label must disappear.");
        Assert(source.Split("finish();").Length == 2, "The terminal block must be moved exactly once.");
    });
}

Test("Standalone label references print complete goto statements", () =>
{
    var target = Label("LABEL_1234");
    var source = new SourceCodeBuilder()
        .Build(Block(new IdentifierNode(target)));
    Assert(source.Contains("    goto LABEL_1234;\n}"), "A label reference must not run into the closing brace.");
});

Test("Flattened conditional label references print complete goto statements", () =>
{
    var target = Label("LABEL_1234");
    var body = Block(new IfStmtNode(condition, new ReturnNode(null),
        Block(new IfStmtNode(condition, new ReturnNode(null), null), new IdentifierNode(target))));
    var source = new SourceCodeBuilder().Build(body);
    Assert(source.Contains("goto LABEL_1234;\n"), "Conditional branches must preserve their jump syntax.");
});

Test("Inlining across nested loops preserves the enclosing break target", () =>
{
    var target = Label("OUTER_BREAK");
    var body = Block(new WhileStmtNode(null, Block(
        new WhileStmtNode(null, Block(Go(target))), new ReturnNode(new NumberLiteral(9)),
        new LabelNode(target), Call("finish"), new BreakStmtNode())),
        new ReturnNode(new NumberLiteral(42)));
    var after = Apply(body, new InlineUniqueGotoTargetsStep());
    Equivalent(body, after);
});

Test("Nested terminal labels preserve fallthrough side effects", () =>
{
    var target = Label("NESTED_RETURN");
    var body = Block(new WhileStmtNode(null, Block(new IfStmtNode(condition, Go(target), null),
        Call("fallthrough"), new LabelNode(target), new ReturnNode(new NumberLiteral(42)))));
    var after = Apply(body, new InlineTerminalLabelsStep(), new RemoveUnreferencedLabelsStep());
    Equivalent(body, after);
    var source = new SourceCodeBuilder().Build(after);
    Assert(!source.Contains("NESTED_RETURN"), "Inlining must remove the label while keeping its fallthrough return.");
});

foreach (var firstIsTrue in new[] { false, true })
{
    Test($"Conditional fallthrough is structured (firstIsTrue={firstIsTrue})", () =>
    {
        var optional = Label("OPTIONAL");
        var merge = Label("MERGE");
        var body = Block(new IfStmtNode(condition,
                new IdentifierNode(firstIsTrue ? optional : merge), new IdentifierNode(firstIsTrue ? merge : optional)),
            new LabelNode(optional), Call("optional"), new LabelNode(merge), Call("common"), new ReturnNode(new NumberLiteral(7)));
        var after = Apply(body, new StructureControlFlowStep(), new RemoveUnreferencedLabelsStep());
        Equivalent(body, after);
        Assert(after.Nodes[0] is IfStmtNode { False: null, True: BlockNode }, "Expected a one-sided if followed by the common continuation.");
    });
}

Test("Shared continuation labels remain reachable", () =>
{
    var first = Label("FIRST");
    var optional = Label("OPTIONAL");
    var merge = Label("MERGE");
    var body = Block(new IfStmtNode(condition, Go(merge), Go(first)), new LabelNode(first),
        new IfStmtNode(condition, new IdentifierNode(optional), new IdentifierNode(merge)),
        new LabelNode(optional), Call("optional"), new LabelNode(merge), Call("common"), new ReturnNode(new NumberLiteral(7)));
    Equivalent(body, Apply(body, new StructureControlFlowStep(), new RemoveUnreferencedLabelsStep()));
});

foreach (var entryIsTrue in new[] { false, true })
    foreach (var explicitGoto in new[] { false, true })
    {
        Test($"Join after a loop is structured (entryIsTrue={entryIsTrue}, explicitGoto={explicitGoto})", () =>
        {
            var entry = Label("LOOP_ENTRY");
            var join = Label("JOIN");
            Node Target(Symbol label) => explicitGoto ? Go(label) : new IdentifierNode(label);
            var enter = Block(Call("enter"), Target(entry));
            var skip = Block(Call("skip"), Target(join));
            var body = Block(new IfStmtNode(condition, entryIsTrue ? enter : skip, entryIsTrue ? skip : enter),
                new LabelNode(entry), new WhileStmtNode(null, Block(Call("loop"), new BreakStmtNode())),
                Go(join), new LabelNode(join), Call("common"), new ReturnNode(new NumberLiteral(7)));
            var after = Apply(body, new StructureControlFlowStep(), new RemoveUnreferencedLabelsStep());
            Equivalent(body, after);
            var source = new SourceCodeBuilder().Build(after);
            Assert(!source.Contains("goto ") && !source.Contains("JOIN:"), "A local join needs no goto or label.");
        });
    }

Test("Join structuring preserves an externally referenced entry", () =>
{
    var entry = Label("SHARED_ENTRY");
    var join = Label("JOIN");
    var body = Block(new IfStmtNode(condition, Go(entry), null),
        new IfStmtNode(condition, Block(Call("skip"), Go(join)), Go(entry)),
        new LabelNode(entry), Call("entry"), new LabelNode(join), new ReturnNode(new NumberLiteral(7)));
    Equivalent(body, Apply(body, new StructureControlFlowStep(), new RemoveUnreferencedLabelsStep()));
});

Test("Printing distinguishes stack values from stack addresses", () =>
{
    var stackBase = new IdentifierNode(new Symbol(SymbolKind.Variable, "rbp", new UnknownType(8)));
    var address = new BinaryOperationNode(BinaryOperation.Operator.Sub, stackBase, new NumberLiteral(8));
    var loaded = new StackSlotNode(address);
    Node Invoke(Node argument) => new CallFunctionNode(new Symbol(SymbolKind.Function, "consume", new VoidType()), null, [argument]);
    var source = new SourceCodeBuilder().Build(Block(Invoke(loaded), Invoke(address), Invoke(new MemAddressNode(address))));
    Assert(source.Contains("consume(stack_0x8);"), "A stack value must not gain address-of.");
    Assert(source.Split("consume(&stack_0x8);").Length == 2, "Only the actual stack address may gain address-of.");
});

Test("SSA stack-register versions preserve slot values, addresses and indexed accesses", () =>
{
    foreach (var name in new[] { "rbp", "rbp2", "rbp12", "rsp", "rsp2", "rsp12", "rbp_2", "rsp_2", "phi_rbp2", "phi_rsp2" })
    {
        var frame = new IdentifierNode(new Symbol(SymbolKind.Variable, name, new UnknownType(8)));
        var address = new BinaryOperationNode(BinaryOperation.Operator.Sub, frame, new NumberLiteral(8));
        Node Invoke(Node argument) => new CallFunctionNode(new Symbol(SymbolKind.Function, "consume", new VoidType()), null, [argument]);
        var source = new SourceCodeBuilder()
            .Build(Block(Invoke(new StackSlotNode(address)), Invoke(new MemAddressNode(address)), Invoke(address)));
        Assert(source.Split("consume(stack_0x8);").Length == 3, $"{name}: stack loads lost their slot identity.");
        Assert(source.Contains("consume(&stack_0x8);"), $"{name}: a stack address lost address-of.");

        var index = new IdentifierNode(new Symbol(SymbolKind.Variable, "index", new IntType(false, 8)));
        var indexed = new BinaryOperationNode(BinaryOperation.Operator.Sub,
            new BinaryOperationNode(BinaryOperation.Operator.Add, frame, index), new NumberLiteral(0x20));
        var indexedSource = new SourceCodeBuilder().Build(Block(Invoke(new StackSlotNode(indexed))));
        Assert(indexedSource.Contains("consume(stack_0x20[index]);"), $"{name}: indexed stack access was not recognized.");
    }

    foreach (var name in new[] { "rbx2", "rbp2buffer", "rspointer", "rbpx", "rbp٢" })
    {
        var address = new BinaryOperationNode(BinaryOperation.Operator.Sub,
            new IdentifierNode(new Symbol(SymbolKind.Variable, name, new UnknownType(8))), new NumberLiteral(8));
        Assert(!StackSlotNode.IsAddress(address), $"Unrelated variable {name} was treated as a stack register.");
    }
});

// The supplied main, with returning stubs to ensure control-flow preservation does not rely on noreturn guesses.
var mainBytes = Convert.FromHexString(
    "F30F1EFA554889E54883EC20897DEC488975E0488D3D5E210000E846FBFFFF837DEC017F0A" +
    "B800000000E8B3FFFFFF488B45E0488B4008488945F8488B45F84889C7E8F8FCFFFF84C0740A" +
    "B800000000E86FFFFFFFB800000000E883FFFFFFB800000000C9C3");
FunctionNode FixtureMain()
{
    var file = new ElfFile
    {
        Path = "main-control-flow-fixture",
        Is64Bit = true,
        IsLittleEndian = true,
        Architecture = ElfArch.x64
    };
    var text = new byte[0x1F0E - 0x1A0D];
    mainBytes.CopyTo(text, 0x1EA8 - 0x1A0D);
    new byte[] { 0x48, 0x8B, 0x07, 0xC3 }.CopyTo(text, 0);
    new byte[] { 0x0F, 0xB6, 0x07, 0xC3 }.CopyTo(text, 0x1BE7 - 0x1A0D);
    text[0x1E6C - 0x1A0D] = 0xC3;
    text[0x1E8A - 0x1A0D] = 0xC3;
    file.Sections.Add(new ElfSection(new ElfSectionHeader(), "", []));
    file.Sections.Add(new ElfSection(new ElfSectionHeader
    {
        Address = 0x1A0D,
        Size = (ulong)text.Length,
        Flags = 6,
        Type = 1
    }, ".text", text));
    file.SectionHeaders.AddRange(file.Sections.Select(section => section.Header));
    file.SetFunctions([
        new("func0x1A0D", 0x1A0D, 1, 4), new("func0x1BE7", 0x1BE7, 1, 4),
        new("func0x1E6C", 0x1E6C, 1, 1), new("func0x1E8A", 0x1E8A, 1, 1),
        new("main", 0x1EA8, 1, (ulong)mainBytes.Length)
    ]);
    foreach (var function in file.Functions)
        file.Symbols.Add(new ElfSymbol(function.Name, new ElfSymbolEntry
        {
            Section = 1,
            Address = function.Address,
            Size = function.Size,
            Info = 0x12
        }));
    var decompiler = new Decompiler(file);
    decompiler.Run();
    return decompiler.Ast.GetFunctionNode("main")!;
}

var main = FixtureMain();
Test("Assembly-to-AST main preserves call traces and low-byte test", () =>
{
    foreach (var argc in new[] { 0, 1, 2, 3 })
        foreach (var result in new[] { 0, 1, 2, 0x7F, 0x80, 0xFF, 0x100, 0x101, 0xFF00, 0xFFFF })
            foreach (var noReturn in new string?[] { null, "func0x1E8A", "func0x1E6C" })
            {
                var expected = new List<string> { "func0x1A0D" };

                if (argc <= 1)
                    expected.Add("func0x1E8A");

                expected.Add("func0x1BE7");

                if ((byte)result != 0)
                    expected.Add("func0x1E6C");

                expected.Add("func0x1E8A");

                if (noReturn is not null && expected.IndexOf(noReturn) is var stop && stop >= 0)
                    expected = expected.Take(stop + 1).ToList();

                var execution = new AstExecution(main.Body, argc, result, noReturn);
                Assert(execution.Calls.SequenceEqual(expected), $"argc={argc}, result={result}, noreturn={noReturn}: [{string.Join(",", execution.Calls)}], expected [{string.Join(",", expected)}]");
                Assert(execution.ValidationArguments.All(argument => argument == 0x9000), "Validator must receive argv[1].");

                if (noReturn is null)
                    Assert(execution.ReturnValue == 0, "Expected return 0.");
            }
});
Test("Assembly-to-source main has sequential optional calls", () =>
{
    var source = new SourceCodeBuilder().Build(main);
    Console.WriteLine(source);
    Assert(!source.Contains("goto "), "This forward fallthrough layout needs no goto.");
    Assert(!source.Contains("func0x1BE7(&"), "Validator receives a pointer value, not the address of its stack slot.");
    Assert(source.Contains("return 0x0;"), "The final return must remain reachable.");
});

FunctionNode FixtureFunction(string name, string hex)
{
    var bytes = Convert.FromHexString(hex);
    var file = new ElfFile
    {
        Path = name,
        Is64Bit = true,
        IsLittleEndian = true,
        Architecture = ElfArch.x64
    };
    file.Sections.Add(new ElfSection(new ElfSectionHeader(), "", []));
    file.Sections.Add(new ElfSection(new ElfSectionHeader
    {
        Address = 0x401010,
        Size = (ulong)bytes.Length,
        Flags = 6,
        Type = 1
    }, ".text", bytes));
    file.SectionHeaders.AddRange(file.Sections.Select(section => section.Header));
    file.SetFunctions([new(name, 0x401010, 1, (ulong)bytes.Length)]);
    file.Symbols.Add(new ElfSymbol(name, new ElfSymbolEntry
    {
        Section = 1,
        Address = 0x401010,
        Size = (ulong)bytes.Length,
        Info = 0x12
    }));
    var decompiler = new Decompiler(file);
    decompiler.Run();
    return decompiler.Ast.GetFunctionNode(name)!;
}

foreach (var (hex, slot) in new[] { ("4889C8C3", 3), ("4C89C8C3", 5) })
{
    Test($"SysV parameter recovery preserves sparse argument positions (slot={slot})", () =>
    {
        var function = FixtureFunction("sparse_sysv", hex);
        Assert(function.Parameters.Length == slot + 1, "Unused earlier argument slots shifted the signature.");
        var execution = new AstExecution(function.Body,
            parameters: new Dictionary<string, long> { [$"param{slot}"] = 123 });
        Assert(execution.ReturnValue == 123, "The register input was lost or assigned to the wrong parameter.");
    });
}

Test("Sentient-style constant CMOV removes the opaque branch after zero extension", () =>
{
    var function = FixtureFunction("constant_cmov",
        "B8FFFFFFFFBA0000000039D20F45C248C1F82085C07506B807000000C3B809000000C3");
    var source = new SourceCodeBuilder().Build(function);
    Assert(!source.Contains("if (") && !source.Contains(" ? ") && source.Contains("return 0x7;"),
        "The constant CMOV kept the opaque predicate and its unreachable branch alive.");
    Assert(new AstExecution(function.Body).ReturnValue == 7, "The selected 32-bit value lost its zero extension.");
});

Test("32-bit arithmetic reuses zero-extended aliases without repeated masks", () =>
{
    var function = FixtureFunction("arith32", "89F883C001D1E00FAFC0C3");
    var source = new SourceCodeBuilder().Build(function);
    Assert(source.Split("& 0xFFFFFFFF").Length - 1 == 1,
        "Only the unknown 64-bit parameter should keep a 32-bit mask.");
    Assert(new AstExecution(function.Body,
            parameters: new Dictionary<string, long> { ["param0"] = 0x100000003 }).ReturnValue == 64,
        "Reusing the zero-extended alias changed the 32-bit arithmetic result.");
});

Test("32-bit load comparison keeps the zero-extended source unmasked", () =>
{
    var function = FixtureFunction("cmp_load", "8B0783F8020F94C00FB6C0C3");
    var source = new SourceCodeBuilder().Build(function);
    Assert(!source.Contains("& 0xFFFFFFFF"), "A loaded 32-bit value was masked again before its comparison.");
    Assert(source.Contains("x == 0x2"), "The comparison lost its zero-extended load.");
});

Test("High-byte register aliases keep their required masks", () =>
{
    var function = FixtureFunction("highbyte", "89F888E0C3");
    var source = new SourceCodeBuilder().Build(function);
    Assert(source.Contains("& 0xFFFFFFFF"), "The unknown 64-bit parameter lost its required mask.");
    Assert(source.Contains(">> 0x8 & 0xFF"), "A high-byte read lost its required mask.");
});

foreach (var scenario in new[] { "padding", "other trailing data", "padding read" })
{
    Test($"Wide string store handles {scenario}", () =>
    {
        var pointerType = new PointerType(new IntType(false, 1), 8);
        var buffer = new InitialRegisterValue(Registers.RSP, 1, pointerType);
        var bytes = new byte[] { (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o', 0, 0, 0 };

        if (scenario == "other trailing data")
            bytes[6] = 42;

        var store = new Store(buffer, new Const(false, 8, BitConverter.ToInt64(bytes)));
        var call = new Call(null, new TargetAbsolute(new Const(false, 8, 0)),
            System.Collections.Frozen.FrozenDictionary<RevZ.Core.IR.IRBuilder.Register, Value>.Empty)
        {
            FunctionTarget = new Function("printf", 0) { IsExternal = true }
        };
        call.SetArguments([new StringLiteralValue("%s", 8), buffer]);
        var block = new BasicBlock(0x401000, [], [(store, 0x401000), (call, 0x401010)], (new Return(null), 0x401020));
        var function = new Function("stack_string", 0x401000) { Blocks = [block] };

        if (scenario == "padding read")
        {
            var address = new NamedValue("padding", 1, pointerType);
            var loaded = new NamedValue("byte", 1, new IntType(false, 1));
            block.Instructions.Add((new RevZ.Core.IR.BinaryOperation(RevZ.Core.IR.BinaryOperation.Operator.Add,
                address, buffer, new Const(false, 8, 6)), 0x401011));
            block.Instructions.Add((new Load(loaded, address), 0x401012));
            block.Terminator = (new Return(loaded), 0x401020);
        }

        RevZ.Core.IR.IRBuilder.Steps.StringSimplifier.Run(function);
        var folded = scenario == "padding";
        Assert((call.Arguments[1] is StringLiteralValue { Text: "hello" }) == folded,
            "The padded string was lost or observable trailing bytes were removed.");
        Assert(block.Instructions.Any(pair => ReferenceEquals(pair.Item1, store)) != folded,
            "Store removal did not preserve the bytes used by the function.");
    });
}

foreach (var (size, encoding) in new[] { (1, "FEC0"), (2, "66FFC0"), (4, "FFC0"), (8, "48FFC0") })
{
    Test($"INC register preserves width and flags ({size} bytes)", () =>
    {
        var increment = FixtureFunction("inc_register", "4889F8" + encoding + "C3");
        var zero = FixtureFunction("inc_zero", "4889F8" + encoding + "7406B800000000C3B801000000C3");
        var overflow = FixtureFunction("inc_overflow", "4889F8" + encoding + "0F90C10FB6C1C3");
        var mask = size == 8 ? -1L : (1L << (size * 8)) - 1;
        var maximum = long.MaxValue >> (64 - size * 8);

        foreach (var input in new[] { 0L, 41L, mask, maximum, -1L })
        {
            var low = unchecked(input + 1) & mask;
            var expected = size >= 4 ? low : (input & ~mask) | low;
            Assert(new AstExecution(increment.Body, input).ReturnValue == expected, $"INC result for {input}: expected {expected}, got {new AstExecution(increment.Body, input).ReturnValue}.");
            Assert(new AstExecution(zero.Body, input).ReturnValue == (low == 0 ? 1 : 0), "INC did not update ZF.");
            Assert(new AstExecution(overflow.Body, input).ReturnValue == ((input & mask) == maximum ? 1 : 0), "INC did not update OF.");
        }
    });
}

foreach (var (size, increment, load) in new[]
{
    (1, "FE07", "0FB607"), (2, "66FF07", "0FB707"), (4, "FF07", "8B07"), (8, "48FF07", "488B07")
})
{
    Test($"INC memory reads, increments and writes ({size} bytes)", () =>
    {
        var function = FixtureFunction("inc_memory", increment + load + "C3");
        var zero = FixtureFunction("inc_memory_zero", increment + "7406B800000000C3B801000000C3");
        var overflow = FixtureFunction("inc_memory_overflow", increment + "0F90C00FB6C0C3");
        var mask = size == 8 ? -1L : (1L << (size * 8)) - 1;

        var maximum = long.MaxValue >> (64 - size * 8);

        foreach (var input in new[] { 0L, 41L, mask, maximum })
        {
            var memory = new Dictionary<long, long> { [0x9000] = input };
            var expected = unchecked(input + 1) & mask;
            Assert(new AstExecution(function.Body, 0x9000, memory: memory).ReturnValue == expected, "INC memory width or write is incorrect.");
            Assert(new AstExecution(zero.Body, 0x9000, memory: memory).ReturnValue == (expected == 0 ? 1 : 0), "Memory INC did not update ZF.");
            Assert(new AstExecution(overflow.Body, 0x9000, memory: memory).ReturnValue == (input == maximum ? 1 : 0), "Memory INC did not update OF.");
        }
    });
}

Test("INC AH preserves the other bytes in RAX", () =>
{
    var function = FixtureFunction("inc_high_byte", "4889F8FEC4C3");

    foreach (var input in new[] { 0L, 0x12FF34L, -1L })
    {
        var expected = (input & ~0xFF00L) | (((input >> 8) + 1) & 0xFF) << 8;
        Assert(new AstExecution(function.Body, input).ReturnValue == expected, "INC AH overwrote neighboring bytes.");
    }
});

Test("INC preserves carry for the following SBB", () =>
{
    foreach (var (prefix, expected) in new[] { ("31C0F9", -1L), ("B80100000083F800", 0L) })
    {
        var function = FixtureFunction("inc_carry", prefix + "48FFC04819C0C3");
        Assert(new AstExecution(function.Body).ReturnValue == expected, "INC overwrote CF.");
    }
});

Test("LEA pointer stored on the stack keeps its full width", () =>
{
    // Save an absolute address, cross a syscall, then reload the saved pointer.
    var function = FixtureFunction("saved_pointer", "554889E54883EC10488D042504204000488945F8B8270000000F05488B45F8C9C3");
    var source = new SourceCodeBuilder().Build(function);
    // Physical offsets include the eight bytes pushed for saved RBP.
    Assert(source.Contains("stack_0x10 = 0x402004;"), "The pointer store was split into character stores.");
    Assert(!source.Contains("stack_0x7"), "A pointer must remain one stack slot.");
    Assert(new AstExecution(function.Body).ReturnValue == 0x402004, "The reloaded pointer changed value.");
});

Test("sw-04 loop exit checks the saved canary through its stack slot", () =>
{
    // main from sw-04: a stack buffer loop followed by the stack-canary check.
    var function = FixtureFunction("sw04_main",
        "554889E54881EC2001000064488B042528000000488945F831C0488D85F0FEFFFFBA00010000BE000000004889C7E851FEFFFF" +
        "488D3DF10D0000B800000000E830FEFFFF488B15292E0000488D85F0FEFFFFBE000100004889C7E835FEFFFF488D85F0FEFFFF" +
        "4889C7E8E6FDFFFF488985E8FEFFFF4883BDE8FEFFFF007444488B85E8FEFFFF4883E8010FB68405F0FEFFFF3C0A7513488B85" +
        "E8FEFFFF4883E801C68405F0FEFFFF00488D85F0FEFFFF488D35650D00004889C7E8DAFEFFFF85C07411488D3D7A0D0000E875" +
        "FDFFFFE95FFFFFFF90488D3D840D0000E863FDFFFFB800000000488B4DF864482B0C25280000007405E86AFDFFFFC9C3");
    var source = new SourceCodeBuilder().Build(function);
    Assert(source.Contains("stack_0x10 = __stack_chk_guard;"), "The canary save slot was lost.");
    Assert(source.Contains("stack_0x10 != __stack_chk_guard") || source.Contains("stack_0x10 == __stack_chk_guard"),
        "The epilogue must compare the saved stack slot directly.\n" + source);
    Assert(!source.Contains("*(rbp2 -"), "A raw SSA frame pointer leaked into the canary check.");
    Assert(source.Contains("stack_0x118[stack_0x120 - 0x1]"),
        "The indexed buffer did not share the static base used by the input call.\n" + source);
    Assert(!source.Contains("stack_0x110["), "The saved-frame displacement leaked into the array index.");
});

Test("String scan preserves its counter, syscall and error result", () =>
{
    var scan = FixtureFunction("out", "4889FE803F00741DBA000000004883C201803C160075F6B80100000089C70F0548C1E83FC3BA00000000EBEB");
    foreach (var length in new[] { 0, 1, 2, 7, 64 })
        foreach (var result in new long[] { 0, 1, 64, -1, -9 })
        {
            var memory = Enumerable.Range(0, length + 1)
                .ToDictionary(index => 0x9000L + index, index => index == length ? 0L : 65L);
            var execution = new AstExecution(scan.Body, 0x9000, memory: memory, syscallResult: result);
            Assert(execution.Syscalls.Count == 1, $"Length {length}: expected exactly one syscall.");
            Assert(execution.Syscalls[0].SequenceEqual(new long[] { 1, 1, 0x9000, length }),
                $"Length {length}: incorrect write arguments [{string.Join(",", execution.Syscalls[0])}].");
            Assert(execution.ReturnValue == (result < 0 ? 1 : 0), "Return must depend on the syscall result.");
        }
    var source = new SourceCodeBuilder().Build(scan);
    Console.WriteLine(source);
    Assert(!source.Contains("loop_ptr"), "The scan must not invent a pointer recurrence.");
    Assert(!source.Contains("goto ") && !source.Contains("LABEL_"), "The scan needs no goto or label.");
    Assert(!source.StartsWith("void "), "A function returning a value must not be declared void.");
});

Test("Self loop with a fixed address stays fixed", () =>
{
    var scan = FixtureFunction("fixed_address", "31C04883C001807F010075F6C3");
    var source = new SourceCodeBuilder().Build(scan);
    Assert(!source.Contains("loop_ptr"), "Address arithmetic must not become pointer induction.");
    var keepsPolling = false;

    try
    {
        _ = new AstExecution(scan.Body, 0x9000, memory: new Dictionary<long, long>
        {
            [0x9001] = 1,
            [0x9002] = 0
        });
    }
    catch (InvalidOperationException error) when (error.Message == "Test AST did not terminate.")
    {
        keepsPolling = true;
    }

    Assert(keepsPolling, "A fixed nonzero address must not turn into a terminating pointer walk.");
});

Test("Acyclic join returns the value from the selected predecessor", () =>
{
    var function = FixtureFunction("choose", "4885FF7407B807000000EB05B809000000C3");
    foreach (var input in new[] { 0, 1 })
        Assert(new AstExecution(function.Body, input).ReturnValue == (input == 0 ? 9 : 7),
            $"The join lost the value for input {input}.");
});

Test("Loop-carried phi values swap simultaneously on the back edge", () =>
{
    // eax = 1, edx = 2; swap eax and edx once per iteration.
    var function = FixtureFunction("swap", "B801000000BA020000004885FF740F4889C14889D04889CA4883EF0175F1C3");
    for (var iterations = 0; iterations <= 5; iterations++)
        Assert(new AstExecution(function.Body, iterations).ReturnValue == 1 + iterations % 2,
            $"The loop lost a value during swap {iterations}.");
});

Test("Conditional back edge does not overwrite the value returned on loop exit", () =>
{
    var function = FixtureFunction("old_on_exit", "B8050000004889C14883C0014883EF0175F34889C8C3");
    foreach (var iterations in new[] { 1, 2, 7 })
        Assert(new AstExecution(function.Body, iterations).ReturnValue == 4 + iterations,
            $"Loop exit observed the next iteration's value after {iterations} iterations.");
});

Test("Loop exit keeps the final induction value", () =>
{
    // xor eax,eax; loop: add rax,1; cmp rax,rdi; jb loop; ret
    var counter = FixtureFunction("counter", "31C04883C0014839F872F7C3");
    Console.WriteLine(new SourceCodeBuilder().Build(counter));
    foreach (var limit in new[] { 1, 2, 7, 64 })
        Assert(new AstExecution(counter.Body, limit).ReturnValue == limit, $"Wrong loop exit value for {limit}.");
});

Test("Multiple-block loop preserves its accumulator and counter", () =>
{
    var sum = FixtureFunction("sum", "31C031D2EB074801D04883C2014839FA72F4C3");
    Console.WriteLine(new SourceCodeBuilder().Build(sum));
    foreach (var limit in new[] { 0, 1, 2, 7, 64 })
        Assert(new AstExecution(sum.Body, limit).ReturnValue == limit * (limit - 1) / 2,
            $"Wrong sum for {limit} iterations.");
});

Test("Loop with two latches and an interleaved return preserves both iteration paths", () =>
{
    // The return is before both loop arms in address order, as in Knife.
    var function = FixtureFunction("two_latches", "31C04883FF007501C340F6C701740A4883C0014883EF01EBE94883C0024883EF01EBDF");
    var source = new SourceCodeBuilder().Build(function);
    Console.WriteLine(source);
    Assert(source.Contains("while (") && !source.Contains("goto ") && !source.Contains("LABEL_"),
        "A reducible loop with two back edges must not fall back to labels.");

    foreach (var count in new[] { 0, 1, 2, 3, 7, 16 })
    {
        var expected = Enumerable.Range(1, count).Sum(value => value % 2 == 0 ? 2 : 1);
        Assert(new AstExecution(function.Body, count).ReturnValue == expected,
            $"The two-latch loop changed behavior for {count} iterations.");
    }
});

Test("Loop branches emit their shared tail once and preserve both paths", () =>
{
    var function = FixtureFunction("loop_diamond", "48C706000000004883FF00741D40F6C701740648830601EB0448830602B8270000000F054883EF01EBDD488B06C3");
    var source = new SourceCodeBuilder().Build(function);
    Assert(source.Split("__syscall(").Length == 2, "The shared loop tail was duplicated.");
    Assert(!source.Contains("goto ") && !source.Contains("LABEL_"), "The loop lost its structured form.");

    foreach (var count in new[] { 0, 1, 2, 5, 16 })
    {
        var execution = new AstExecution(function.Body, count);
        var expected = Enumerable.Range(1, count).Sum(value => value % 2 == 0 ? 2 : 1);
        Assert(execution.ReturnValue == expected && execution.Syscalls.Count == count,
            $"The shared tail changed behavior for {count} iterations.");
    }
});

Test("Labeled fallback keeps externally shared loop exits and their side effects once", () =>
{
    // An indirect jump forces the fallback; entry and loop both reach the error epilogue.
    var function = FixtureFunction("shared_exit_fallback",
        "4883FFFF742E4885FF740F4883FF0274164883EF014885FF75F1" +
        "B8270000000F05B802000000C3B8270000000F05B801000000C3FFE0");
    var source = new SourceCodeBuilder().Build(function);
    var labels = source.Split('\n').Where(line => line.StartsWith("LABEL_") && line.EndsWith(':')).ToArray();
    Assert(labels.Length == labels.Distinct().Count(), "A shared exit label was emitted more than once.");
    Assert(source.Split("__syscall(").Length == 3, "The two returning epilogues must each be emitted once.");

    foreach (var input in new[] { 0, 1, 2, 3, 8 })
    {
        var execution = new AstExecution(function.Body, input);
        Assert(execution.ReturnValue == (input < 2 ? 2 : 1) && execution.Syscalls.Count == 1,
            $"The shared exit changed behavior for input {input}.");
    }
});

Test("Partially shared loop paths keep one copy of their common block", () =>
{
    // One arm can leave early, so the shared syscall does not postdominate both arms.
    var function = FixtureFunction("partial_loop_join", "48C706000000004883FF00742240F6C70174084883FF037416EB0390EB00B8270000000F05488306014883EF01EBD8488B06C3");
    var source = new SourceCodeBuilder().Build(function);
    Assert(source.Split("__syscall(").Length == 2, "A partially shared block was duplicated.");

    foreach (var count in new[] { 0, 1, 2, 3, 4, 5, 16 })
    {
        var expected = count < 3 ? count : count - 3;
        var execution = new AstExecution(function.Body, count);
        Assert(execution.ReturnValue == expected && execution.Syscalls.Count == expected,
            $"An early exit or shared block changed behavior for {count} iterations.");
    }
});

Test("Loop branches share both a continuation and an external error block", () =>
{
    var function = FixtureFunction("shared_loop_error", "48C706000000004883FF00742940F6C70174084883FF037412EB064883FF04740A488306014883EF01EBDCB8270000000F05488B06C3488B06C3");
    var source = new SourceCodeBuilder().Build(function);
    Assert(source.Split("__syscall(").Length == 2, "The shared external error block was duplicated.");

    foreach (var count in new[] { 0, 1, 2, 3, 4, 5, 16 })
    {
        var expected = count < 3 ? count : Math.Max(0, count - 4);
        var execution = new AstExecution(function.Body, count);
        Assert(execution.ReturnValue == expected && execution.Syscalls.Count == (count >= 3 ? 1 : 0),
            $"The continuation or shared error changed behavior for {count} iterations.");
    }
});

Test("Loop exits reconverge through distinct blocks before a shared epilogue", () =>
{
    var function = FixtureFunction("shared_epilogue", "EB004883FF00750948C7060A000000EB154883FF0274064883EF01EBE548C70614000000EB00488B06C3");
    var source = new SourceCodeBuilder().Build(function);
    Assert(source.Contains("while (") && !source.Contains("goto ") && !source.Contains("LABEL_"),
        "Multiple exit paths should join after the loop without labels.");

    foreach (var count in new[] { 0, 1, 2, 5, 16 })
        Assert(new AstExecution(function.Body, count).ReturnValue == (count < 2 ? 10 : 20),
            $"The wrong loop exit was taken for input {count}.");
});

Test("Nested loop break and continue target the correct enclosing loop", () =>
{
    var function = FixtureFunction("nested_counter", "48C706000000004883FF00741E48C74608030000004883060148836E080148837E080075F04883EF01EBDC488B06C3");
    var source = new SourceCodeBuilder().Build(function);
    Assert(source.Split("while (").Length == 3 && !source.Contains("goto ") && !source.Contains("LABEL_"),
        "Both loops should be structured without labels.");
    Assert(source.Contains("continue;") && source.Contains("break;"), "Loop transfers were not recovered.");

    foreach (var count in new[] { 0, 1, 2, 5, 16 })
        Assert(new AstExecution(function.Body, count).ReturnValue == count * 3,
            $"Nested loop control flow changed for {count} iterations.");
});

foreach (var withPreheader in new[] { false, true })
{
    Test($"Unconditional self loop keeps calls inside the loop (preheader={withPreheader})", () =>
    {
        // Optionally getppid once, then repeat getpid indefinitely.
        var repeat = FixtureFunction("repeat", (withPreheader ? "B86E0000000F05" : "")
            + "B8270000000F05EBF7");
        var source = new SourceCodeBuilder().Build(repeat);
        Assert(repeat.Body.Nodes.Any(node => node is WhileStmtNode { Condition: null })
            && !source.Contains("goto ") && !source.Contains("LABEL_"),
            "An unconditional backedge must become an infinite while.");
        var execution = new AstExecution(repeat.Body, callLimit: 6);
        var expected = Enumerable.Repeat(39L, 6).ToArray();

        if (withPreheader)
            expected[0] = 110;

        Assert(execution.Syscalls.Select(call => call[0]).SequenceEqual(expected),
            "The preheader must run once and the loop call must run on every iteration.");
    });
}

Test("Unconditional cycle through multiple blocks preserves call order", () =>
{
    var repeat = FixtureFunction("repeat_blocks", "B8270000000F05EB00B86E0000000F05EBEE");
    var source = new SourceCodeBuilder().Build(repeat);
    Assert(repeat.Body.Nodes.Any(node => node is WhileStmtNode { Condition: null })
        && !source.Contains("goto "), "Expected an infinite while.");
    var execution = new AstExecution(repeat.Body, callLimit: 6);
    Assert(execution.Syscalls.Select(call => call[0]).SequenceEqual(new long[] { 39, 110, 39, 110, 39, 110 }),
        "Every block in the cycle must execute on each iteration.");
});

Test("Empty unconditional self loop is structured", () =>
{
    var spin = FixtureFunction("spin", "EBFE");
    var source = new SourceCodeBuilder().Build(spin);
    Assert(spin.Body.Nodes.Any(node => node is WhileStmtNode { Condition: null })
        && !source.Contains("goto "), "Expected an empty infinite while.");
});

Test("Forward unconditional jump does not create a loop", () =>
{
    var straight = FixtureFunction("straight", "EB00B8270000000F05C3");
    var source = new SourceCodeBuilder().Build(straight);
    Assert(!source.Contains("while ("), "A forward jump is not a loop.");
    var execution = new AstExecution(straight.Body, syscallResult: 123);
    Assert(execution.Syscalls.Count == 1 && execution.ReturnValue == 123, "Forward flow must stay unchanged.");
});

if (args.Where(arg => arg != "--extended-cfg").ToArray() is [var elfPath])
{
    Test("Supplied ELF has the expected main and decompiles with preserved continuations", () =>
    {
        var parser = new ElfParser(elfPath);
        parser.TraversePipeline();
        var decompiler = parser.CreateDecompiler();
        decompiler.Run();
        var function = decompiler.File.Functions.Single(f => f.Address == 0x1EA8);
        var node = decompiler.Ast.GetFunctionNode(function.Name)!;
        var source = new SourceCodeBuilder().Build(node);
        Console.WriteLine(source);
        Assert(!source.Contains("goto "), "Unexpected goto in supplied main.");
        Assert(!source.Contains("func0x1BE7(&"), "Unexpected address-of in supplied main.");
        Assert(source.Contains("return 0x0;"), "Missing return in supplied main.");
        var bytes = new RevZ.Core.Analysis.BinaryInspector(decompiler).GetBytes("0x1EA8", mainBytes.Length);
        Assert(bytes.Hex == Convert.ToHexString(mainBytes), "Main fixture differs from supplied assembly.");
    });
}

Console.WriteLine($"{passed} passed; {failures.Count} failed.");
Environment.ExitCode = failures.Count == 0 ? 0 : 1;
