using System.Collections.Generic;
using System.Collections.Immutable;
using Revbro.Core.IR.IRBuilder;
using Revbro.Core.IR.IRBuilder.Steps;

namespace Revbro.Core.IR;

public class Module(ImmutableArray<CallingConvention> _call_convs)
{
    public readonly ImmutableArray<CallingConvention> CallConvs = _call_convs;

    private readonly List<Function> _functions = [];
    public IReadOnlyList<Function> Functions => _functions.AsReadOnly();

    public void Add(Function func)
    {
        // TODO: dead code removal, constant folding
        _functions.Add(func);
    }

    public void FinishIR()
    {
        new ControlFlowGraphBuilder(_functions).Run();
        new FunctionResolver(_functions, CallConvs).Run();
    }
}
