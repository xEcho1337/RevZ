using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Revbro.Core.IR.IRBuilder;
using Revbro.Core.IR.IRBuilder.Steps;

namespace Revbro.Core.IR;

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
        new ControlFlowGraphBuilder(_functions).Run();

        new FunctionResolver(_functions, CallConvs).Run();
        new CallArgumentResolver(_functions, CallConvs).Run();

        foreach (var func in _functions)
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
                AlgebraicSimplification.Run(func);
                CommonSubexpressionElimination.Run(func);
                DeadCodeElimination.Run(func);
            } while (func.Blocks.Sum(b => b.Instructions.Count) != previousInstructionCount);
        }

        PhiElimination.Run(_functions);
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
