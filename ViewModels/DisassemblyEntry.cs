using Disassembler.Core;

namespace Disassembler.ViewModels;

public abstract class DisassemblyEntry
{
    public ulong Address { get; init; }
    public string AddressFormatted => $"0x{Address:X8}";
}

public class InstructionEntry : DisassemblyEntry
{
    public Instruction? Instruction { get; init; }
}

public class LabelEntry : DisassemblyEntry
{
    public string? Name { get; set; }
}