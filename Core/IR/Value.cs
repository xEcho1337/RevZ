using System.Collections.Generic;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.IR;

public record Value(string Name, uint Version, TypeInfo Type)
{
    public string Name { get; set; } = Name;
    public uint Version { get; set; } = Version;
    public TypeInfo Type { get; set; } = Type;

    public List<Instruction> UsedBy { get; init; } = [];

    public string GetNameVersion()
    {
        return $"{(char.IsDigit(Name[^1]) ? $"{Name}_" : Name)}{Version}";
    }

    public sealed override string ToString() =>
        this switch
        {
            Const v => $"{v.Immediate}",
            InitialRegisterValue v => $"INITIAL({v.GetNameVersion()})",

            Value v => v.GetNameVersion(),
        };
}

public record Const(string Name, uint Version, bool? _signed, byte _size, long Immediate) : Value(Name, Version, new IntType(_signed, _size));
public record InitialRegisterValue(Register Register, uint Version, TypeInfo Type) : Value(Register.Name, Version, Type);
