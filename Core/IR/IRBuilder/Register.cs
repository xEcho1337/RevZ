namespace RevZ.Core.IR.IRBuilder;

public readonly record struct Register(string Name, byte Size, bool StackPointer, byte Offset = 0)
{
    // Registers with the same name address the same storage even when accessed with
    // different widths (e.g. RAX and EAX), so they must be the same dictionary key.
    public bool Equals(Register other) => Name == other.Name;

    public override int GetHashCode() => Name.GetHashCode();

    public override string ToString()
        => Name;
}

