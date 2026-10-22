using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Revbro.Core.IR.IRBuilder.Steps;

/// <summary>
/// Resolves the arguments of every call instruction using the calling convention
/// of the callee and the register values captured at the call site.
/// </summary>
public class CallArgumentResolver(List<Function> _functions, ImmutableArray<CallingConvention> _callConvs)
{
    private readonly List<Function> functions = _functions;
    private readonly ImmutableArray<CallingConvention> callConvs = _callConvs;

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
