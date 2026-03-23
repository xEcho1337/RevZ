using System.Collections.Generic;
using Disassembler.Core.Elf.Section;

namespace Disassembler.Core;

public class Instruction(ElfSection? section, ulong address, int length, string mnemonic, List<IOperand> operands)
{
    public Instruction(ulong address, string mnemonic, List<IOperand> operands) 
        : this(null, address, 0, mnemonic, operands)
    {
    }

    public readonly ElfSection? Section = section;
    public ulong Address { get; set; } = address;
    public int Length { get; set; } = length;
    public string Mnemonic { get; set; } = mnemonic.ToLower();   // mov, add, call
    public List<IOperand> Operands { get; set; } = operands;
    public string? Comment { get; set; }
    public bool HasComment => !string.IsNullOrWhiteSpace(Comment);
}