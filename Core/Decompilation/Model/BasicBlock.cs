using System.Collections.Generic;

namespace Revbrrr.Core.Decompilation.Model;

public class BasicBlock
{
    public ulong StartAddress { get; set; }
    public List<Instruction> Instructions { get; set; } = [];
    public List<BasicBlock> Successors { get; set; } = [];
    public int Depth { get; set; } = 0;
}