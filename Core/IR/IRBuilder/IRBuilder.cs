// Address of where the assembly instruction lives
global using SourceInfo = ulong;
//

using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Revbro.Core.IR.IRBuilder;

public abstract class IRBuilder
{
    protected List<BasicBlock> blocks = [];
    protected List<(BasicBlock, FrozenDictionary<Register, Value>)> predecessors = [];

    protected readonly List<Value> values = [];

    // Current block
    private List<(Instruction, SourceInfo)> block = [];

    protected Dictionary<Register, Value> regs = [];

    const string GENERIC_VALUE_NAME = "x";

    // Dictionary<variable name, variable number>
    protected readonly Dictionary<string, uint> vars = [];

    protected NamedValue CreateNamedValue(string? _name, TypeInfo type_info)
    {
        var name = _name ?? GENERIC_VALUE_NAME;

        var version = vars.GetValueOrDefault(name);
        vars[name] = ++version;

        values.Add(new NamedValue(name, version, type_info));
        return (NamedValue)values[^1];
    }

    protected Const CreateConstValue(bool? signed, byte size, long immediate)
    {
        values.Add(new Const(signed, size, immediate));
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
    private Value CreatePhiInstruction(string reg_name, TypeInfo type_info, BasicBlock[] blocks, Value[] inputs, SourceInfo address)
    {
        var name = $"phi_{reg_name}";
        var v = CreateNamedValue(name, type_info);

        block.Add((new Phi(v, blocks, inputs), address));
        return v;
    }

    protected Value GetRegister(Register reg, SourceInfo address)
    {
        // Check if the register was already assign in this block
        if (regs.TryGetValue(reg, out var reg_v))
            return reg_v;

        HashSet<(BasicBlock, Value)> reg_list = [];
        bool all_types_equal = true;
        byte max_type_size = 0;

        {
            TypeInfo? last_type = null;
            foreach (var (pred_block, pred_regs) in predecessors)
            {
                if (pred_regs.TryGetValue(reg, out var preg_v))
                {
                    if (last_type == null)
                        last_type = preg_v.Type;

                    if (all_types_equal && preg_v.Type != last_type)
                        all_types_equal = false;

                    if (preg_v.Type.Size > max_type_size)
                        max_type_size = preg_v.Type.Size;

                    reg_list.Add((pred_block, preg_v));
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
                v = reg_list.First().Item2;
                break;

            // Create Phi
            default:
                TypeInfo type = all_types_equal ? reg_list.First().Item2.Type : new UnknownType(max_type_size);
                v = CreatePhiInstruction(
                    reg.ToString(),
                    type,
                    reg_list
                        .Select(i => i.Item1).ToArray(),
                    reg_list
                        .Select(i => i.Item2).ToArray(),
                    address
                );
                break;
        }

        regs[reg] = v;
        return v;
    }

    protected bool IsBlockEmpty()
        => block.Count == 0;

    protected void AddBlock(Instruction terminator, Value[]? value_used, SourceInfo address)
    {
        if (value_used != null)
        {
            foreach (var v in value_used)
                v.UsedBy.Add(terminator);
        }

        BasicBlock b = new(
            predecessors
                .Select(p => p.Item1)
                .ToList(),
            block,
            (terminator, address)
        );

        blocks.Add(b);
        predecessors.Add((b, regs.ToFrozenDictionary()));

        block = [];
        regs = [];
    }

    protected void Add(Instruction instruction, Value value_used, SourceInfo address)
    {
        value_used.UsedBy.Add(instruction);
        block.Add((instruction, address));
    }

    protected void Add(Instruction instruction, Value[] values_used, SourceInfo address)
    {
        foreach (var v in values_used)
            v.UsedBy.Add(instruction);
        block.Add((instruction, address));
    }

    protected void AddRange((Instruction, Value[])[] array, SourceInfo address)
    {
        foreach (var (instr, values) in array)
            Add(instr, values, address);
    }
}
