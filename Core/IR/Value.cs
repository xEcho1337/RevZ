using System.Collections.Frozen;
using System.Linq;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.IR;

public record Value(string Name, uint Version, TypeInfo Type)
{
    public string Name { get; init; } = Name;
    public uint Version { get; init; } = Version;
    public TypeInfo Type { get; set; } = Type;

    public void ChangeType(TypeInfo new_type)
    {
        Type = new_type;
    }

    public string GetNameVersion()
    {
        return $"{(char.IsDigit(Name[^1]) ? $"{Name}_" : Name)}{Version}";
    }

    public sealed override string ToString() =>
        this switch
        {
            Const v => $"{v.Immediate}",
            InitialRegisterValue v => $"INITIAL({v.GetNameVersion()})",
            Phi v => $"PHI({string.Join(", ", v.Inputs.Select(i => i.GetNameVersion()))})",

            Value v => v.GetNameVersion(),
        };
}

public record Const(string Name, uint Version, bool? _signed, byte _size, long Immediate) : Value(Name, Version, new IntType(_signed, _size));

public record InitialRegisterValue(Register Register, uint Version, TypeInfo Type) : Value(Register.Name, Version, Type);

public record Phi(string Name, uint Version, TypeInfo Type, FrozenSet<Value> Inputs) : Value(Name, Version, Type);
