using System.Collections.Generic;
using Revbro.Core.Decompilation.Model;

namespace Revbro.Core.Decompilation.SSA;

public class SSA(List<BasicBlock> blocks)
{
    public List<BasicBlock> Blocks { get; } = blocks;
}
