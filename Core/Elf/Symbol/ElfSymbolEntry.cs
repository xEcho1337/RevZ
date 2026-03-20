namespace Disassembler.Core.Elf.Symbol;

public class ElfSymbolEntry
{
    public uint NameOffset { get; set; }
    public byte Info { get; set; }
    public byte Other { get; set; }
    public ushort Section { get; set; }
    public ulong Address { get; set; }
    public ulong Size { get; set; }
}