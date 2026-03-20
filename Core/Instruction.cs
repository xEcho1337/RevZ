using System.Collections.Generic;

namespace Disassembler.Core;

public class Instruction(ulong address, string mnemonic, List<IOperand> operands)
{
    public string AddressFormatted => $"0x{Address:X8}";
    public ulong Address { get; set; } = address;
    public string Mnemonic { get; set; } = mnemonic.ToLower();   // mov, add, call
    public List<IOperand> Operands { get; set; } = operands;
    public string? Comment { get; set; }
    public bool HasComment => !string.IsNullOrWhiteSpace(Comment);
}