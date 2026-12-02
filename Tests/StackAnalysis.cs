using System.Collections.Frozen;
using RevZ.Core.Analysis;
using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder;
using RevZ.Core.IR.IRBuilder.Steps;
using RevZ.Core.Decompilation.x86;

namespace RevZ.RegressionTests;

internal static class StackAnalysis
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        test("Stack analysis resolves a real x86 prologue and captured call arguments", () =>
        {
            using var decoder = Gee.External.Capstone.CapstoneDisassembler.CreateX86Disassembler(
                Gee.External.Capstone.X86.X86DisassembleMode.LittleEndian);
            decoder.EnableInstructionDetails = true;
            var bytes = Convert.FromHexString("554889E54883EC4064488B042528000000488945F8488D75C0BA4800000031FFE800000000488D7DC0E800000000C9C3");
            var function = new X86IrBuilder(8).Build("welcome", decoder.Disassemble(bytes, 0x401000));
            new ControlFlowGraphBuilder([function]).Run();
            var calls = function.Blocks.SelectMany(block => block.Instructions).Select(pair => pair.Item1).OfType<Call>().ToArray();
            calls[0].FunctionTarget = new Function("read", 0) { IsExternal = true };
            calls[0].SetArguments([calls[0].Regs[Registers.RDI], calls[0].Regs[Registers.RSI], calls[0].Regs[Registers.RDX]]);
            calls[1].FunctionTarget = new Function("puts", 0) { IsExternal = true };
            calls[1].SetArguments([calls[1].Regs[Registers.RDI]]);
            var module = new Module([]);
            module.Add(function);
            var findings = AnalysisRunner.Run(new AnalysisContext(module, function), [new StackAnalyzer()]);
            assert(findings.Any(finding => finding.RuleId == "STACK003"), "Canary boundary was not recovered from the prologue.");
            assert(findings.Any(finding => finding.RuleId == "STACK005"), "Stack alias between read and puts was lost.");
        });

        test("Stack analysis finds input crossing the canary and an unterminated string use", () =>
        {
            var fixture = new Fixture();
            var canary = fixture.Address(-16);
            fixture.Add(new Store(canary, new InlineLoadValue(
                new SegmentMemoryAddress("fs", 0x28, new UnknownType(8)), new UnknownType(8))));
            var buffer = fixture.Address(-72);
            fixture.Call("read", fixture.Number(0), buffer, fixture.Number(0x38));
            fixture.Call("printf", new StringLiteralValue("Hello %s", 8), buffer);
            fixture.Call("read", fixture.Number(0), buffer, fixture.Number(0x48));
            var findings = fixture.Analyze();
            assert(findings.Count(finding => finding.RuleId == "STACK001") == 2, "Missing input regions.");
            assert(findings.Count(finding => finding.RuleId == "STACK003") == 1, "Wrong overflow boundary.");
            assert(findings.Any(finding => finding.RuleId == "STACK005"), "Unterminated string was not detected.");
            assert(!findings.Any(finding => finding.RuleId == "STACK004"), "Literal printf format was flagged.");
        });

        test("Stack analysis follows CFG paths and respects an explicit empty string", () =>
        {
            var fixture = new Fixture();
            var buffer = fixture.Address(-64);
            fixture.Call("read", fixture.Number(0), buffer, fixture.Number(16));
            var start = fixture.Block;
            var safe = fixture.NewBlock();
            fixture.Add(new Store(buffer, new Const(false, 1, 0)));
            fixture.Call("puts", buffer);
            var unsafeBlock = fixture.NewBlock();
            fixture.Call("puts", buffer);
            start.Terminator = (new CBranch(fixture.Number(1), new TargetAbsolute(fixture.Number(0)), safe, unsafeBlock), 0);
            var findings = fixture.Analyze();
            assert(findings.Count(finding => finding.RuleId == "STACK005") == 1,
                "Only the path without termination should be reported.");
        });

        test("Stack analysis distinguishes format injection from bounded string output", () =>
        {
            var fixture = new Fixture();
            var buffer = fixture.Address(-64);
            fixture.Call("read", fixture.Number(0), buffer, fixture.Number(16));
            fixture.Call("printf", new StringLiteralValue("%.8s %% %d", 8), buffer, fixture.Number(3));
            fixture.Call("printf", buffer);
            var findings = fixture.Analyze();
            assert(findings.Count(finding => finding.RuleId == "STACK004") == 1, "Missing format injection.");
            assert(!findings.Any(finding => finding.RuleId == "STACK005"), "Bounded output was flagged as unbounded.");
        });

        test("Stack analysis handles scanf suppression, widths and scansets", () =>
        {
            var fixture = new Fixture();
            var first = fixture.Address(-64);
            var second = fixture.Address(-32);
            fixture.Call("__isoc99_scanf", new StringLiteralValue("%*d %15s %[^\n]", 8), first, second);
            var findings = fixture.Analyze();
            assert(findings.Count(finding => finding.RuleId == "STACK001") == 2, "Wrong scanf argument mapping.");
            assert(findings.Count(finding => finding.RuleId == "STACK002") == 1, "Only the scanset is unbounded.");
            assert(findings.Any(finding => finding.Message.Contains("16 bytes")), "scanf width must include NUL.");
        });

        test("Stack analysis recognizes terminated fgets input and unbounded gets", () =>
        {
            var fixture = new Fixture();
            var buffer = fixture.Address(-64);
            fixture.Call("fgets", buffer, fixture.Number(32), fixture.Number(0));
            fixture.Call("puts", buffer);
            fixture.Call("gets", buffer);
            fixture.Call("printf", buffer);
            var findings = fixture.Analyze();
            assert(!findings.Any(finding => finding.RuleId == "STACK005"), "Terminated input was flagged.");
            assert(findings.Count(finding => finding.RuleId == "STACK002") == 1, "gets must be unbounded.");
            assert(findings.Any(finding => finding.RuleId == "STACK004"), "Terminated input is still untrusted.");
        });

        test("Stack analysis does not infer a buffer size from its stack offset", () =>
        {
            var fixture = new Fixture();
            fixture.Call("read", fixture.Number(0), fixture.Address(-64), fixture.Number(64));
            var findings = fixture.Analyze();
            assert(!findings.Any(finding => finding.RuleId == "STACK003"), "A write ending before the return address was flagged.");
            fixture.Call("read", fixture.Number(0), fixture.Address(-64), fixture.Number(65));
            assert(!fixture.Analyze().Any(finding => finding.RuleId == "STACK003"), "Unknown frame boundaries must not be invented.");
        });

        test("Stack analysis interprets read sizes as unsigned", () =>
        {
            var fixture = new Fixture();
            fixture.Add(new Store(fixture.Address(-8), new InlineLoadValue(
                new SegmentMemoryAddress("fs", 0x28, new UnknownType(8)), new UnknownType(8))));
            fixture.Call("read", fixture.Number(0), fixture.Address(-64), fixture.Number(-1));
            assert(fixture.Analyze().Any(finding => finding.RuleId == "STACK003"), "Negative size_t was mistaken for a zero-length write.");
        });

        test("Stack analysis ignores globals, uninitialized frame pointers and unreachable blocks", () =>
        {
            var fixture = new Fixture();
            fixture.Call("gets", fixture.Number(0x404000));
            fixture.Call("gets", new InitialRegisterValue(new Register("rbp", 8, true), 1, new UnknownType(8)));
            fixture.NewBlock();
            fixture.Call("gets", fixture.Address(-64));
            assert(fixture.Analyze().Length == 0, "Non-stack or unreachable input was included.");
        });

        test("Stack analysis visits inlined calls and resolves literal addresses", () =>
        {
            var fixture = new Fixture();
            var buffer = fixture.Address(-64);
            var call = fixture.MakeCall("read", fixture.Number(0), buffer, fixture.Number(16));
            fixture.Add(new Copy(new NamedValue("result", 1, new UnknownType(8)), new InlineCallValue(call, new UnknownType(8))));
            fixture.Call("printf", fixture.Number(0x402000), buffer);
            var findings = fixture.Analyze(address => address == 0x402000 ? "%s" : null);
            assert(findings.Any(finding => finding.RuleId == "STACK005"), "Inlined input or string resolution failed.");
        });

        test("Stack analysis supports cancellation and repeatable runs", () =>
        {
            var fixture = new Fixture();
            fixture.Call("gets", fixture.Address(-64));
            assert(fixture.Analyze().SequenceEqual(fixture.Analyze()), "Analysis retained state between runs.");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            try
            {
                AnalysisRunner.Run(fixture.Context, [new StackAnalyzer()], cancellation.Token);
                throw new InvalidOperationException("Canceled analysis ran to completion.");
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private sealed class Fixture
    {
        private readonly InitialRegisterValue _stack = new(new Register("rsp", 8, true), 1, new UnknownType(8));
        private uint _version;
        private ulong _address = 0x401000;
        public AnalysisContext Context { get; }
        public BasicBlock Block { get; private set; }

        public Fixture()
        {
            var function = new Function("test", _address);
            var module = new Module([]);
            module.Add(function);
            Context = new AnalysisContext(module, function);
            Block = NewBlock();
        }

        public BasicBlock NewBlock()
        {
            Block = new BasicBlock(_address++, [], [], (new Return(null), _address++));
            Context.Function.Blocks.Add(Block);
            return Block;
        }

        public Const Number(long value) => new(false, 8, value);

        public Value Address(long offset)
        {
            var result = new NamedValue("address", ++_version, new PointerType(new UnknownType(1), 8));
            Add(new BinaryOperation(BinaryOperation.Operator.Add, result, _stack, Number(offset)));
            return result;
        }

        public void Add(Instruction instruction) => Block.Instructions.Add((instruction, _address++));

        public Call MakeCall(string name, params Value[] arguments)
        {
            var call = new Call(null, new TargetAbsolute(Number(0)), FrozenDictionary<Register, Value>.Empty)
            {
                FunctionTarget = new Function(name, 0) { IsExternal = true }
            };
            call.SetArguments(arguments);
            return call;
        }

        public void Call(string name, params Value[] arguments) => Add(MakeCall(name, arguments));

        public AnalysisFinding[] Analyze(Func<ulong, string?>? resolveString = null)
            => AnalysisRunner.Run(Context, [new StackAnalyzer(resolveString)]).ToArray();
    }
}
