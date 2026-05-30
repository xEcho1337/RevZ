using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Revbro.Core.IR.IRBuilder.Steps;

public class FunctionResolver(List<Function> _functions, ImmutableArray<CallingConvention> _call_convs)
{
    private readonly List<Function> functions = _functions;
    private readonly ImmutableArray<CallingConvention> call_convs = _call_convs;

    private void Resolve(Function func)
    {
        var initial_reg_values = func.Values.FindAll(v => v is InitialRegisterValue).Cast<InitialRegisterValue>();

        Dictionary<CallingConvention, byte> match = [];
        // Find the longest call conv match
        foreach (var conv in call_convs)
        {
            byte count = 0;

            foreach (var v in initial_reg_values)
            {
                if (v.Register.StackPointer)
                    continue;

                if (conv.Arguments.Contains(v.Register))
                    count++;
            }

            match[conv] = count;
        }

        var winner = match.MaxBy(kvp => kvp.Value);
        if (winner.Value != 0)
            func.CallConv = (winner.Key, winner.Value);
    }

    public void Run()
    {
        foreach (var func in functions)
            Resolve(func);
    }
}
