using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace RevZ.Core.IR.IRBuilder.Steps;

public class FunctionResolver(List<Function> functions, ImmutableArray<CallingConvention> callConvs)
{
    private (CallingConvention, byte) FindCallConv(Function func)
    {
        var initialRegisters = func.Values
            .OfType<InitialRegisterValue>()
            .Where(value => value.UsedBy.Count > 0)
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
        return (winner.Key, winner.Value);
    }

    public void Run()
    {
        foreach (var func in functions)
        {
            var res = FindCallConv(func);
            func.CallConv = res.Item1;

            // TODO: create params in the right way. This is just a test
            var parameters = new (TypeInfo, string)[res.Item2];
            for (var i = 0; i < res.Item2; i++)
                parameters[i] = (new IntType(null, TypeInfo.Bit64), $"param{i}");

            func.Parameters = parameters.ToImmutableArray();
        }
    }
}
