namespace Disassembler.Core.Elf.Section;

public class ElfSection(ElfSectionHeader header, string name, byte[] data)
{
    public ElfSectionHeader Header { get; init; } = header;
    public string Name { get; init; } = name;
    public byte[] Data { get; init; } = data;

    public override string ToString()
    {
        return $"{Name}, @ 0x{Header?.Address:X8}, {Data.Length} bytes";
    }
}