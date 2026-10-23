using System;
using System.Collections.Generic;
using System.IO;
using Revbro.Core.Elf.Section;
using Revbro.Core.Utils;

namespace Revbro.Core.Elf.Parser.Impl;

public class RelocationProcessor : IProcessor
{
    public void Process(ElfFile file, BinaryReader reader)
    {
        file.Relocations = BuildRelocationMap(file);
    }
    
    private static Dictionary<ulong, string> BuildRelocationMap(ElfFile file)
    {
        const uint shtRela = 4;
        const uint shtRel = 9;

        var map = new Dictionary<ulong, string>();

        var pltSection = file.GetSection(".plt.sec") ?? file.GetSection(".plt");

        foreach (var section in file.Sections)
        {
            if (section.Header.Type != shtRela && section.Header.Type != shtRel) continue;
            if (section.Header.Link >= file.SectionHeaders.Count) continue;

            var symHeader = file.SectionHeaders[(int)section.Header.Link];
            var symSection = file.Sections.Find(s => s.Header == symHeader);
            
            if (symSection == null) continue;

            if (symHeader.Link >= file.SectionHeaders.Count) continue;
            
            var strHeader = file.SectionHeaders[(int)symHeader.Link];
            var strSection = file.Sections.Find(s => s.Header == strHeader);
            
            if (strSection == null) continue;

            var symbols = ReadSymbolNames(symSection, strSection, file.Is64Bit);
            if (symbols.Count == 0) continue;

            var isRela = section.Header.Type == shtRela;
            var entrySize = section.Header.EntrySize;
            if (entrySize == 0) entrySize = file.Is64Bit 
                ? isRela ? 24UL : 16UL
                : isRela ? 12UL : 8UL;

            var count = section.Header.Size / entrySize;
            using var ms = new MemoryStream(section.Data);
            using var br = new BinaryReader(ms);

            var isPltReloc = section.Name.Contains(".plt", StringComparison.OrdinalIgnoreCase);
            var pltEntrySize = GetPltEntrySize(pltSection);
            var pltBase = pltSection?.Header.Address ?? 0;
            var pltBias = pltSection?.Name == ".plt" && pltBase != 0 && pltEntrySize != 0
                ? 1UL
                : 0UL;
            ulong pltIndex = 0;

            for (var i = 0; i < (int)count; i++)
            {
                ulong offset;
                ulong info;

                if (file.Is64Bit)
                {
                    offset = br.ReadUInt64();
                    info = br.ReadUInt64();
                    if (isRela) br.ReadInt64();
                }
                else
                {
                    offset = br.ReadUInt32();
                    info = br.ReadUInt32();
                    if (isRela) br.ReadInt32();
                }

                var symbolIndex = file.Is64Bit
                    ? (uint)(info >> 32)
                    : (uint)(info >> 8);

                if (symbolIndex >= symbols.Count)
                {
                    if (isPltReloc) pltIndex++;
                    continue;
                }

                var name = symbols[(int)symbolIndex];
                if (!string.IsNullOrWhiteSpace(name))
                {
                    map.TryAdd(offset, name);

                    if (isPltReloc && pltBase != 0 && pltEntrySize != 0)
                    {
                        var pltAddress = pltBase + pltEntrySize * (pltIndex + pltBias);
                        map.TryAdd(pltAddress, name);
                    }
                }

                if (isPltReloc) pltIndex++;
            }
        }

        return map;
    }
    
    private static List<string> ReadSymbolNames(ElfSection symSection, ElfSection strSection, bool is64Bit)
        {
            var entrySize = symSection.Header.EntrySize == 0
                ? (is64Bit ? 24UL : 16UL)
                : symSection.Header.EntrySize;
            var count = symSection.Header.Size / entrySize;
    
            var names = new List<string>((int)count);
    
            using var ms = new MemoryStream(symSection.Data);
            using var br = new BinaryReader(ms);
    
            for (var i = 0; i < (int)count; i++)
            {
                var nameOffset = br.ReadUInt32();
                
                if (is64Bit)
                {
                    br.ReadByte(); // info
                    br.ReadByte(); // other
                    br.ReadUInt16(); // section
                    br.ReadUInt64(); // address
                    br.ReadUInt64(); // size
                }
                else
                {
                    br.ReadUInt32(); // address
                    br.ReadUInt32(); // size
                    br.ReadByte(); // info
                    br.ReadByte(); // other
                    br.ReadUInt16(); // section
                }
    
                var name = BinaryUtils.ReadNullTerminatedString(strSection.Data, nameOffset);
                names.Add(name);
            }
    
            return names;
        }
    
    private static ulong GetPltEntrySize(ElfSection? pltSection)
        {
            if (pltSection == null) return 0;
            return pltSection.Header.EntrySize != 0 ? pltSection.Header.EntrySize : 16UL;
        }
}
