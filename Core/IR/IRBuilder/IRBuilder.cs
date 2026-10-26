global using SourceInfo = ulong;

using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Revbro.Core.IR.IRBuilder;

public abstract class IrBuilder
{
    protected readonly List<BasicBlock> Blocks = [];
    protected readonly List<(BasicBlock, FrozenDictionary<Register, Value>)> Predecessors = [];
    protected readonly List<Value> Values = [];
    protected Dictionary<Register, Value> Regs = [];

    private List<(Instruction, SourceInfo)> _block = [];
    // Kept separate from the instructions: optimizations can remove the first one.
    private SourceInfo? _blockEntryAddress;
    private readonly Dictionary<string, uint> _vars = [];

    private const string GenericValueName = "x";

    protected NamedValue CreateNamedValue(string? _name, TypeInfo typeInfo)
    {
        var name = _name ?? GenericValueName;

        var version = _vars.GetValueOrDefault(name);
        _vars[name] = ++version;

        Values.Add(new NamedValue(name, version, typeInfo));
        return (NamedValue)Values[^1];
    }

    protected Const CreateConstValue(bool? signed, byte size, long immediate)
    {
        Values.Add(new Const(signed, size, immediate));
        return (Const)Values[^1];
    }

    private InitialRegisterValue CreateInitialRegisterValue(Register reg, TypeInfo typeInfo)
    {
        var regName = reg.ToString();
        var version = _vars.GetValueOrDefault(regName);
        _vars[regName] = ++version;

        Values.Add(new InitialRegisterValue(reg, version, typeInfo));
        return (InitialRegisterValue)Values[^1];
    }
    
    private NamedValue CreatePhiInstruction(string regName, TypeInfo typeInfo, BasicBlock[] blocks, Value[] inputs, SourceInfo address)
    {
        var name = $"phi_{regName}";
        var v = CreateNamedValue(name, typeInfo);

        _block.Add((new Phi(v, blocks, inputs), address));
        return v;
    }

    protected Value GetRegister(Register reg, SourceInfo address)
    {
        if (Regs.TryGetValue(reg, out var regV))
            return regV;

        HashSet<(BasicBlock, Value)> regList = [];
        bool allTypesEqual = true;
        byte maxTypeSize = 0;

        {
            TypeInfo? lastType = null;
            foreach (var (predBlock, predRegs) in Predecessors)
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

        Value v = regList.Count switch
        {
            0 => CreateInitialRegisterValue(reg, new UnknownType(reg.Size)),
            1 => regList.First().Item2,
            _ => CreatePhiInstruction(reg.ToString(),
                allTypesEqual ? regList.First().Item2.Type : new UnknownType(maxTypeSize),
                regList.Select(i => i.Item1).ToArray(),
                regList.Select(i => i.Item2).ToArray(),
                address)
        };
            
        Regs[reg] = v;
        return v;
    }

    protected bool IsBlockEmpty() => _block.Count == 0;

    protected bool ShouldSplitAt(SourceInfo address) => _block.Count > 0 && _blockEntryAddress != address;

    // The edge is linear: the following block keeps the current register values.
    protected void SplitBlock(OperatorTarget target, Value targetValue, SourceInfo address)
    {
        var savedRegs = Regs;
        AddBlock(new Branch(target, null), [targetValue], address);
        Regs = savedRegs;
    }

    protected void BeginBlock(SourceInfo address)
    {
        _blockEntryAddress ??= address;
    }

    protected void AddBlock(Instruction terminator, Value[]? valueUsed, SourceInfo address)
    {
        if (valueUsed != null)
        {
            foreach (var v in valueUsed)
                v.UsedBy.Add(terminator);
        }

        BasicBlock b = new(
            _blockEntryAddress ?? address,
            Predecessors
                .Select(p => p.Item1)
                .ToList(),
            _block,
            (terminator, address)
        );

        Blocks.Add(b);
        Predecessors.Add((b, Regs.ToFrozenDictionary()));

        _block = [];
        Regs = [];
        _blockEntryAddress = null;
    }

    protected void Add(Instruction instruction, Value valueUsed, SourceInfo address)
    {
        valueUsed.UsedBy.Add(instruction);
        _block.Add((instruction, address));
    }

    protected void Add(Instruction instruction, Value[] valuesUsed, SourceInfo address)
    {
        foreach (var v in valuesUsed)
            v.UsedBy.Add(instruction);
        _block.Add((instruction, address));
    }

    protected void AddRange((Instruction, Value[])[] array, SourceInfo address)
    {
        foreach (var (instr, values) in array)
            Add(instr, values, address);
    }
}
