namespace Disassembler.Core.Elf.Symbol;

public class ElfSymbol(string name, ElfSymbolEntry entry)
{
    public string Name { get; } = name;
    public ElfSymbolEntry Entry { get; } = entry;
    public ElfSymbolType Type => (ElfSymbolType) (Entry.Info & 0x0F);
}