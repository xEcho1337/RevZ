using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace RevZ.Core.IR.IRBuilder.Steps;

public class CallArgumentResolver(List<Function> functions, ImmutableArray<CallingConvention> callConvs)
{
    private CallingConvention GetDefaultCallConv()
        => callConvs.FirstOrDefault(callConv => callConv.Default)
           ?? (callConvs.Length > 0
               ? callConvs[0]
               : throw new InvalidOperationException("No calling convention is defined"));

    private static int GetArgumentCount(Call call, CallingConvention callConv)
    {
        var count = 0;

        for (var i = 0; i < callConv.Arguments.Length; i++)
        {
            var register = callConv.Arguments[i];

            if (!call.DefinedRegisters.Contains(register) || !call.Regs.ContainsKey(register))
                break;

            count = i + 1;
        }

        return count;
    }

    private static void Resolve(Call call, CallingConvention callConv)
    {
        var count = GetArgumentCount(call, callConv);
        // Once a direct target is resolved, its recovered signature is a
        // stronger bound than the set of registers that happen to be live at
        // the call site. In particular, a one-argument function such as
        // `out` must not receive every defined SysV argument register.
        if (call.FunctionTarget is { IsExternal: false, Parameters.Length: var parameterCount })
            count = Math.Min(count, parameterCount);
        else if (call.FunctionTarget is { HasSignature: true } target && !target.IsVariadic)
            count = Math.Min(count, target.Parameters.Length);

        var arguments = new Value[count];

        for (var i = 0; i < count; i++)
            arguments[i] = call.Regs[callConv.Arguments[i]];

        call.SetArguments(arguments);
    }

    public void Run()
    {
        var defaultCallConv = GetDefaultCallConv();

        foreach (var function in functions)
        {
            foreach (var block in function.Blocks)
            {
                foreach (var (instruction, _) in block.Instructions)
                {
                    if (instruction is Call call)
                        Resolve(call, call.FunctionTarget?.CallConv ?? defaultCallConv);
                }
            }
        }
    }
}
