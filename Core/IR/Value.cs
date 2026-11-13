using System.Collections.Generic;
using RevZ.Core.IR.IRBuilder;
using RevZ.Core.Utils;

namespace RevZ.Core.IR;

public abstract record Value(TypeInfo Type)
{
    public TypeInfo Type { get; } = Type;
    public List<Instruction> UsedBy { get; } = [];
}

public record NamedValue(string Name, uint Version, TypeInfo Type) : Value(Type)
{
    public string Name { get; set; } = Name;
    public uint Version { get; } = Version;

    public override string ToString()
    {
        // Version one is the canonical value.  Add a suffix only when the
        // same IR name has more than one SSA value.
        return Version == 1 ? Name : $"{(char.IsDigit(Name[^1]) ? $"{Name}_" : Name)}{Version}";
    }
}

public record Const(bool? Signed, byte Size, long Immediate) : Value(new IntType(Signed, Size))
{
    public override string ToString() => $"{Immediate}";
}

public record InitialRegisterValue(Register Register, uint Version, TypeInfo Type)
    : NamedValue(Register.Name, Version, Type)
{
    public override string ToString() => base.ToString();
}

public sealed record InlineLoadValue(Value Address, TypeInfo Type) : Value(Type)
{
    public override string ToString() => $"LOAD({Address})";
}

/// <summary>An address relative to an x86 segment base such as fs or gs.</summary>
public sealed record SegmentMemoryAddress(string Segment, long Displacement, TypeInfo Type) : Value(Type)
{
    public override string ToString() => $"{Segment}:[0x{Displacement:X}]";
}

public sealed record InlineCallValue(Call Call, TypeInfo Type) : Value(Type)
{
    public override string ToString() => $"CALL({Call})";
}

/// <summary>A string literal materialized as an IR pointer value.</summary>
public sealed record StringLiteralValue(string Text, byte PointerSize)
    : Value(new PointerType(new IntType(true, 1), PointerSize))
{
    public override string ToString() => $"STRING(\"{TextEscaper.StringLiteral(Text)}\")";
}
