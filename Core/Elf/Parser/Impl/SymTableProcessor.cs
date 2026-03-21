using System.IO;
using Disassembler.Core.Elf.Symbol;
using Disassembler.Core.Elf.Section;
using Disassembler.Core.Utils;

namespace Disassembler.Core.Elf.Parser.Impl;

public class SymTableProcessor : IProcessor
{
    public void Process(ElfFile file, BinaryReader reader)
    {
        ReadSymbolTable(file, file.GetSection(".symtab"));
        ReadSymbolTable(file, file.GetSection(".dynsym"));
    }

    private static void ReadSymbolTable(ElfFile file, ElfSection? symTable)
    {
        if (symTable == null) return;

        var strTableHeader = file.SectionHeaders[(int) symTable.Header.Link];
        var strTable = file.Sections.Find(s => s.Header == strTableHeader);

        if (strTable == null) return;

        var data = symTable.Data;
        var entrySize = symTable.Header.EntrySize == 0 ? 24UL : symTable.Header.EntrySize;
        var count = symTable.Header.Size / entrySize;

        using var ms = new MemoryStream(data);
        using var br = new BinaryReader(ms);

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

            if (entry.Section == 0) continue;
            if (entry.Address == 0) continue;

            var name = BinaryUtils.ReadNullTerminatedString(
                strTable.Data,
                entry.NameOffset
            );

            var symbol = new ElfSymbol(name, entry);
            file.Symbols.Add(symbol);
        }
    }
}
