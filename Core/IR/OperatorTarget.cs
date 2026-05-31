using System;

namespace Revbro.Core.IR;

// TODO: when C# 15 will be released use a union
public abstract record OperatorTarget
{
    public sealed override string ToString()
        => this switch
        {
            TargetAbsolute v => $"0x{v.Value.Immediate:X}",
            TargetRegister v => v.Value.ToString(),
            TargetMemAddress v => v.Address.ToString(),

            _ => throw new NotImplementedException(),
        };
}

public record TargetAbsolute(Const Value) : OperatorTarget;
public record TargetRegister(Value Value) : OperatorTarget;
public record TargetMemAddress(Value Address) : OperatorTarget;
