using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using RevZ.Core.IR.IRBuilder;
using RevZ.Core.Analysis;
using RevZ.Core.IR.IRBuilder.Steps;

namespace RevZ.Core.IR;

public class Module(ImmutableArray<CallingConvention> callConvs)
{
    private readonly ImmutableArray<CallingConvention> CallConvs = callConvs;

    private readonly List<Function> _functions = [];
    private readonly HashSet<Function> _finishedFunctions = [];
    private IReadOnlySet<Function>? _readOnlyStringTargets;
    public IReadOnlyList<Function> Functions => _functions.AsReadOnly();

    public Func<ulong, string?>? ResolveString { get; init; }

    public void Add(Function func)
    {
        _functions.Add(func);
    }

    public void FinishIr()
    {
        PrepareIr();
        FinishFunctions(_functions);
    }

    public void PrepareIr()
    {
        if (_readOnlyStringTargets is not null)
            return;

        Console.WriteLine($"[IR] Preparing {_functions.Count} functions");

        var phase = Stopwatch.StartNew();
        Console.WriteLine("[IR] Control-flow graph...");
        new ControlFlowGraphBuilder(_functions).Run();
        Console.WriteLine($"[IR] Control-flow graph completed in {phase.Elapsed.TotalSeconds:F3}s");

        CallResultTypeResolver.Run(_functions);

        phase.Restart();
        Console.WriteLine("[IR] Resolving calling conventions...");
        new FunctionResolver(_functions, CallConvs).Run();
        Console.WriteLine($"[IR] Calling conventions completed in {phase.Elapsed.TotalSeconds:F3}s");

        phase.Restart();
        Console.WriteLine("[IR] Resolving call arguments...");
        new CallArgumentResolver(_functions, CallConvs).Run();
        Console.WriteLine($"[IR] Call arguments completed in {phase.Elapsed.TotalSeconds:F3}s");

        _readOnlyStringTargets = StringSimplifier.GetReadOnlyTargets(_functions);
    }

    public void FinishFunctions(IEnumerable<Function> requestedFunctions)
    {
        PrepareIr();
        var functions = requestedFunctions.Where(function => !_finishedFunctions.Contains(function)).ToList();

        if (functions.Count == 0)
            return;

        var total = Stopwatch.StartNew();
        var phase = Stopwatch.StartNew();

        Console.WriteLine("[IR] Optimizing functions in parallel...");
        // Snapshot callee effects before workers start mutating instruction lists.
        Parallel.ForEach(functions, function => OptimizeFunction(function, _readOnlyStringTargets!, ResolveString));
        Console.WriteLine($"[IR] Function optimization completed in {phase.Elapsed.TotalSeconds:F3}s");

        // Arguments and surviving uses now distinguish low-register reads from full-width uses.
        CallResultTypeResolver.InferResultWidths(functions);

        phase.Restart();
        Console.WriteLine("[IR] Eliminating phi nodes in parallel...");
        PhiElimination.Run(functions);
        Console.WriteLine($"[IR] Phi elimination completed in {phase.Elapsed.TotalSeconds:F3}s");

        // Recompute edges after phi lowering splits conditional predecessors.
        new ControlFlowGraphBuilder(functions).RebuildLoops();

        // Edge copies can define one result in multiple blocks, including in acyclic diamonds.
        // The general optimizer assumes a single SSA definition for each result.
        phase.Restart();
        Console.WriteLine("[IR] Finalizing post-phi constants...");
        var postPhiReadOnlyStringTargets = StringSimplifier.GetReadOnlyTargets(_functions);
        Parallel.ForEach(functions.Where(function => function.Loops.Count == 0
                && !function.Blocks.Any(block => block.Instructions.Any(pair => pair.Item1 is Copy))),
            function => OptimizeFunction(function, postPhiReadOnlyStringTargets, ResolveString));
        _finishedFunctions.UnionWith(functions);
        Console.WriteLine($"[IR] Post-phi optimization completed in {phase.Elapsed.TotalSeconds:F3}s");
        Console.WriteLine($"[IR] FinishIr completed in {total.Elapsed.TotalSeconds:F3}s");
    }

    private static void OptimizeFunction(Function func, IReadOnlySet<Function> readOnlyStringTargets,
        Func<ulong, string?>? resolveString)
    {
        if (func.StackFrame is null && !func.IsExternal)
            func.StackFrame = new StackAnalyzer(resolveString).AnalyzeFrame(func, func.HasReturnAddress);

        int previousInstructionCount;
        do
        {
            previousInstructionCount = func.Blocks.Sum(b => b.Instructions.Count);

            CopyPropagation.Run(func);
            SingleUseInlining.Run(func);
            CallResultInlining.Run(func);
            ConstantPropagation.Run(func);
            ConstantFolding.Run(func);
            ControlFlowSimplification.Run(func);
            AlgebraicSimplification.Run(func);
            CommonSubexpressionElimination.Run(func);
            DeadCodeElimination.Run(func);
        } while (func.Blocks.Sum(b => b.Instructions.Count) != previousInstructionCount);

        StringSimplifier.Run(func, readOnlyStringTargets);
    }

    public static string FormatFunction(Function function)
    {
        using var writer = new StringWriter();
        writer.WriteLine($"/* FUNCTION: {function.Name} callconv({function.CallConv?.Name ?? "UNKNOWN"}) */");

        foreach (var block in function.Blocks)
        {
            writer.WriteLine($"{block.GetLabel()}: // predecessors: {string.Join(", ", block.Predecessors.Select(predecessor => predecessor.GetLabel()))}");

            foreach (var (instruction, address) in block.Instructions)
                writer.WriteLine($"    0x{address:X8}: {instruction}");

            var terminator = block.Terminator.Item1 is Return { Value: { } value }
                ? $"RET {value}" : block.Terminator.Item1.ToString();
            writer.WriteLine($"    0x{block.Terminator.Item2:X8}: {terminator}");
        }

        return writer.ToString();
    }

    public void Print()
    {
        foreach (var function in Functions)
            Console.WriteLine(FormatFunction(function));
    }
}
