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
    try { action(); Console.WriteLine($"PASS: {name}"); passed++; }
    catch (Exception error) { failures.Add(name); Console.Error.WriteLine($"FAIL: {name}: {error}"); }
}
void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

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

Test("Inlining preserves implicit incoming edges", () =>
{
    var first = Label("FIRST");
    var target = Label("TARGET");
    var body = Block(new IfStmtNode(condition, Go(target), Go(first)),
        new LabelNode(first), Call("first"), new LabelNode(target), Call("target"), new ReturnNode(new NumberLiteral(7)));
    Equivalent(body, Apply(body, new InlineUniqueGotoTargetsStep()));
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

Test("Printing distinguishes stack values from stack addresses", () =>
{
    var stackBase = new IdentifierNode(new Symbol(SymbolKind.Variable, "rbp", new UnknownType(8)));
    var address = new BinaryOperationNode(BinaryOperation.Operator.Sub, stackBase, new NumberLiteral(8));
    var loaded = new StackSlotNode(address);
    Node Invoke(Node argument) => new CallFunctionNode(new Symbol(SymbolKind.Function, "consume", new VoidType()), null, [argument]);
    var source = new SourceCodeBuilder { CIntTypes = CTypes.IntTypesX64 }.Build(Block(Invoke(loaded), Invoke(address), Invoke(new MemAddressNode(address))));
    Assert(source.Contains("consume(stack_0x8);"), "A stack value must not gain address-of.");
    Assert(source.Split("consume(&stack_0x8);").Length == 2, "Only the actual stack address may gain address-of.");
});

// The supplied main, with returning stubs to ensure control-flow preservation does not rely on noreturn guesses.
var mainBytes = Convert.FromHexString(
    "F30F1EFA554889E54883EC20897DEC488975E0488D3D5E210000E846FBFFFF837DEC017F0A" +
    "B800000000E8B3FFFFFF488B45E0488B4008488945F8488B45F84889C7E8F8FCFFFF84C0740A" +
    "B800000000E86FFFFFFFB800000000E883FFFFFFB800000000C9C3");
FunctionNode FixtureMain()
{
    var file = new ElfFile { Path = "main-control-flow-fixture", Is64Bit = true, IsLittleEndian = true, Architecture = ElfArch.x64 };
    var text = new byte[0x1F0E - 0x1A0D];
    mainBytes.CopyTo(text, 0x1EA8 - 0x1A0D);
    new byte[] { 0x48, 0x8B, 0x07, 0xC3 }.CopyTo(text, 0);
    new byte[] { 0x0F, 0xB6, 0x07, 0xC3 }.CopyTo(text, 0x1BE7 - 0x1A0D);
    text[0x1E6C - 0x1A0D] = 0xC3;
    text[0x1E8A - 0x1A0D] = 0xC3;
    file.Sections.Add(new ElfSection(new ElfSectionHeader(), "", []));
    file.Sections.Add(new ElfSection(new ElfSectionHeader { Address = 0x1A0D, Size = (ulong)text.Length, Flags = 6, Type = 1 }, ".text", text));
    file.SectionHeaders.AddRange(file.Sections.Select(section => section.Header));
    file.SetFunctions([
        new("func0x1A0D", 0x1A0D, 1, 4), new("func0x1BE7", 0x1BE7, 1, 4),
        new("func0x1E6C", 0x1E6C, 1, 1), new("func0x1E8A", 0x1E8A, 1, 1),
        new("main", 0x1EA8, 1, (ulong)mainBytes.Length)
    ]);
    foreach (var function in file.Functions)
        file.Symbols.Add(new ElfSymbol(function.Name, new ElfSymbolEntry
        {
            Section = 1, Address = function.Address, Size = function.Size, Info = 0x12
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
        if (argc <= 1) expected.Add("func0x1E8A");
        expected.Add("func0x1BE7");
        if ((byte)result != 0) expected.Add("func0x1E6C");
        expected.Add("func0x1E8A");
        if (noReturn is not null && expected.IndexOf(noReturn) is var stop && stop >= 0)
            expected = expected.Take(stop + 1).ToList();
        var execution = new AstExecution(main.Body, argc, result, noReturn);
        Assert(execution.Calls.SequenceEqual(expected), $"argc={argc}, result={result}, noreturn={noReturn}: [{string.Join(",", execution.Calls)}], expected [{string.Join(",", expected)}]");
        Assert(execution.ValidationArguments.All(argument => argument == 0x9000), "Validator must receive argv[1].");
        if (noReturn is null) Assert(execution.ReturnValue == 0, "Expected return 0.");
    }
});
Test("Assembly-to-source main has sequential optional calls", () =>
{
    var source = new SourceCodeBuilder { CIntTypes = CTypes.IntTypesX64 }.Build(main);
    Console.WriteLine(source);
    Assert(!source.Contains("goto "), "This forward fallthrough layout needs no goto.");
    Assert(!source.Contains("func0x1BE7(&"), "Validator receives a pointer value, not the address of its stack slot.");
    Assert(source.Contains("return 0x0;"), "The final return must remain reachable.");
});

if (args.Length == 1)
{
    Test("Supplied ELF has the expected main and decompiles with preserved continuations", () =>
    {
        var parser = new ElfParser(args[0]);
        parser.TraversePipeline();
        var decompiler = parser.CreateDecompiler();
        decompiler.Run();
        var function = decompiler.File.Functions.Single(f => f.Address == 0x1EA8);
        var node = decompiler.Ast.GetFunctionNode(function.Name)!;
        var source = new SourceCodeBuilder { CIntTypes = CTypes.IntTypesX64 }.Build(node);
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
