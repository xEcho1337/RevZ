using System;
using System.Collections.Generic;
using System.IO;
using Disassembler.Core.Elf.Operations;
using Disassembler.Core.Elf.Operations.Impl;
using Disassembler.Core.Elf.Section;
using Disassembler.Core.Elf.Symbol;
using Disassembler.Core.Section;
using Disassembler.Core.Utils;

namespace Disassembler.Core.Elf.Parser;

public class ElfParser(ElfFile file, BinaryReader reader)
{
    private static readonly Dictionary<int, IOperation> OperationsMap = new()
    {
        [0x31] = new XorOperation(),
        [0x89] = new MovOperation(),
        [0xC3] = new RetOperation(),
        [0x83] = new Group1Operation()
    };

    static ElfParser()
    {
        for (var i = 0; i < 8; i++)
        {
            OperationsMap[0x50 + i] = new PushOperation(i);
            OperationsMap[0x58 + i] = new PopOperation(i);
        }
    }
    
    public void ReadSections()
    {
        var entrySize = file.SectionHeaderEntrySize;
        var baseOffset = file.SectionHeaderOffset;
        
        // Read the section headers
        for (var i = 0; i < file.SectionHeaderCount; i++)
        {
            var sectionOffset = baseOffset + (ulong)(i * entrySize);
            reader.BaseStream.Seek((long) sectionOffset, SeekOrigin.Begin);
            
            var sectionHeader = new ElfSectionHeader
            {
                NameIndex = reader.ReadUInt32() // sh_name
            };

            reader.ReadUInt32(); // sh_type (skip)
            
            // sh_flags (skip)
            if (file.Is64Bit) reader.ReadUInt64();
            else reader.ReadUInt32();
            
            sectionHeader.MemoryOffset = file.Is64Bit ? reader.ReadUInt64() : reader.ReadUInt32(); // sh_addr
            sectionHeader.Offset = file.Is64Bit ? reader.ReadUInt64() : reader.ReadUInt32(); // sh_offset
            sectionHeader.Size = file.Is64Bit ? reader.ReadUInt64() : reader.ReadUInt32(); // sh_size
            sectionHeader.Link = reader.ReadUInt32(); // sh_link
            reader.ReadUInt32(); // sh_info (skip)
            
            reader.BaseStream.Seek(file.Is64Bit ? 8 : 4, SeekOrigin.Current); // skip sh_addralign
            
            sectionHeader.EntrySize = file.Is64Bit ? reader.ReadUInt64() : reader.ReadUInt32();
            
            file.SectionHeaders.Add(sectionHeader);
        }

        var stringTableHeader = file.SectionHeaders[file.SectionNameTableIndex];
        var stringTableData = ReadSectionData(reader, stringTableHeader.Offset, stringTableHeader.Size);

        // Read the contents of the headers
        foreach (var header in file.SectionHeaders)
        {
            var name = BinaryUtils.ReadNullTerminatedString(stringTableData, header.NameIndex);
            var data = ReadSectionData(reader, header.Offset, header.Size);

            file.Sections.Add(new ElfSection
            {
                Header = header,
                Name = name,
                Data = data
            });
        }
    }

    public void ReadSymTable()
    {
        var symTable = file.GetSection(".symtab");

        if (symTable == null)
            throw new Exception("No .symtab section found");

        var strTableHeader = file.SectionHeaders[(int) symTable.Header.Link];
        var strTable = file.Sections.Find(s => s.Header == strTableHeader);
        
        if (strTable == null)
            throw new Exception("String table not found");

        Console.WriteLine("str table: " + strTable.Name);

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

    public void ReadInstructions()
    {
        var section = file.GetSection(".text");
        
        if (section == null) 
            throw new Exception("No .text section found");
        
        var sectionStart = section.Header.Offset;
        var addressStart = section.Header.MemoryOffset;
        
        var instructions = file.Instructions;
        var end = sectionStart + section.Header.Size;

        reader.BaseStream.Seek((long) sectionStart, SeekOrigin.Begin);
        
        while (reader.BaseStream.Position < (long) end)
        {
            var opcode = reader.ReadByte();
            var extended = 0;

            if ((opcode & 0xF0) == 0x40) // 64 bit extension [0x40-0x4F]
            {
                extended = opcode;
                opcode = reader.ReadByte();
            }
            
            var filePos = (ulong) reader.BaseStream.Position;
            var address = addressStart + filePos - sectionStart - 1;
            
            // if no op is found then get the unknown op
            var operation = OperationsMap.GetValueOrDefault(opcode, new UnkOperation()); 
            
            var instr = operation.Read(extended, reader);
            instr.Address = address;
            
            instructions.Add(instr);
        }
    }
    
    private static byte[] ReadSectionData(BinaryReader reader, ulong offset, ulong size)
    {
        reader.BaseStream.Seek((long)offset, SeekOrigin.Begin);
        return reader.ReadBytes((int)size);
    }
}