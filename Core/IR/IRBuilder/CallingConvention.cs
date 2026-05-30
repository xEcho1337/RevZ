using System.Collections.Immutable;

namespace Revbro.Core.IR.IRBuilder;

public record CallingConvention(string Name, bool Default, ImmutableArray<Register> Arguments, Register Output)
{
    public override string ToString()
        => Name;
}
