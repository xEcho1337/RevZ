using System.Collections.Immutable;

namespace Revbro.Core.IR.IRBuilder;

public record CallingConvention(string Name, bool Default, ImmutableArray<Register> Arguments, Register Output)
{
    /// <summary>Registers whose value may be destroyed by a call.</summary>
    public ImmutableArray<Register> CallerSaved { get; init; } = [];

    public override string ToString()
        => Name;
}
