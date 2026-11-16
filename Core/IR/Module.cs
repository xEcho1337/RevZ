using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using RevZ.Core.IR.IRBuilder;
using RevZ.Core.IR.IRBuilder.Steps;

namespace RevZ.Core.IR;

public class Module(ImmutableArray<CallingConvention> callConvs)
{
    private readonly ImmutableArray<CallingConvention> CallConvs = callConvs;

    private readonly List<Function> _functions = [];
    public IReadOnlyList<Function> Functions => _functions.AsReadOnly();

    public void Add(Function func)
    {
        _functions.Add(func);
    }

    public void FinishIr()
    {
        var total = Stopwatch.StartNew();
        Console.WriteLine($"[IR] FinishIr: {_functions.Count} functions");

        var phase = Stopwatch.StartNew();
        Console.WriteLine("[IR] Control-flow graph...");
        new ControlFlowGraphBuilder(_functions).Run();
        Console.WriteLine($"[IR] Control-flow graph completed in {phase.Elapsed.TotalSeconds:F3}s");

        CallResultTypeResolver.Run(_functions);

        SelfLoopPhiRepair.Run(_functions);

        phase.Restart();
        Console.WriteLine("[IR] Resolving calling conventions...");
        new FunctionResolver(_functions, CallConvs).Run();
        Console.WriteLine($"[IR] Calling conventions completed in {phase.Elapsed.TotalSeconds:F3}s");

        phase.Restart();
        Console.WriteLine("[IR] Resolving call arguments...");
        new CallArgumentResolver(_functions, CallConvs).Run();
        Console.WriteLine($"[IR] Call arguments completed in {phase.Elapsed.TotalSeconds:F3}s");

        phase.Restart();
        Console.WriteLine("[IR] Optimizing functions in parallel...");
        // Snapshot callee effects before workers start mutating instruction lists.
        var readOnlyStringTargets = StringSimplifier.GetReadOnlyTargets(_functions);
        Parallel.ForEach(_functions, function => OptimizeFunction(function, readOnlyStringTargets));
        Console.WriteLine($"[IR] Function optimization completed in {phase.Elapsed.TotalSeconds:F3}s");

        // Branch simplification can remove CFG edges and blocks. Rebuild loop
        // metadata before translating the IR to AST; call targets may already
        // have been rewritten by the preceding optimization passes.
        phase.Restart();
        Console.WriteLine("[IR] Rebuilding control-flow metadata...");
        new ControlFlowGraphBuilder(_functions).RebuildLoops();
        Console.WriteLine($"[IR] Control-flow metadata rebuilt in {phase.Elapsed.TotalSeconds:F3}s");

        phase.Restart();
        Console.WriteLine("[IR] Eliminating phi nodes in parallel...");
        PhiElimination.Run(_functions);
        Console.WriteLine($"[IR] Phi elimination completed in {phase.Elapsed.TotalSeconds:F3}s");

        // Phi elimination introduces edge-local copies. Running the general
        // copy-propagation pipeline on a loop would treat the multiple
        // definitions of a loop-carried value as one SSA definition and can
        // move a use before its definition. Functions without loops are still
        // safe to finish here (and benefit from folding their branch-local
        // materialized strings).
        phase.Restart();
        Console.WriteLine("[IR] Finalizing post-phi constants...");
        var postPhiReadOnlyStringTargets = StringSimplifier.GetReadOnlyTargets(_functions);
        Parallel.ForEach(_functions.Where(function => function.Loops.Count == 0),
            function => OptimizeFunction(function, postPhiReadOnlyStringTargets));
        Console.WriteLine($"[IR] Post-phi optimization completed in {phase.Elapsed.TotalSeconds:F3}s");
        Console.WriteLine($"[IR] FinishIr completed in {total.Elapsed.TotalSeconds:F3}s");
    }

    private static void OptimizeFunction(Function func, IReadOnlySet<Function> readOnlyStringTargets)
    {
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

    public void Print()
    {
        foreach (var func in Functions)
        {
            Console.WriteLine($"\n--# FUNCTION: {func.Name} callconv({(func.CallConv != null ? $"{func.CallConv.Name} with {func.Parameters.Length} args passed" : "UNKNOWN")})#--");
            for (int i = 0; i < func.Blocks.Count; i++)
            {
                var block = func.Blocks[i];

                Console.WriteLine($"  {block.GetLabel()}:\t\t# pred: {string.Join(", ", block.Predecessors.Select(p => p.GetLabel()))}");
                foreach (var instr in block.Instructions)
                    Console.WriteLine($"\t0x{instr.Item2:X8}: {instr.Item1}");
                Console.WriteLine($"\t0x{block.Terminator.Item2:X8}: {block.Terminator.Item1}");
            }
        }
    }
}
