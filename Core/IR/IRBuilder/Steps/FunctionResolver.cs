using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace RevZ.Core.IR.IRBuilder.Steps;

public class FunctionResolver(List<Function> functions, ImmutableArray<CallingConvention> callConvs)
{
    private static bool IsSemanticInitialUse(Instruction user)
        => user switch
        {
            // Register-width reconstruction creates these helper nodes while
            // merging a byte write with the old full register. They are not a
            // read of a function argument.
            BinaryOperation { Result.Name: "reg" or "zext" } => false,
            _ => true,
        };

    private (CallingConvention, byte) FindCallConv(Function func)
    {
        var initialRegisters = func.Values
            .OfType<InitialRegisterValue>()
            .Where(value => value.UsedBy.Any(IsSemanticInitialUse))
            .Select(v => v.Register)
            .Distinct()
            .ToHashSet();

        Dictionary<CallingConvention, byte> match = [];
        foreach (var conv in callConvs)
        {
            byte count = 0;

            foreach (var register in initialRegisters)
            {
                if (register.StackPointer)
                    continue;

                if (conv.Arguments.Contains(register))
                    count++;
            }

            match[conv] = count;
        }

        var winner = match.MaxBy(kvp => kvp.Value);
        var parameterCount = winner.Key.Arguments
            .Select((register, index) => initialRegisters.Contains(register) ? index + 1 : 0)
            .DefaultIfEmpty(0)
            .Max();
        return (winner.Key, (byte)parameterCount);
    }

    public void Run()
    {
        foreach (var func in functions)
        {
            if (func.HasSignature && func.CallConv is not null)
                continue;

            var res = FindCallConv(func);
            func.CallConv = res.Item1;

            if (func.HasSignature)
                continue;

            // TODO: create params in the right way. This is just a test
            var parameters = new (TypeInfo, string)[res.Item2];
            for (var i = 0; i < res.Item2; i++)
                parameters[i] = (new IntType(null, TypeInfo.Bit64), $"param{i}");

            func.Parameters = parameters.ToImmutableArray();
        }
    }
}
