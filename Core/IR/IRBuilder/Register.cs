namespace Revbro.Core.IR.IRBuilder;

public readonly record struct Register(string Name, byte Size, bool StackPointer)
{
    public override string ToString()
        => Name;
}

