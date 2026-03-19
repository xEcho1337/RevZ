namespace Disassembler.Core.Section;

public class ElfSectionHeader
{
    public uint NameIndex { get; init; } // sh_name
    public ulong MemoryOffset { get; set; } // sh_addr
    public ulong Offset { get; set; } // sh_offset
    public ulong Size { get; set; } // sh_size
}