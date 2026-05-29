using System.Collections.Generic;

namespace Revbro.Core.IR;

public class Function(string name)
{
    public string Name { get; set; } = name;
    public List<BasicBlock> Blocks { get; set; } = [];
}
