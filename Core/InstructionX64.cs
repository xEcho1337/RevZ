using System.Collections.Generic;

namespace Disassembler.Core;

public class InstructionX64(ulong address, string mnemonic, List<IOperand> operands)
{
    public string AddressFormatted => $"0x{Address:X8}";
    public ulong Address { get; set; } = address;
    public string Mnemonic { get; set; } = mnemonic;   // mov, add, call
    public List<IOperand> Operands { get; set; } = operands;
}