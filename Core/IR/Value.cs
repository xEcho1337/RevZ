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

    public sealed override string ToString() => $"{Name}{Version}";
}

public record InitialRegisterValue(string Name, uint Version, TypeInfo Type) : Value(Name, Version, Type);
