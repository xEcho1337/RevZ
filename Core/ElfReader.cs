using System;
using System.Collections.Generic;
using System.IO;
using Disassembler.Core.Section;
using Disassembler.Core.Utils;

namespace Disassembler.Core;

public static class ElfReader
{
    public static ElfFile Load(string path)
    {
        using var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read);
        using var reader = new BinaryReader(fileStream);

        var elf = new ElfFile();
        var magic = reader.ReadBytes(4);

        if (magic.Length < 4 || magic[0] != 0x7F || magic[1] != 'E' || magic[2] != 'L' || magic[3] != 'F')
            throw new Exception("Not an ELF file");

        var arch = reader.ReadByte(); // 1 = 32 bit, 2 = 64 bit
        var endianness = reader.ReadByte(); // 1 = LE

        elf.Is64Bit = arch == 2;
        elf.IsLittleEndian = endianness == 1;
        
        reader.BaseStream.Seek(16, SeekOrigin.Begin);

        reader.ReadUInt16(); // e_type
        reader.ReadUInt16(); // e_machine
        reader.ReadUInt32(); // e_version
        reader.ReadUInt64(); // e_entry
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
    
    private static byte[] ReadSectionData(BinaryReader reader, ulong offset, ulong size)
    {
        reader.BaseStream.Seek((long)offset, SeekOrigin.Begin);
        return reader.ReadBytes((int)size);
    }
}
