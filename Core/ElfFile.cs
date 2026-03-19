using System.Collections.Generic;
using Disassembler.Core.Section;

namespace Disassembler.Core;

public class ElfFile
{
    /// <summary>
    /// Whether the ELF is 32 bits or 64 bits
    /// </summary>
    public bool Is64Bit { get; set; }

    /// <summary>
    /// Whether the ELF is encoded in Little-Endian or Big-Endian
    /// </summary>
    public bool IsLittleEndian { get; set; }
    
    /// <summary>
    /// Offset in the binary to find the sections table
    /// </summary>
    public ulong SectionHeaderOffset { get; set; }
    
    /// <summary>
    /// Specifies how big each section header is (64 bytes normally)
    /// </summary>
    public ushort SectionHeaderEntrySize { get; set; }

    /// <summary>
    /// Specifies how many sections there are
    /// </summary>
    public ushort SectionHeaderCount { get; set; }
    
    /// <summary>
    /// Specifies which section contains the names of the other sections
    /// </summary>
    public ushort SectionNameTableIndex { get; set; }

    /// <summary>
    /// A list of the ELF section headers
    /// </summary>
    public List<ElfSectionHeader> SectionHeaders { get; } = [];

    /// <summary>
    /// A list of ELF file sections, containing the name and the data
    /// </summary>
    public List<ElfSection> Sections { get; } = [];
}