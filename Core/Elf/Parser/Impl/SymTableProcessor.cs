using System.IO;
using Disassembler.Core.Elf.Symbol;
using Disassembler.Core.Utils;

namespace Disassembler.Core.Elf.Parser.Impl;

public class SymTableProcessor : IReader
{
    public void Process(ElfFile file, BinaryReader reader)
    {
        
        var symTable = file.GetSection(".symtab");

        if (symTable == null) return;
        
        var strTableHeader = file.SectionHeaders[(int) symTable.Header.Link];
        var strTable = file.Sections.Find(s => s.Header == strTableHeader);

        if (strTable == null) return;

        var data = symTable.Data;
        var count = symTable.Header.Size / symTable.Header.EntrySize;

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

            if ((entry.Info & 0x0F) != 1) continue; // object
            if (entry.Section == 0) continue;
            if (entry.Address == 0) continue;

            var name = BinaryUtils.ReadNullTerminatedString(
                strTable.Data,
                entry.NameOffset
            );

            file.Symbols.Add(new ElfSymbol
            {
                Name = name,
                Entry = entry
            });
        }
    }
}