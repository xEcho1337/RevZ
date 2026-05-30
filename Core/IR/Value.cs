using System.Collections.Frozen;
using System.Linq;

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
            InitialRegisterValue v => $"INITIAL({v.GetNameVersion()})",
            Phi v => $"PHI({string.Join(", ", v.Inputs.Select(i => i.GetNameVersion()))})",

            Value v => v.GetNameVersion(),
        };
}

public record InitialRegisterValue(string Name, uint Version, TypeInfo Type) : Value(Name, Version, Type);

public record Phi(string Name, uint Version, TypeInfo Type, FrozenSet<Value> Inputs) : Value(Name, Version, Type);
