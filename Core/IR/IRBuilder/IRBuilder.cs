using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;

namespace RevZ.Core.IR.IRBuilder;

public abstract class IrBuilder
{
    protected readonly List<BasicBlock> Blocks = [];
    protected readonly List<(BasicBlock, FrozenDictionary<Register, Value>)> Predecessors = [];
    protected readonly List<Value> Values = [];
    protected Dictionary<Register, Value> Regs = [];

    private List<(Instruction, ulong)> _block = [];
    // Kept separate from the instructions: optimizations can remove the first one.
    private ulong? _blockEntryAddress;
    private readonly Dictionary<string, uint> _vars = [];

    private const string GenericValueName = "x";

    protected NamedValue CreateNamedValue(string? name, TypeInfo typeInfo)
    {
        var finalName = name ?? GenericValueName;

        var version = _vars.GetValueOrDefault(finalName);
        _vars[finalName] = ++version;

        Values.Add(new NamedValue(finalName, version, typeInfo));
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
    
    private NamedValue CreatePhiInstruction(string regName, TypeInfo typeInfo, BasicBlock[] blocks, Value[] inputs, ulong address)
    {
        var name = $"phi_{regName}";
        var v = CreateNamedValue(name, typeInfo);

        _block.Add((new Phi(v, blocks, inputs), address));
        return v;
    }

    protected Value GetRegister(Register reg, ulong address)
    {
        if (TryGetRegisterAlias(Regs, reg, out var alias))
            return alias;

        HashSet<(BasicBlock, Value)> regList = [];
        bool allTypesEqual = true;
        byte maxTypeSize = 0;

        {
            TypeInfo? lastType = null;
            foreach (var (predBlock, predRegs) in Predecessors)
            {
                if (!TryGetRegisterAlias(predRegs, reg, out var pregV))
                    continue;

                if (lastType == null)
                    lastType = pregV.Type;

                if (allTypesEqual && pregV.Type != lastType)
                    allTypesEqual = false;

                if (pregV.Type.Size > maxTypeSize)
                    maxTypeSize = pregV.Type.Size;

                regList.Add((predBlock, pregV));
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

    protected void SetRegister(Register register, Value value)
    {
        foreach (var alias in Regs.Keys
                     .Where(existing => existing.Name == register.Name)
                     .ToArray())
            Regs.Remove(alias);

        Regs[register] = value;
    }

    private static bool TryGetRegisterAlias(
        IEnumerable<KeyValuePair<Register, Value>> values,
        Register register,
        out Value value)
    {
        foreach (var (existing, candidate) in values)
        {
            if (existing.Name != register.Name)
                continue;

            value = candidate is Const constant && existing.Size != register.Size
                ? new Const(constant.Signed, register.Size, constant.Immediate)
                : candidate;
            return true;
        }

        value = null!;
        return false;
    }

    protected bool IsBlockEmpty() => _block.Count == 0;

    protected bool ShouldSplitAt(ulong address) => _block.Count > 0 && _blockEntryAddress != address;

    // The edge is linear: the following block keeps the current register values.
    protected void SplitBlock(OperatorTarget target, Value targetValue, ulong address)
    {
        var savedRegs = Regs;
        AddBlock(new Branch(target, null), [targetValue], address);
        Regs = savedRegs;
    }

    protected void BeginBlock(ulong address)
    {
        _blockEntryAddress ??= address;
    }

    protected void AddBlock(Instruction terminator, Value[]? valueUsed, ulong address)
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

    protected void Add(Instruction instruction, Value valueUsed, ulong address)
    {
        valueUsed.UsedBy.Add(instruction);
        _block.Add((instruction, address));
    }

    protected void Add(Instruction instruction, Value[] valuesUsed, ulong address)
    {
        foreach (var v in valuesUsed)
            v.UsedBy.Add(instruction);
        _block.Add((instruction, address));
    }

    protected void AddRange((Instruction, Value[])[] array, ulong address)
    {
        foreach (var (instr, values) in array)
            Add(instr, values, address);
    }
}
