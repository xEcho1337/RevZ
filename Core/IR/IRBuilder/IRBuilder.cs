// Address of where the assembly instruction lives
global using SourceInfo = long;
//

using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using AvaloniaEdit.Utils;

namespace Revbro.Core.IR.IRBuilder;

public abstract class IRBuilder
{
    protected List<BasicBlock> blocks = [];
    protected List<(BasicBlock, FrozenDictionary<Register, Value>)> predecessors = [];

    protected readonly List<Value> values = [];

    // Current block
    protected List<(Instruction, SourceInfo)> block = [];

    protected Dictionary<Register, Value> regs = [];
    protected Dictionary<(BasicBlock, Register), Phi> phi = [];


    const string GENERIC_VALUE_NAME = "x";

    // Dictionary<variable name, variable number>
    protected readonly Dictionary<string, uint> vars = [];

    protected Value CreateValue(string? _name, TypeInfo type_info)
    {
        var name = _name ?? GENERIC_VALUE_NAME;

        var version = vars.GetValueOrDefault(name);
        vars[name] = ++version;

        values.Add(new Value(name, version, type_info));
        return values[^1];
    }

    protected Const CreateConstValue(string? _name, bool? signed, byte size, long immediate)
    {
        var name = _name ?? "c";

        var version = vars.GetValueOrDefault(name);
        vars[name] = ++version;

        values.Add(new Const(name, version, signed, size, immediate));
        return (Const)values[^1];
    }

    protected InitialRegisterValue CreateInitialRegisterValue(Register reg, TypeInfo type_info)
    {
        var reg_name = reg.ToString();
        var version = vars.GetValueOrDefault(reg_name);
        vars[reg_name] = ++version;

        values.Add(new InitialRegisterValue(reg, version, type_info));
        return (InitialRegisterValue)values[^1];
    }
    private Phi CreatePhiValue(string reg_name, TypeInfo type_info, FrozenSet<Value> inputs)
    {
        var name = $"phi_{reg_name}";

        Debug.Assert(!vars.ContainsKey(name), $"already created a phi value ({name}) for {reg_name}");

        values.Add(new Phi(name, 0, type_info, inputs));
        return (Phi)values[^1];
    }

    private static Value[] FlattenPhi(Phi v)
        => v.Inputs.SelectMany(i => i is Phi phi ? FlattenPhi(phi) : [i]).ToArray();

    protected Value GetRegister(Register reg)
    {
        // Check if the register was already assign in this block
        if (regs.TryGetValue(reg, out var reg_v))
            return reg_v;

        HashSet<Value> reg_list = [];
        bool all_types_equal = true;
        byte max_type_size = 0;

        {
            TypeInfo? last_type = null;
            foreach (var (_, pred_regs) in predecessors)
            {
                if (pred_regs.TryGetValue(reg, out var preg_v))
                {
                    if (last_type == null)
                        last_type = preg_v.Type;

                    if (all_types_equal && preg_v.Type != last_type)
                        all_types_equal = false;

                    if (preg_v.Type.Size > max_type_size)
                        max_type_size = preg_v.Type.Size;

                    if (preg_v is Phi phi)
                        reg_list.AddRange(FlattenPhi(phi));
                    else
                        reg_list.Add(preg_v);
                }
            }
        }

        Value v;
        switch (reg_list.Count)
        {
            // If the register was not found in the predecessors create a value
            case 0:
                v = CreateInitialRegisterValue(reg, new UnknownType(reg.Size));
                break;
            case 1:
                v = reg_list.First();
                break;

            // Create Phi
            default:
                TypeInfo type = all_types_equal ? reg_list.First().Type : new UnknownType(max_type_size);
                v = CreatePhiValue(reg.ToString(), type, reg_list.ToFrozenSet());
                break;
        }

        regs[reg] = v;
        return v;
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
