using System;

namespace Revbro.Core.Decompilation.SSA;

// TODO: when C# 15 will be released use a union
public abstract record OperatorTarget
{
    public sealed override string ToString()
        => this switch
        {
            TargetRelative v => $"rel 0x{v.Value:X8}",
            TargetRegister v => v.Value.ToString(),
            TargetMemAddress v => v.Address.ToString(),

            _ => throw new NotImplementedException(),
        };
}

public record TargetRelative(long Value) : OperatorTarget;
public record TargetRegister(Value Value) : OperatorTarget;
public record TargetMemAddress(MemoryAddress Address) : OperatorTarget;
