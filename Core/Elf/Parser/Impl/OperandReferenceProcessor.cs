using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Disassembler.Core;
using Disassembler.Core.Elf.Section;
using Disassembler.Core.Utils;

namespace Disassembler.Core.Elf.Parser.Impl;

public class OperandReferenceProcessor : IProcessor
{
    public void Process(ElfFile file, BinaryReader reader)
    {
        if (file.Instructions.Count == 0) return;

        var symbolMap = file.Symbols
            .Where(s => !string.IsNullOrWhiteSpace(s.Name))
            .GroupBy(s => s.Entry.Address)
            .ToDictionary(g => g.Key, g => g.First().Name);

        var relocationMap = BuildRelocationMap(file);
        var dataSections = file.Sections
            .Where(s => s.Header.Address != 0 && s.Header.Size != 0)
            .Where(s => (s.Header.Flags & 0x4) == 0) // non-exec
            .ToList();

        foreach (var instruction in file.Instructions)
        {
            var referencedAddresses = new HashSet<ulong>();

            foreach (var operand in instruction.Operands)
            {
                switch (operand)
                {
                    case ImmediateOperand imm:
                    {
                        if (imm.Value <= 0) break;

                        var address = (ulong)imm.Value;
                        if (TryResolveReference(address, symbolMap, relocationMap, dataSections, out var name))
                        {
                            imm.ReferenceName = name;
                            referencedAddresses.Add(address);
                        }

                        break;
                    }
                    case LabelOperand label:
                    {
                        if (TryResolveReference(label.Address, symbolMap, relocationMap, dataSections, out var name))
                        {
                            label.ReferenceName = name;
                            referencedAddresses.Add(label.Address);
                        }

                        break;
                    }
                    case MemoryOperand mem:
                    {
                        if (mem.Base != null || mem.Index != null) break;
                        if (mem.Displacement <= 0) break;

                        var address = (ulong)mem.Displacement;
                        if (TryResolveReference(address, symbolMap, relocationMap, dataSections, out var name))
                        {
                            mem.ReferenceName = name;
                            referencedAddresses.Add(address);
                        }

                        break;
                    }
                }
            }

            if (referencedAddresses.Count == 0) continue;

            var refComment = string.Join(", ", referencedAddresses.OrderBy(a => a).Select(a => $"0x{a:X}"));
            AppendComment(instruction, refComment);
        }
    }

    private static bool TryResolveReference(
        ulong address,
        Dictionary<ulong, string> symbolMap,
        Dictionary<ulong, string> relocationMap,
        List<ElfSection> dataSections,
        out string name
    )
    {
        if (symbolMap.TryGetValue(address, out name)) return true;
        if (relocationMap.TryGetValue(address, out name)) return true;
        if (TryResolveDataReference(address, dataSections, out name)) return true;

        name = string.Empty;
        return false;
    }

    private static bool TryResolveDataReference(ulong address, List<ElfSection> sections, out string name)
    {
        foreach (var section in sections)
        {
            var start = section.Header.Address;
            var end = start + section.Header.Size;
            if (address < start || address >= end) continue;

            var offset = address - start;
            if (offset >= (ulong)section.Data.Length) break;

            if (TryReadString(section.Data, (int)offset, out var text))
            {
                name = $"str_0x{address:X}:\"{text}\"";
                return true;
            }

            name = $"data_0x{address:X}";
            return true;
        }

        name = string.Empty;
        return false;
    }

    private static bool TryReadString(byte[] data, int offset, out string text)
    {
        const int maxLen = 80;
        if (offset < 0 || offset >= data.Length) { text = string.Empty; return false; }

        var len = 0;
        var printable = 0;
        var sb = new System.Text.StringBuilder();

        for (var i = offset; i < data.Length && len < maxLen; i++)
        {
            var b = data[i];
            if (b == 0) break;

            len++;

            if (b is >= 0x20 and <= 0x7E)
            {
                printable++;
                var ch = (char)b;
                if (ch == '\\' || ch == '"') sb.Append('\\');
                sb.Append(ch);
            }
            else if (b == 0x09)
            {
                printable++;
                sb.Append("\\t");
            }
            else
            {
                sb.Append($"\\x{b:X2}");
            }
        }

        if (len < 4) { text = string.Empty; return false; }
        if (printable < (len * 9 / 10)) { text = string.Empty; return false; }

        text = sb.ToString();
        return true;
    }

    private static Dictionary<ulong, string> BuildRelocationMap(ElfFile file)
    {
        const uint shtRela = 4;
        const uint shtRel = 9;

        var map = new Dictionary<ulong, string>();

        var pltSection = file.GetSection(".plt") ?? file.GetSection(".plt.sec");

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
            if (entrySize == 0)
                entrySize = file.Is64Bit
                    ? (isRela ? 24UL : 16UL)
                    : (isRela ? 12UL : 8UL);

            var count = section.Header.Size / entrySize;
            using var ms = new MemoryStream(section.Data);
            using var br = new BinaryReader(ms);

            var isPltReloc = section.Name.Contains(".plt", StringComparison.OrdinalIgnoreCase);
            var pltEntrySize = GetPltEntrySize(file, pltSection);
            var pltBase = pltSection?.Header.Address ?? 0;
            var pltBias = pltBase != 0 && pltEntrySize != 0 ? 1UL : 0UL;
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
                    if (!map.ContainsKey(offset))
                        map[offset] = name;

                    if (isPltReloc && pltBase != 0 && pltEntrySize != 0)
                    {
                        var pltAddress = pltBase + pltEntrySize * (pltIndex + pltBias);
                        if (!map.ContainsKey(pltAddress))
                            map[pltAddress] = name;
                    }
                }

                if (isPltReloc) pltIndex++;
            }
        }

        return map;
    }

    private static ulong GetPltEntrySize(ElfFile file, ElfSection? pltSection)
    {
        if (pltSection == null) return 0;
        if (pltSection.Header.EntrySize != 0) return pltSection.Header.EntrySize;
        return file.Is64Bit ? 16UL : 16UL;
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
            uint nameOffset;

            if (is64Bit)
            {
                nameOffset = br.ReadUInt32();
                br.ReadByte(); // info
                br.ReadByte(); // other
                br.ReadUInt16(); // section
                br.ReadUInt64(); // address
                br.ReadUInt64(); // size
            }
            else
            {
                nameOffset = br.ReadUInt32();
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

    private static void AppendComment(Instruction instruction, string comment)
    {
        if (string.IsNullOrWhiteSpace(comment)) return;

        if (string.IsNullOrWhiteSpace(instruction.Comment))
        {
            instruction.Comment = comment;
            return;
        }

        if (instruction.Comment!.Contains(comment, StringComparison.Ordinal))
            return;

        instruction.Comment = $"{instruction.Comment} | {comment}";
    }
}
