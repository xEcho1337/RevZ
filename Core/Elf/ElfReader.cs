using System;
using System.Collections.Generic;
using System.IO;
using Disassembler.Core.Elf.Operations;
using Disassembler.Core.Elf.Operations.Impl;
using Disassembler.Core.Section;
using Disassembler.Core.Utils;

namespace Disassembler.Core.Elf;

public static class ElfReader
{
    private static readonly Dictionary<int, IOperation> OperationsMap = new()
    {
        [0x31] = new XorOperation(),
        [0x89] = new MovOperation(),
        [0xC3] = new RetOperation()
    };

    static ElfReader()
    {
        for (var i = 0; i < 8; i++)
        {
            OperationsMap[0x50 + i] = new PushOperation(i);
            OperationsMap[0x58 + i] = new PopOperation(i);
        }
    }
    
    public static ElfFile Load(string path)
    {
        using var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read);
        using var reader = new BinaryReader(fileStream);

        var elf = new ElfFile();
        var magic = reader.ReadBytes(4);

        if (magic.Length < 4 || magic[0] != 0x7F || magic[1] != 'E' || magic[2] != 'L' || magic[3] != 'F')
            throw new Exception("Not an ELF file");

        var bits = reader.ReadByte(); // 1 = 32 bit, 2 = 64 bit
        var endianness = reader.ReadByte(); // 1 = LE

        elf.Is64Bit = bits == 2;
        elf.IsLittleEndian = endianness == 1;
        
        reader.BaseStream.Seek(16, SeekOrigin.Begin);

        elf.Type = (ElfType) reader.ReadUInt16(); // e_type
        elf.Architecture = (ElfArch) reader.ReadUInt16(); // e_machine
        
        elf.Version = reader.ReadUInt32(); // e_version
        elf.EntryPoint = reader.ReadUInt64(); // e_entry
        reader.ReadUInt64(); // e_phoff

        elf.SectionHeaderOffset = reader.ReadUInt64(); // e_shoff

        reader.ReadUInt32(); // e_flags
        reader.ReadUInt16(); // e_ehsize
        reader.ReadUInt16(); // e_phentsize
        reader.ReadUInt16(); // e_phnum

        elf.SectionHeaderEntrySize = reader.ReadUInt16(); // e_shentsize
        elf.SectionHeaderCount = reader.ReadUInt16(); // e_shnum
        elf.SectionNameTableIndex = reader.ReadUInt16(); // e_shstrndx

        ReadSections(elf, reader);
        ReadInstructions(elf, reader);
        
        elf.Functions.Add(new ElfFunction
        {
            Name = "main",
            Address = 0x0
        });
        
        return elf;
    }

    private static void ReadSections(ElfFile file, BinaryReader reader)
    {
        var entrySize = file.SectionHeaderEntrySize;
        var baseOffset = file.SectionHeaderOffset;
        
        // Read the headers
        for (var i = 0; i < file.SectionHeaderCount; i++)
        {
            var sectionOffset = baseOffset + (ulong)(i * entrySize);
            reader.BaseStream.Seek((long) sectionOffset, SeekOrigin.Begin);
            
            var sectionHeader = new ElfSectionHeader
            {
                NameIndex = reader.ReadUInt32() // sh_name
            };

            reader.ReadUInt32(); // sh_type (skip)
            reader.ReadUInt64(); // sh_flags (skip)
            
            sectionHeader.MemoryOffset = reader.ReadUInt64(); // sh_addr
            sectionHeader.Offset = reader.ReadUInt64(); // sh_offset
            sectionHeader.Size = reader.ReadUInt64(); // sh_size

            // skip remaining
            reader.BaseStream.Seek(24, SeekOrigin.Current);
            file.SectionHeaders.Add(sectionHeader);
        }

        var stringTableHeader = file.SectionHeaders[file.SectionNameTableIndex];
        var stringTableData = ReadSectionData(reader, stringTableHeader.Offset, stringTableHeader.Size);

        // Read the contents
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

    private static void ReadInstructions(ElfFile file, BinaryReader reader)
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

            if (!OperationsMap.TryGetValue(opcode, out var operation)) continue;
            
            var filePos = (ulong)reader.BaseStream.Position;

            var address = addressStart + filePos - sectionStart - 1;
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
