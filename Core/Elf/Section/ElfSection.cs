using Disassembler.Core.Elf.Section;

namespace Disassembler.Core.Section;

public class ElfSection
{
    public ElfSectionHeader Header { get; init; }
    public string Name { get; init; } = "";
    public byte[] Data { get; init; } = [];

    public override string ToString()
    {
        return $"{Name}, @ 0x{Header.MemoryOffset:X8}, {Data.Length} bytes";
    }
}