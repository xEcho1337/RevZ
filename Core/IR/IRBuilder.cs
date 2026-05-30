// Address of where the assembly instruction lives
global using SourceInfo = nuint;
//

using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;

namespace Revbro.Core.IR;

public abstract class IRBuilder<TRegister>
    where TRegister : notnull
{
    protected List<BasicBlock> blocks = [];
    protected List<(BasicBlock, FrozenDictionary<TRegister, Value>)> predecessors = [];

    // Current block
    protected List<(Instruction, SourceInfo)> block = [];

    protected Dictionary<TRegister, Value> regs = [];
    protected Dictionary<(BasicBlock, TRegister), Phi> phi = [];


    const string GENERIC_VALUE_NAME = "x";

    // Dictionary<variable name, variable number>
    protected Dictionary<string, uint> vars = [];

    protected Value CreateValue(string? _name, TypeInfo type_info)
    {
        var name = _name ?? GENERIC_VALUE_NAME;

        var version = vars.GetValueOrDefault(name);
        vars[name] = ++version;
        return new(name, version, type_info);
    }

    protected InitialRegisterValue CreateInitialRegisterValue(string reg_name, TypeInfo type_info)
    {
        var version = vars.GetValueOrDefault(reg_name);
        vars[reg_name] = ++version;
        return new(reg_name, version, type_info);
    }
    protected Phi CreatePhiValue(string reg_name, TypeInfo type_info, FrozenSet<Value> inputs)
    {
        var name = $"phi_{reg_name}";

        Debug.Assert(!vars.ContainsKey(name), $"already created a phi value ({name}) for {reg_name}");

        return new(name, 0, type_info, inputs);
    }

    protected void AddBlock((Instruction, SourceInfo) terminator)
    {
        BasicBlock b = new(predecessors.Select(p => p.Item1).ToList(), block, terminator);

        blocks.Add(b);
        predecessors.Add((b, regs.ToFrozenDictionary()));

        block = [];
        regs = [];
        phi = [];
    }
}
