using System.Collections.Immutable;

namespace RevZ.Core.IR.IRBuilder;

public record CallingConvention(string Name, 
    bool Default,
    ImmutableArray<Register> Arguments,
    Register Output) {
    
    public ImmutableArray<Register> CallerSaved { get; init; } = [];

    public override string ToString() => Name;
}
