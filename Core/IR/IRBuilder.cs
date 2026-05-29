// Address of where the assembly instruction lives
global using SourceInfo = nuint;

using System.Collections.Generic;

namespace Revbro.Core.IR;

public abstract class IRBuilder
{
    protected List<BasicBlock> blocks = [];

    // Current block
    protected List<(Instruction, SourceInfo)> block = [];

    const string GENERIC_VALUE_NAME = "x";

    // Dictionary<variable name, variable number>
    protected Dictionary<string, uint> vars = [];

    public Value CreateValue(string? _name, TypeInfo typeInfo)
    {
        var name = _name ?? GENERIC_VALUE_NAME;

        if (vars.TryGetValue(name, out var version))
        {
            return new(name, version++, typeInfo);
        }
        else
        {
            vars[name] = 1;
            return new(name, 0, typeInfo);
        }
    }

    public InitialRegisterValue CreateInitialRegisterValue(string reg_name, TypeInfo typeInfo)
    {
        if (vars.TryGetValue(reg_name, out var version))
        {
            return new(reg_name, version++, typeInfo);
        }
        else
        {
            vars[reg_name] = 1;
            return new(reg_name, 0, typeInfo);
        }
    }
}
