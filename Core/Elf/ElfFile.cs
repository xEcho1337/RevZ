using System.Collections.Generic;
using Disassembler.Core.Elf.Section;
using Disassembler.Core.Elf.Symbol;
using Disassembler.Core.Section;

namespace Disassembler.Core.Elf;

public class ElfFile
{
    public ElfType Type { get; set; }
    
    public ElfArch Architecture { get; set; }
    
    public uint Version { get; set; }
    
    public ulong EntryPoint { get; set; }

    public bool IsStripped => GetSection(".symtab") != null;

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

    /// <summary>
    /// A list of the functions contained in the ELF file
    /// </summary>
    public List<ElfFunction> Functions { get; } = [];

    /// <summary>
    /// A list of all the instructions contained in the ELF file
    /// </summary>
    public List<InstructionX64> Instructions { get; } = [];

    public List<ElfSymbol> Symbols { get; } = [];

    /// <summary>
    /// Searches for a section with the requested name
    /// </summary>
    /// <param name="name">The section name</param>
    /// <returns>The section if found, null otherwise</returns>
    public ElfSection? GetSection(string name)
    {
        return Sections.Find(x => x.Name == name);
    }
}