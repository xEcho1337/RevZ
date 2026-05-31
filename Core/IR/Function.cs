using System.Collections.Generic;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.IR;

public class Function(string name, SourceInfo start_address)
{
    public SourceInfo StartAddress { get; } = start_address;
    public string Name { get; set; } = name;
    public List<BasicBlock> Blocks { get; set; } = [];

    public List<Value> Values { get; set; } = [];

    // (callconv, args needed)
    public (CallingConvention, byte)? CallConv;
}
