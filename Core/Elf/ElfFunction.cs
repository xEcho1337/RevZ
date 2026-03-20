namespace Disassembler.Core.Elf;

public class ElfFunction(string name, ulong address)
{
    public string Name { get; set; } = name;
    public ulong Address { get; set; } = address;
}