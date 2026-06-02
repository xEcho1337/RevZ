using System;

namespace Revbro.Core.IR;

// TODO: when C# 15 will be released use a union
public abstract record OperatorTarget(Value Value)
{
    public Value Value { get; set; } = Value;

    public sealed override string ToString()
        => this switch
        {
            TargetAbsolute v => $"0x{((Const)v.Value).Immediate:X}",
            TargetRegister v => v.Value.ToString(),
            TargetMemAddress v => v.Address.ToString(),

            _ => throw new NotImplementedException(),
        };
}

public record TargetAbsolute(Const Const) : OperatorTarget(Const);
public record TargetRegister(Value Value) : OperatorTarget(Value);
public record TargetMemAddress(Value Address) : OperatorTarget(Address);
