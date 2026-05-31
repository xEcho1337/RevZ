using System.Collections.Generic;
using System.Collections.Immutable;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.IR;

public class Function(string name, SourceInfo start_address)
{
    public SourceInfo StartAddress { get; } = start_address;

    public string Name { get; set; } = name;
    public TypeInfo Type { get; set; } = new VoidType();
    public ImmutableArray<(TypeInfo, string)> Parameters = [];
    public CallingConvention? CallConv;

    public List<BasicBlock> Blocks { get; set; } = [];

    public List<Value> Values { get; set; } = [];
}
