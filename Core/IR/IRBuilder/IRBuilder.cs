using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;

namespace RevZ.Core.IR.IRBuilder;

public record PredecessorEntry(BasicBlock Block, FrozenDictionary<Register, Value> Registers);

public abstract partial class IrBuilder
{
    protected readonly List<BasicBlock> Blocks = [];
    protected readonly List<PredecessorEntry> Predecessors = [];
    protected readonly List<Value> Values = [];
    protected Dictionary<Register, Value> Regs = [];

    private List<(Instruction, ulong)> _block = [];
    // Kept separate from the instructions: optimizations can remove the first one.
    private ulong? _blockEntryAddress;
    protected ulong? CurrentBlockEntryAddress => _blockEntryAddress;
    private readonly Dictionary<string, uint> _vars = [];
    private readonly Dictionary<(string Name, byte Offset, byte Size), Const> _partialConstants = [];
    // Tracks values produced by a zero extension so reading a low register
    // alias does not add a redundant mask around them.
    protected readonly Dictionary<Value, Value> _zeroExtendedSources = new(ReferenceEqualityComparer.Instance);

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

    protected InitialRegisterValue CreateInitialRegisterValue(Register reg, TypeInfo typeInfo)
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
        if ((reg.Offset != 0 || reg.Size != TypeInfo.Bit64)
            && _partialConstants.TryGetValue((reg.Name, reg.Offset, reg.Size), out var partial))
            return partial;

        if (TryGetRegisterAlias(Regs, reg, out var stored, out var alias))
            return ReadRegisterAlias(reg, stored, alias, address);

        if (_registerBlocks != null && _currentRegisterBlock != null)
        {
            var canonical = CanonicalRegister(reg);
            var incoming = ReadEntryRegister(_currentRegisterBlock, canonical);
            Regs[canonical] = incoming;
            return ReadRegisterAlias(reg, canonical, incoming, address);
        }

        HashSet<(BasicBlock, Value)> regList = [];
        bool allTypesEqual = true;
        byte maxTypeSize = 0;

        {
            TypeInfo? lastType = null;
            foreach (var (predBlock, predRegs) in Predecessors)
            {
                if (!TryGetRegisterAlias(predRegs, reg, out var predStored, out var raw))
                    continue;

                var pregV = ReadRegisterAlias(reg, predStored, raw, address);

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
            0 => CreateInitialRegisterValue(CanonicalRegister(reg), new UnknownType(TypeInfo.Bit64)),
            1 => regList.First().Item2,
            _ => CreatePhiInstruction(reg.ToString(),
                allTypesEqual ? regList.First().Item2.Type : new UnknownType(maxTypeSize),
                regList.Select(i => i.Item1).ToArray(),
                regList.Select(i => i.Item2).ToArray(),
                address)
        };

        Regs[reg] = v;
        if (regList.Count == 0)
            Regs[CanonicalRegister(reg)] = v;

        return regList.Count == 0
            ? ReadRegisterAlias(reg, CanonicalRegister(reg), v, address)
            : v;
    }

    protected virtual void WriteRegister(Register register, Value value, ulong address)
    {
        var full = CanonicalRegister(register);
        if (register.Offset == 0 && register.Size == full.Size)
        {
            RemovePartialConstants(full);
            SetRegister(full, value);
            return;
        }

        // In 64-bit mode every write to a 32-bit register zero-extends into
        // its canonical 64-bit register, even when the instruction is a
        // conditional move whose condition is false.  Handle constants before
        // the generic partial-register merge so stale high bits cannot leak
        // into the new value.
        if (register is { Offset: 0, Size: TypeInfo.Bit32 } && value is Const constant32)
        {
            SetRegister(full, new Const(false, full.Size, unchecked((uint)constant32.Immediate)));
            RemovePartialConstants(full);
            return;
        }

        var current = GetRegister(full, address);

        if (value is Const part && current is Const whole)
        {
            var partBits = register.Size * 8;
            var partMask = partBits >= 64 ? -1L : (1L << partBits) - 1;
            var shiftedMask = unchecked(partMask << (register.Offset * 8));
            var mergedConstant = (unchecked((ulong)whole.Immediate) & ~unchecked((ulong)shiftedMask))
                                 | ((unchecked((ulong)part.Immediate) << (register.Offset * 8))
                                    & unchecked((ulong)shiftedMask));
            SetRegister(full, new Const(false, full.Size, unchecked((long)mergedConstant)));
            RememberPartialConstant(register, part);
            return;
        }

        if (register is { Offset: 0, Size: TypeInfo.Bit32 })
        {
            var widened = CreateNamedValue("zext", new IntType(false, full.Size));
            Add(new ZeroExtend(widened, value, full.Size), value, address);
            _zeroExtendedSources[widened] = value;
            SetRegister(full, widened);
            return;
        }

        if (register.Size == full.Size)
        {
            SetRegister(full, value);
            return;
        }

        var bits = register.Size * 8;
        var shift = register.Offset * 8;
        var mask = bits >= 64 ? -1L : (1L << bits) - 1;
        mask <<= shift;

        var clear = CreateNamedValue("reg", new IntType(false, full.Size));
        var clearMask = CreateConstValue(false, full.Size, ~mask);
        Add(new BinaryOperation(BinaryOperation.Operator.And, clear, current, clearMask), [current, clearMask], address);

        var extended = value;
        if (value.Type.Size != full.Size)
        {
            var widened = CreateNamedValue("zext", new IntType(false, full.Size));
            Add(new ZeroExtend(widened, value, full.Size), value, address);
            _zeroExtendedSources[widened] = value;
            extended = widened;
        }

        if (shift != 0)
        {
            var shifted = CreateNamedValue("reg", new IntType(false, full.Size));
            var shiftValue = CreateConstValue(false, TypeInfo.Bit8, shift);
            Add(new BinaryOperation(BinaryOperation.Operator.LShift, shifted, extended, shiftValue), [extended, shiftValue], address);
            extended = shifted;
        }

        var merged = CreateNamedValue("reg", new IntType(false, full.Size));
        Add(new BinaryOperation(BinaryOperation.Operator.Or, merged, clear, extended), [clear, extended], address);
        SetRegister(full, merged);
        if (value is Const partialValue)
            RememberPartialConstant(register, partialValue);
    }

    private void RememberPartialConstant(Register register, Const value)
    {
        RemovePartialConstants(register, except: register);
        _partialConstants[(register.Name, register.Offset, register.Size)] = value;
    }

    private void RemovePartialConstants(Register register, Register? except = null)
    {
        foreach (var key in _partialConstants.Keys
                     .Where(key => key.Name == register.Name
                                   && (except == null
                                       || key.Offset != except.Value.Offset
                                       || key.Size != except.Value.Size))
                     .ToArray())
            _partialConstants.Remove(key);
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
        out Register storedRegister,
        out Value value)
    {
        foreach (var (existing, candidate) in values)
        {
            if (existing.Name != register.Name)
                continue;

            storedRegister = existing;
            value = candidate;
            return true;
        }

        storedRegister = default;
        value = null!;
        return false;
    }

    private Value ReadRegisterAlias(Register requested, Register stored, Value value, ulong address)
    {
        if (requested.Offset == stored.Offset && requested.Size == stored.Size)
            return value;

        var bits = requested.Size * 8;
        var shift = (requested.Offset - stored.Offset) * 8;
        if (value is Const constant)
        {
            var raw = unchecked((ulong)constant.Immediate);
            raw = shift >= 0 ? raw >> shift : raw << -shift;
            if (bits < 64)
                raw &= (1UL << bits) - 1;
            return new Const(false, requested.Size, unchecked((long)raw));
        }

        Value sliced = value;
        if (shift > 0)
        {
            var shifted = CreateNamedValue("alias", new IntType(false, stored.Size));
            var amount = CreateConstValue(false, TypeInfo.Bit8, shift);
            Add(new BinaryOperation(BinaryOperation.Operator.RShift, shifted, sliced, amount), [sliced, amount], address);
            sliced = shifted;
        }

        // A low read of a zero-extended value is already the zero-extended
        // source. Masking it again only produces redundant `& 0xFFFFFFFF`
        // noise on every 32-bit operation.
        if (shift == 0
            && _zeroExtendedSources.TryGetValue(sliced, out var zeroExtendedSource)
            && zeroExtendedSource.Type.Size <= requested.Size)
        {
            if (zeroExtendedSource.Type.Size == requested.Size)
                return zeroExtendedSource;

            var widened = CreateNamedValue("zext", new IntType(false, requested.Size));
            Add(new ZeroExtend(widened, zeroExtendedSource, requested.Size), zeroExtendedSource, address);
            _zeroExtendedSources[widened] = zeroExtendedSource;
            return widened;
        }

        if (bits < stored.Size * 8)
        {
            var masked = CreateNamedValue("alias", new IntType(false, requested.Size));
            var mask = CreateConstValue(false, stored.Size, bits >= 64 ? -1 : (1L << bits) - 1);
            Add(new BinaryOperation(BinaryOperation.Operator.And, masked, sliced, mask), [sliced, mask], address);
            sliced = masked;
        }

        return sliced;
    }

    private static Register CanonicalRegister(Register register)
        => register with { Size = TypeInfo.Bit64, Offset = 0 };

    protected bool IsBlockEmpty() => _blockEntryAddress == null;

    protected bool ShouldSplitAt(ulong address) => _blockEntryAddress != null && _blockEntryAddress != address;

    // The edge is linear: the following block keeps the current register values.
    protected void SplitBlock(OperatorTarget target, Value targetValue, ulong address)
    {
        var savedRegs = Regs;
        AddBlock(new Branch(target, null), [targetValue], address);
        if (_registerBlocks == null)
            Regs = savedRegs;
        _partialConstants.Clear();
    }

    protected void BeginBlock(ulong address)
    {
        if (_blockEntryAddress == null && _registerBlocks != null)
        {
            if (!_registerBlocks.TryGetValue(address, out _currentRegisterBlock))
                _registerBlocks[address] = _currentRegisterBlock = new RegisterBlock(address, []);
            _currentRegisterBlock.Instructions = _block;
            _partialConstants.Clear();
        }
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
                .Select(p => p.Block)
                .ToList(),
            _block,
            (terminator, address)
        );

        Blocks.Add(b);
        if (_currentRegisterBlock != null)
        {
            _currentRegisterBlock.Block = b;
            _currentRegisterBlock.Output = new Dictionary<Register, Value>(Regs);
            _currentRegisterBlock = null;
        }
        Predecessors.Add(new PredecessorEntry(b, Regs.ToFrozenDictionary()));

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
