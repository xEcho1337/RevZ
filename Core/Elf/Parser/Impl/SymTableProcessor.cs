using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RevZ.Core.Utils;

namespace RevZ.Core.Elf.Parser.Impl;

public class SymTableProcessor : IProcessor
{
    public void Process(ElfFile file, BinaryReader reader)
    {
        file.Symbols.AddRange(ReadSymbolTable(file, file.GetSection(".symtab")));
    }

    public static IEnumerable<ElfSymbol> ReadSymbolTable(ElfSection symTable, ElfSection strTable, bool isDynsyms = false)
    {
        List<ElfSymbol> list = [];

        var entrySize = symTable.Header.EntrySize == 0 ? 24UL : symTable.Header.EntrySize;
        var count = symTable.Header.Size / entrySize;

        using var ms = new MemoryStream(symTable.Data);
        using var br = new BinaryReader(ms);

        Console.WriteLine($"[Parser] Processing {count} entries in .symtab");
        for (var i = 0; i < (int)count; i++)
        {
            var entry = new ElfSymbolEntry
            {
                NameOffset = br.ReadUInt32(),
                Info = br.ReadByte(),
                Other = br.ReadByte(),
                Section = br.ReadUInt16(),
                Address = br.ReadUInt64(),
                Size = br.ReadUInt64()
            };

            Console.WriteLine($"[Parser] Entry #{i}, Address: {entry.Address}, Section: {entry.Section}, Info: {entry.Info}");

            if (!isDynsyms)
            {
                Console.WriteLine("[Parser] Is not dynsym, checking...");
                if (entry.Section == 0) continue;
                if (entry.Address == 0) continue;
            }

            var name = BinaryUtils.ReadNullTerminatedString(
                strTable.Data,
                entry.NameOffset
            );

            var symbol = new ElfSymbol(name, entry);
            list.Add(symbol);

            Console.WriteLine($"[Parser] Added symbol entry: {name}, Type: {symbol.Type}");
        }

        return list;
    }

    private static List<ElfSymbol> ReadSymbolTable(ElfFile file, ElfSection? symTable)
    {
        if (symTable == null) return [];

        var strTableHeader = file.SectionHeaders[(int)symTable.Header.Link];
        var strTable = file.Sections.Find(s => s.Header == strTableHeader);

        if (strTable == null) return [];

        return ReadSymbolTable(symTable, strTable).ToList();
    }
}
