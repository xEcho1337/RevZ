using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using RevZ.Core.Elf.Parser.Impl;

namespace RevZ.Core.Elf;

public class ElfFile
{
    /// <summary>
    /// Specifies the original path where this file was opened
    /// </summary>
    public string Path { get; set; }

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
    /// A list of all the symbols contained in the ELF file
    /// </summary>
    public List<ElfSymbol> Symbols { get; } = [];

    /// <summary>
    /// A list of all the relocations in the ELF file.
    /// The map contains (address, name) pairs
    /// </summary>
    public Dictionary<ulong, string> Relocations { get; set; } = [];

    public IReadOnlyList<ElfExternalFunction> GotFunctions
        => field ??= BuildGotFunctions();

    private IReadOnlyList<ElfExternalFunction> BuildGotFunctions()
    {
        var signatures = LoadSignatures();
        return Relocations
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Value))
            .GroupBy(entry => entry.Value)
            .Select(group =>
            {
                var entry = group.First();
                signatures.TryGetValue(group.Key, out var signature);
                return new ElfExternalFunction(group.Key, entry.Key, signature);
            })
            .ToArray();
    }

    private static Dictionary<string, string> LoadSignatures()
    {
        var paths = new[]
        {
            System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "musl-signatures.txt"),
            System.IO.Path.Combine(Environment.CurrentDirectory, "Assets", "musl-signatures.txt"),
        };

        var path = paths.FirstOrDefault(File.Exists);
        if (path == null)
            return [];

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(path))
        {
            var separator = line.IndexOf("::", StringComparison.Ordinal);
            if (separator < 0)
                continue;

            var declaration = line[(separator + 2)..].Trim();
            var match = Regex.Match(declaration, @"(?<name>[A-Za-z_]\w*)\s*\(");
            if (match.Success)
                result.TryAdd(match.Groups["name"].Value, declaration);
        }

        return result;
    }

    /// <summary>
    /// All disassembled instructions from executable sections
    /// </summary>
    public List<AsmInstruction> Instructions { get; } = [];


    private ElfFunction[]? _functions;
    public ElfFunction[] Functions => _functions ??= GetFunctions();

    /// <summary>Replaces the lazily discovered function list with inferred functions.</summary>
    public void SetFunctions(ElfFunction[] functions) => _functions = functions;

    /// <summary>
    /// Searches for a section with the requested name
    /// </summary>
    /// <param name="name">The section name</param>
    /// <returns>The section if found, null otherwise</returns>
    public ElfSection? GetSection(string name)
    {
        return Sections.Find(x => x.Name == name);
    }

    public int? GetSectionIndex(string name)
    {
        var idx = Sections.FindIndex(x => x.Name == name);
        return idx == -1 ? null : idx;
    }

    private ulong GetFunctionSize(ElfSymbol[] functions, int symIdx)
    {
        var sym = functions[symIdx];

        if (sym.Entry.Size != 0)
            return sym.Entry.Size;

        if (functions.Length > symIdx + 1)
        {
            var nextFunc = functions[symIdx + 1];
            return nextFunc.Entry.Address - sym.Entry.Address;
        }
        else
        {
            var currentSection = Sections[sym.Entry.Section];
            var nextSectionAddress = currentSection.Header.Address + (ulong)currentSection.Data.Length;
            return nextSectionAddress - sym.Entry.Address;
        }
    }

    private static ulong GetPltFunctionSize(ElfSection plt, ulong pltAddress, ulong? nextPltAddress)
    {
        if (nextPltAddress is ulong addr)
        {
            return addr - pltAddress;
        }
        else
        {
            var nextSectionAddress = plt.Header.Address + (ulong)plt.Data.Length;
            return nextSectionAddress - pltAddress;
        }
    }

    private ElfFunction[] GetFunctions()
    {
        const ulong ShfExecInstr = 0x4;
        var functionSyms = Symbols.Where(s =>
            !string.IsNullOrEmpty(s.Name)
            && s.CheckIsFunction()
            && s.Entry.Section < SectionHeaders.Count
            && (SectionHeaders[s.Entry.Section].Flags & ShfExecInstr) != 0);
        var functionsBySection = functionSyms
            .GroupBy(s => s.Entry.Section)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.Entry.Address).ToArray());

        List<ElfFunction> list = new(functionSyms.Count());

        foreach (var (sectionIndex, functions) in functionsBySection)
        {
            for (var i = 0; i < functions.Length; i++)
            {
                var sym = functions[i];
                var size = GetFunctionSize(functions, i);

                list.Add(new(sym.Name, sym.Entry.Address, sym.Entry.Section, size));
            }
        }

        // Newer toolchains put lazy PLT entries in .plt.sec.  Unlike .plt,
        // .plt.sec has no resolver slot, so its first entry is index zero.
        var pltIndex = GetSectionIndex(".plt.sec") ?? GetSectionIndex(".plt");
        var relaPlt = GetSection(".rela.plt.sec") ?? GetSection(".rela.plt");
        // A static ELF can have .rela.plt entries for IFUNC resolvers without
        // a linked symbol table (sh_link == SHN_UNDEF).
        if (pltIndex is int pltSectionIndex && relaPlt is ElfSection pltRelocations
            && pltRelocations.Header.Link > 0 && pltRelocations.Header.Link < SectionHeaders.Count
            && SectionHeaders[(int)pltRelocations.Header.Link].Link > 0
            && SectionHeaders[(int)pltRelocations.Header.Link].Link < SectionHeaders.Count)
        {
            var plt = Sections[pltSectionIndex];

            var pltBase = plt.Header.Address;
            var pltEntrySize = plt.Header.EntrySize != 0
                ? plt.Header.EntrySize
                : 16UL;
            var pltBias = plt.Name == ".plt" && pltBase != 0 && pltEntrySize != 0
                ? 1UL
                : 0UL;

            var dynsymsHeader = SectionHeaders[(int)pltRelocations.Header.Link];
            var dynsymsSection = Sections.Find(s => s.Header == dynsymsHeader)!;

            var dynstrHeader = SectionHeaders[(int)dynsymsHeader.Link];
            var dynstrSection = Sections.Find(s => s.Header == dynstrHeader)!;

            // Relocation records refer to the dynamic symbol table by index;
            // preserve the table order instead of sorting by symbol address.
            var dynsyms = SymTableProcessor.ReadSymbolTable(dynsymsSection, dynstrSection, true)
                .ToArray();

            var entrySize = pltRelocations.Header.EntrySize != 0
                ? pltRelocations.Header.EntrySize
                : Is64Bit ? 24UL : 12UL;
            int count = (int)pltRelocations.Header.Size / (int)entrySize;
            list.EnsureCapacity(list.Count + count + 1);

            using var ms = new MemoryStream(pltRelocations.Data);
            using var br = new BinaryReader(ms);

            for (int i = 0; i < count; i++)
            {
                ulong info;

                if (Is64Bit)
                {
                    _ = br.ReadUInt64();
                    info = br.ReadUInt64();
                    _ = br.ReadInt64();
                }
                else
                {
                    _ = br.ReadUInt32();
                    info = br.ReadUInt32();
                    _ = br.ReadInt32();
                }

                var symbolIndex = Is64Bit
                    ? (uint)(info >> 32)
                    : (uint)(info >> 8);

                if (symbolIndex == 0 || symbolIndex >= dynsyms.Length)
                    continue;

                var sym = dynsyms[(int)symbolIndex];
                if (!string.IsNullOrWhiteSpace(sym.Name))
                {
                    var pltAddress = pltBase + (pltEntrySize * ((ulong)i + pltBias));
                    ulong? nextPltAddress = count > i + 1
                        ? pltBase + (pltEntrySize * ((ulong)i + 1 + pltBias))
                        : null;

                    var size = GetPltFunctionSize(plt, pltAddress, nextPltAddress);
                    list.Add(new(sym.Name, pltAddress, pltSectionIndex, size));
                }
            }

            if (plt.Name == ".plt")
                list.Add(new("plt", pltBase, pltSectionIndex, pltEntrySize));
        }

        return list.ToArray();
    }

    public ElfFunction? FindEntryPoint()
    {
        return Functions.FirstOrDefault(function => function.Address == EntryPoint)
               ?? Functions
                   .Where(function => function.Address <= EntryPoint
                                      && (function.Size == 0
                                          || EntryPoint < function.Address + function.Size))
                   .OrderByDescending(function => function.Address)
                   .FirstOrDefault();
    }
}
