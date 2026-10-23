using System.Collections.Generic;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.IR;

public abstract record Value(TypeInfo Type)
{
    public TypeInfo Type { get; set; } = Type;

    public List<Instruction> UsedBy { get; init; } = [];

    public sealed override string ToString() =>
        this switch
        {
            Const v => $"{v.Immediate}",
            InitialRegisterValue v => $"INITIAL({v.GetNameVersion()})",
            InlineLoadValue v => $"LOAD({v.Address})",
            InlineCallValue v => $"CALL({v.Call})",

            NamedValue v => v.GetNameVersion(),
        };
}

public record NamedValue(string Name, uint Version, TypeInfo Type) : Value(Type)
{
    public string Name { get; set; } = Name;
    public uint Version { get; set; } = Version;

    public string GetNameVersion()
    {
        // Version one is the canonical value.  Add a suffix only when the
        // same IR name has more than one SSA value.
        return Version == 1 ? Name : $"{(char.IsDigit(Name[^1]) ? $"{Name}_" : Name)}{Version}";
    }
}

public record Const(bool? _signed, byte _size, long Immediate) : Value(new IntType(_signed, _size));

public record InitialRegisterValue(Register Register, uint _version, TypeInfo Type) : NamedValue(Register.Name, _version, Type);

public sealed record InlineLoadValue(Value Address, TypeInfo ValueType) : Value(ValueType);
public sealed record InlineCallValue(Call Call, TypeInfo ValueType) : Value(ValueType);
