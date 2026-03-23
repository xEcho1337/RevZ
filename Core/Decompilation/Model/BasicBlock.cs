using System.Collections.Generic;

namespace Disassembler.Core.Decompilation.Model;

public class BasicBlock
{
    public ulong StartAddress { get; set; }
    public List<Instruction> Instructions { get; set; } = [];
    public List<BasicBlock> Successors { get; set; } = [];
}