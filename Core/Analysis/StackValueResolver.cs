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

        if (value is not NamedValue named || _definitions.GetValueOrDefault(named) is not BinaryOperation operation)
            return null;

        var displacement = Constant(operation.Rhs);
        var offset = StackOffset(operation.Lhs, path);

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
