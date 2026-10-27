namespace RevZ.Core.Elf;

public record ElfSection(ElfSectionHeader Header, string Name, byte[] Data)
{
    public override string ToString()
    {
        return $"{Name}, @ 0x{Header.Address:X8}, {Data.Length} bytes";
    }
}

public class ElfSectionHeader
{
    public uint NameIndex { get; init; } // sh_name
    public uint Type { get; set; } // sh_type
    public ulong Flags { get; set; } // sh_flags
    public ulong Address { get; set; } // sh_addr
    public ulong Offset { get; set; } // sh_offset
    public ulong Size { get; set; } // sh_size
    public uint Link { get; set; } // sh_link
    public uint Info { get; set; } // sh_info
    public ulong EntrySize { get; set; } // sh_entsize
}
