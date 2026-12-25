using RevZ.Core.Analysis;
using RevZ.Core.Decompilation;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder;
using RevZ.Core.IR.IRBuilder.Steps;

namespace RevZ.RegressionTests;

internal static class StackFrames
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        test("Stack frames recover physical saved RBP, return address and allocation from lifted IR", () =>
        {
            var function = Lift("554889E54883EC40C745FC01000000C9C3");
            var frame = new StackAnalyzer().AnalyzeFrame(function);
            assert(frame.AllocatedBytes == 64 && frame.StackPointerOffset == -72 && frame.FramePointerOffset == -8,
                $"Incorrect frame: allocated={frame.AllocatedBytes}, sp={frame.StackPointerOffset}, bp={frame.FramePointerOffset}.");
            assert(frame.Regions.Any(region => region is { Offset: -8, Size: 8, Kind: StackRegionKind.SavedRegister }),
                "PUSH RBP was not represented in IR as an eight-byte save.");
            assert(frame.Regions.Any(region => region is { Offset: 0, Size: 8, Kind: StackRegionKind.ReturnAddress }),
                "The return address must remain at entry RSP, above saved RBP.");
            assert(frame.Regions.Any(region => region is { Offset: -12, Size: 4, Kind: StackRegionKind.Local }),
                "The RBP-relative local was assigned the wrong physical location or access width.");
            AssertRanges(frame, assert);
        });

        test("NOP jump targets preserve the frame registers across block boundaries", () =>
        {
            var function = Lift("554889E54883EC20EB00908B45FCC9C3");
            var frame = new StackAnalyzer().AnalyzeFrame(function);
            assert(frame.StackPointerOffset == -40 && frame.FramePointerOffset == -8,
                "A jump through NOP padding reset the frame register state.");
            assert(frame.Regions.Any(region => region is { Offset: -12, Size: 4, Kind: StackRegionKind.Local }),
                "The local after NOP padding was based on an uninitialized RBP.");
        });

        test("Stack frames reuse input models without mistaking a call limit for buffer capacity", () =>
        {
            var function = InputFunction();
            var frame = new StackAnalyzer().AnalyzeFrame(function);
            var buffer = frame.Regions.Single(region => region.Kind == StackRegionKind.Buffer);
            assert(buffer is { Offset: -72, Size: 56, Estimated: true, MaximumWriteBytes: 72 },
                $"Unexpected buffer extent or input limit: {buffer}.");
            assert(frame.Regions.Any(region => region is { Offset: -16, Size: 8, Kind: StackRegionKind.Canary }),
                "The viewer did not reuse the analyzer's canary recognition.");
            assert(new StackAnalyzer().Analyze(new AnalysisContext(new Module([]), function))
                .Any(finding => finding.RuleId == "STACK003"), "The existing diagnostic no longer agrees with the frame offsets.");
            AssertRanges(frame, assert);
        });

        test("Stack frames support omitted frame pointers and preserve leaf red-zone accesses", () =>
        {
            var frame = new StackAnalyzer().AnalyzeFrame(Lift("4883EC2848893C244883C428C3"));
            assert(frame.AllocatedBytes == 40 && frame.StackPointerOffset == -40 && frame.FramePointerOffset is null,
                "An RSP-relative function invented a frame pointer or lost its allocation.");
            assert(frame.Regions.Any(region => region is { Offset: -40, Size: 8, Kind: StackRegionKind.Local }),
                "The RSP-relative spill was not recovered.");
            var leaf = new StackAnalyzer().AnalyzeFrame(Lift("894424F8C3"));
            assert(leaf.AllocatedBytes == 0 && leaf.Regions.Any(region => region.Offset == -8),
                "An access below RSP invented an allocation or disappeared.");
        });

        test("Stack frame alignment and alloca stay unresolved instead of inventing sizes", () =>
        {
            foreach (var bytes in new[] { "554889E54883E4F04883EC20C9C3", "554889E54829C4C9C3" })
            {
                var frame = new StackAnalyzer().AnalyzeFrame(Lift(bytes));
                assert(frame.StackPointerOffset is null && frame.AllocatedBytes is null && frame.FramePointerOffset == -8,
                    "A dynamic or address-dependent stack adjustment was presented as a fixed allocation.");
                assert(frame.Notes.Count > 0, "An unresolved layout had no explanation.");
            }

            var nested = new StackAnalyzer().AnalyzeFrame(Lift("C8200001C9C3"));
            assert(nested.AllocatedBytes is null && nested.StackPointerOffset is null,
                "An unsupported nested ENTER invented a zero-byte frame.");
        });

        test("Stack frames handle ENTER and real 32-bit stack widths", () =>
        {
            var entered = new StackAnalyzer().AnalyzeFrame(Lift("C8200000C9C3"));
            assert(entered.AllocatedBytes == 32 && entered.FramePointerOffset == -8 && entered.StackPointerOffset == -40,
                "ENTER was not lifted into the same stack operations as a normal frame setup.");
            var narrow = new StackAnalyzer().AnalyzeFrame(Lift("5589E583EC108945FCC9C3", 4));
            assert(narrow.AllocatedBytes == 16 && narrow.StackPointerOffset == -20 && narrow.FramePointerOffset == -4,
                $"A 32-bit frame used 64-bit widths: {narrow}.");
            assert(narrow.Regions.Any(region => region is { Offset: 0, Size: 4, Kind: StackRegionKind.ReturnAddress }),
                "The 32-bit return address has the wrong width.");
            AssertRanges(narrow, assert);
        });

        test("Stack frame facts survive IR optimization and entry points have no fabricated return address", () =>
        {
            var function = Lift("554889E54883EC40B801000000C9C3");
            var module = new Module(CallingConventions.Conventions);
            module.Add(function);
            module.FinishIr();
            assert(function.StackFrame is { AllocatedBytes: 64, FramePointerOffset: -8, StackPointerOffset: -72 },
                "Dead register definitions erased the frame facts before the viewer could consume them.");
            foreach (var mode in new[] { DecompilationMode.All, DecompilationMode.OnDemand })
            {
                var decompiler = CallResultTypes.Create(mode);
                var entry = decompiler.GetFunctionStackFrame("_start")!;
                assert(!entry.HasReturnAddress && entry.Regions.All(region => region.Kind != StackRegionKind.ReturnAddress),
                    "The ELF entry point was treated as if it had been called.");
            }
        });
    }

    private static Function Lift(string hex, byte pointerSize = 8)
    {
        using var decoder = Gee.External.Capstone.CapstoneDisassembler.CreateX86Disassembler(pointerSize == 8
            ? Gee.External.Capstone.X86.X86DisassembleMode.Bit64
            : Gee.External.Capstone.X86.X86DisassembleMode.Bit32);
        decoder.EnableInstructionDetails = true;
        var function = new X86IrBuilder(pointerSize).Build("example", decoder.Disassemble(Convert.FromHexString(hex), 0x401000));
        new ControlFlowGraphBuilder([function]).Run();
        return function;
    }

    internal static Function InputFunction()
    {
        var function = Lift("554889E54883EC4064488B042528000000488945F8488D75C0BA4800000031FFE800000000C9C3");
        var call = function.Blocks.SelectMany(block => block.Instructions).Select(pair => pair.Item1).OfType<Call>().Single();
        call.FunctionTarget = new Function("read", 0) { IsExternal = true };
        call.SetArguments([call.Regs[Registers.RDI], call.Regs[Registers.RSI], call.Regs[Registers.RDX]]);
        return function;
    }

    private static void AssertRanges(StackFrameLayout frame, Action<bool, string> assert)
    {
        var ordered = frame.Regions.OrderBy(region => region.Offset).ToArray();
        assert(ordered.All(region => region.Size >= 0), "A stack region has a negative size.");

        for (var index = 1; index < ordered.Length; index++)
            assert(ordered[index - 1].Offset + ordered[index - 1].Size <= ordered[index].Offset,
                "The rendered regions overlap.");
    }
}
