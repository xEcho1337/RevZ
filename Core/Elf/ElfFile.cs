using System;
using System.Collections.Generic;
using System.Linq;
using Revbro.Core.Elf.Section;
using Revbro.Core.Elf.Symbol;

namespace Revbro.Core.Elf;

public class ElfFile
{
    /// <summary>
    /// Specifies the type of ELF file (exectuable, shared, etc)
    /// </summary>
    public ElfType Type { get; set; }
    
    /// <summary>
    /// Specifies the architecture the instructions are encoded in (x86, x64, arm)
    /// </summary>
    public ElfArch Architecture { get; set; }
    
    /// <summary>
    /// Specifies the version of this ELF file (usually 1)
    /// </summary>
    public uint Version { get; set; }
    
    /// <summary>
    /// Specifies the entry point of the ELF file as the address
    /// </summary>
    public ulong EntryPoint { get; set; }

    /// <summary>
    /// Specifies whether the ELF file is stripped (contains no symtable)
    /// </summary>
    public bool IsStripped => GetSection(".symtab") == null;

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
    // TODO: REMOVE THIS!! There is `GetFunctions`
    public List<ElfFunction> Functions { get; } = [];

    /// <summary>
    /// A list of all the instructions contained in the ELF file
    /// </summary>
    public List<Instruction> Instructions { get; } = [];

    /// <summary>
    /// A list of all the symbols contained in the ELF file
    /// </summary>
    public List<ElfSymbol> Symbols { get; } = [];

    /// <summary>
    /// A list of all the relocations in the ELF file.
    /// The map contains (address, name) pairs
    /// </summary>
    public Dictionary<ulong, string> Relocations { get; set; } = [];

    /// <summary>
    /// Searches for a section with the requested name
    /// </summary>
    /// <param name="name">The section name</param>
    /// <returns>The section if found, null otherwise</returns>
    public ElfSection? GetSection(string name)
    {
        return Sections.Find(x => x.Name == name);
    }

    public ElfFunction[] GetFunctions()
    {
        var symbols = Symbols.Where(s => !string.IsNullOrEmpty(s.Name) && s.Type == ElfSymbolType.Function);

        var functions = new ElfFunction[symbols.Count()];
        uint idx = 0;

        foreach (var sym in symbols)
            functions[idx++] = new(sym.Name, sym.Entry.Address, sym.Entry.Section);

        return functions;
    }
}
