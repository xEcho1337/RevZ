using System.Collections.Generic;
using Disassembler.Core.Elf.Section;

namespace Disassembler.Core;

public class Instruction(ElfSection? section, ulong address, string mnemonic, List<IOperand> operands)
{
    public Instruction(ulong address, string mnemonic, List<IOperand> operands) 
        : this(null, address, mnemonic, operands)
    {
    }

    public ElfSection? Section = section;
    public string AddressFormatted => $"0x{Address:X8}";
    public ulong Address { get; set; } = address;
    public string Mnemonic { get; set; } = mnemonic.ToLower();   // mov, add, call
    public List<IOperand> Operands { get; set; } = operands;
    public string? Comment { get; set; }
    public bool HasComment => !string.IsNullOrWhiteSpace(Comment);
}