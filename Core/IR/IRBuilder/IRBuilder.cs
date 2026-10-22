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

    // Address of the machine instruction that starts the current block. It is kept separate from
    // the instructions because some IR instructions (e.g. the Comparison generated for a Jcc) are
    // attached to the block with the address of an earlier machine instruction.
    private SourceInfo? blockEntryAddress;

    protected Dictionary<Register, Value> regs = [];

    const string GenericValueName = "x";

    // Dictionary<variable name, variable number>
    protected readonly Dictionary<string, uint> vars = [];

    protected NamedValue CreateNamedValue(string? _name, TypeInfo typeInfo)
    {
        var name = _name ?? GenericValueName;

        var version = vars.GetValueOrDefault(name);
        vars[name] = ++version;

        values.Add(new NamedValue(name, version, typeInfo));
        return (NamedValue)values[^1];
    }

    protected Const CreateConstValue(bool? signed, byte size, long immediate)
    {
        values.Add(new Const(signed, size, immediate));
        return (Const)values[^1];
    }

    protected InitialRegisterValue CreateInitialRegisterValue(Register reg, TypeInfo typeInfo)
    {
        var regName = reg.ToString();
        var version = vars.GetValueOrDefault(regName);
        vars[regName] = ++version;

        values.Add(new InitialRegisterValue(reg, version, typeInfo));
        return (InitialRegisterValue)values[^1];
    }
    private Value CreatePhiInstruction(string regName, TypeInfo typeInfo, BasicBlock[] blocks, Value[] inputs, SourceInfo address)
    {
        var name = $"phi_{regName}";
        var v = CreateNamedValue(name, typeInfo);

        block.Add((new Phi(v, blocks, inputs), address));
        return v;
    }

    protected Value GetRegister(Register reg, SourceInfo address)
    {
        // Check if the register was already assign in this block
        if (regs.TryGetValue(reg, out var regV))
            return regV;

        HashSet<(BasicBlock, Value)> regList = [];
        bool allTypesEqual = true;
        byte maxTypeSize = 0;

        {
            TypeInfo? lastType = null;
            foreach (var (predBlock, predRegs) in predecessors)
            {
                if (predRegs.TryGetValue(reg, out var pregV))
                {
                    if (lastType == null)
                        lastType = pregV.Type;

                    if (allTypesEqual && pregV.Type != lastType)
                        allTypesEqual = false;

                    if (pregV.Type.Size > maxTypeSize)
                        maxTypeSize = pregV.Type.Size;

                    regList.Add((predBlock, pregV));
                }
            }
        }

        Value v;
        switch (regList.Count)
        {
            // If the register was not found in the predecessors create a value
            case 0:
                v = CreateInitialRegisterValue(reg, new UnknownType(reg.Size));
                break;
            case 1:
                v = regList.First().Item2;
                break;

            // Create Phi
            default:
                TypeInfo type = allTypesEqual ? regList.First().Item2.Type : new UnknownType(maxTypeSize);
                v = CreatePhiInstruction(
                    reg.ToString(),
                    type,
                    regList
                        .Select(i => i.Item1).ToArray(),
                    regList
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

    /// <summary>
    /// Whether the current block must be closed before the instruction at <paramref name="address"/>.
    /// This is used to split blocks at jump targets that are not preceded by a branch.
    /// </summary>
    protected bool ShouldSplitAt(SourceInfo address)
        => block.Count > 0 && blockEntryAddress != address;

    /// <summary>
    /// Ends the current block with an implicit fall-through to <paramref name="address"/>.
    /// Register state is preserved: the edge is linear and the following block keeps using the
    /// same values.
    /// </summary>
    protected void SplitBlock(OperatorTarget target, Value targetValue, SourceInfo address)
    {
        var savedRegs = regs;
        AddBlock(new Branch(target, null), [targetValue], address);
        regs = savedRegs;
    }

    protected void BeginBlock(SourceInfo address)
    {
        blockEntryAddress ??= address;
    }

    protected void AddBlock(Instruction terminator, Value[]? valueUsed, SourceInfo address)
    {
        if (valueUsed != null)
        {
            foreach (var v in valueUsed)
                v.UsedBy.Add(terminator);
        }

        BasicBlock b = new(
            blockEntryAddress ?? address,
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
        blockEntryAddress = null;
    }

    protected void Add(Instruction instruction, Value valueUsed, SourceInfo address)
    {
        valueUsed.UsedBy.Add(instruction);
        block.Add((instruction, address));
    }

    protected void Add(Instruction instruction, Value[] valuesUsed, SourceInfo address)
    {
        foreach (var v in valuesUsed)
            v.UsedBy.Add(instruction);
        block.Add((instruction, address));
    }

    protected void AddRange((Instruction, Value[])[] array, SourceInfo address)
    {
        foreach (var (instr, values) in array)
            Add(instr, values, address);
    }
}
