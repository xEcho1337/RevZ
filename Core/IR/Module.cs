using System.Collections.Generic;
using Revbro.Core.IR.IRBuilder.Steps;

namespace Revbro.Core.IR;

public class Module
{
    private readonly List<Function> _functions = [];
    public IReadOnlyList<Function> Functions => _functions.AsReadOnly();

    public void Add(Function func)
    {
        ControlFlowGraphBuilder.Run(func);
        _functions.Add(func);
    }
}
