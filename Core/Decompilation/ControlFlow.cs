using System.Collections.Generic;

namespace Disassembler.Core.Decompilation;

public sealed class BasicBlock(ulong address)
{
    public ulong Address { get; } = address;
    public List<Instruction> Instructions { get; } = [];
    public List<BasicBlock> Successors { get; } = [];
}

public sealed class CompareState(string mnemonic, IReadOnlyList<IOperand> operands)
{
    public IReadOnlyList<IOperand> Operands { get; } = operands;
    public bool IsTest { get; } = mnemonic == "test";
}

public sealed class BlockInfo(BasicBlock block)
{
    public BasicBlock Block { get; } = block;
    public List<string> Statements { get; set; } = [];
    public CompareState? LastCompare { get; set; }
    public string? LastReturnExpr { get; set; }
    public TerminalKind Terminal { get; set; } = TerminalKind.None;
    public ulong? TargetTrue { get; set; }
    public ulong? TargetFalse { get; set; }
}

public enum TerminalKind
{
    None,
    Return,
    Jump,
    CondJump
}
