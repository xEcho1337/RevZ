using System;
using System.Collections.Generic;
using System.Linq;
using RevZ.Core.IR;

namespace RevZ.Core.Analysis;

internal sealed class StackValueResolver(Function function, Func<ulong, string?>? resolveString)
{
    // Post-phi IR may contain multiple definitions. Do not treat those as SSA values.
    private readonly Dictionary<NamedValue, InstructionValue> _definitions = function.Blocks
        .SelectMany(block => block.Instructions).Select(pair => pair.Item1).OfType<InstructionValue>()
        .GroupBy(instruction => instruction.Result, ReferenceEqualityComparer.Instance)
        .Where(group => group.Count() == 1)
        .ToDictionary(group => group.First().Result, group => group.First(),
            (IEqualityComparer<NamedValue>)ReferenceEqualityComparer.Instance);

    public Value Unwrap(Value value)
    {
        var seen = new HashSet<Value>(ReferenceEqualityComparer.Instance);

        while (value is NamedValue named && seen.Add(value)
            && _definitions.GetValueOrDefault(named) is Copy copy)
            value = copy.Src;

        return value;
    }

    public long? Constant(Value value) => Unwrap(value) is Const constant ? constant.Immediate : null;

    public ulong? UnsignedConstant(Value value)
    {
        if (Unwrap(value) is not Const constant || constant.Size is 0 or > 8)
            return null;

        var raw = unchecked((ulong)constant.Immediate);
        return constant.Size == 8 ? raw : raw & ((1UL << (constant.Size * 8)) - 1);
    }

    public string? String(Value value) => Unwrap(value) switch
    {
        StringLiteralValue literal => literal.Text,
        Const { Immediate: >= 0 } constant => resolveString?.Invoke((ulong)constant.Immediate),
        _ => null
    };

    public long? StackOffset(Value value) => StackOffset(value, new HashSet<Value>(ReferenceEqualityComparer.Instance));

    private long? StackOffset(Value value, HashSet<Value> path)
    {
        value = Unwrap(value);

        if (!path.Add(value))
            return null;

        if (value is InitialRegisterValue { Register.Name: "rsp" })
            return 0;

        if (value is not NamedValue named || !_definitions.TryGetValue(named, out var definition))
            return null;

        if (definition is Phi phi)
        {
            var offsets = phi.Inputs.Select(input => StackOffset(input, new HashSet<Value>(path,
                ReferenceEqualityComparer.Instance))).ToArray();
            return offsets.Length > 0 && offsets[0] is { } first && offsets.All(offset => offset == first) ? first : null;
        }

        if (function.PointerSize == 4 && definition is ZeroExtend extend && extend.Int.Type.Size >= 4)
            return StackOffset(extend.Int, path);

        if (definition is not BinaryOperation operation)
            return null;

        if (function.PointerSize == 4 && operation.Op == BinaryOperation.Operator.And
            && UnsignedConstant(operation.Rhs) == uint.MaxValue)
            return StackOffset(operation.Lhs, path);

        var displacement = Constant(operation.Rhs);
        var offset = StackOffset(operation.Lhs, new HashSet<Value>(path, ReferenceEqualityComparer.Instance));

        if (operation.Op == BinaryOperation.Operator.Add && offset is null && Constant(operation.Lhs) is { } prefix)
        {
            offset = StackOffset(operation.Rhs, path);
            displacement = prefix;
        }

        if (offset is null || displacement is null)
            return null;

        try
        {
            return operation.Op switch
            {
                BinaryOperation.Operator.Add => checked(offset + displacement),
                BinaryOperation.Operator.Sub => checked(offset - displacement),
                _ => null
            };
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    public InitialRegisterValue? EntryRegister(Value value)
    {
        var seen = new HashSet<Value>(ReferenceEqualityComparer.Instance);

        while (seen.Add(value))
        {
            value = Unwrap(value);

            if (value is InitialRegisterValue initial)
                return initial;

            if (value is not NamedValue named || !_definitions.TryGetValue(named, out var definition))
                return null;

            switch (definition)
            {
                case ZeroExtend extend:
                    value = extend.Int;
                    break;
                case BinaryOperation { Op: BinaryOperation.Operator.And } mask
                    when UnsignedConstant(mask.Rhs) is not null:
                    value = mask.Lhs;
                    break;
                default:
                    return null;
            }
        }

        return null;
    }

    public bool IsCanary(Value value)
    {
        value = Unwrap(value);
        var address = value is InlineLoadValue load ? load.Address
            : value is NamedValue named && _definitions.GetValueOrDefault(named) is Load instruction
                ? instruction.Address : null;
        return address is SegmentMemoryAddress { Segment: "fs", Displacement: 0x28 }
            or SegmentMemoryAddress { Segment: "gs", Displacement: 0x14 };
    }
}
