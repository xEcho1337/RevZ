namespace RevZ.Core.Elf;

public enum ElfSymbolType
{
    NoType   = 0,
    Object   = 1,
    Function = 2,
    Section  = 3,
    File     = 4,
    Common   = 5,
    TLS      = 6
}

public record ElfSymbol(string Name, ElfSymbolEntry Entry)
{
    public ElfSymbolType Type => (ElfSymbolType) (Entry.Info & 0x0F);
}

public class ElfSymbolEntry
{
    public uint NameOffset { get; set; }
    public byte Info { get; set; }
    public byte Other { get; set; }
    public ushort Section { get; set; }
    public ulong Address { get; set; }
    public ulong Size { get; set; }
}
