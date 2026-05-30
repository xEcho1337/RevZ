namespace Revbro.Core.IR.IRBuilder;

public readonly record struct Register(string Name, byte Size)
{
    public override string ToString()
        => Name;
}

