using System.IO;
using Disassembler.Core.Elf.Section;
using Disassembler.Core.Utils;

namespace Disassembler.Core.Elf.Parser.Impl;

public class SectionProcessor : IProcessor
{
    public void Process(ElfFile file, BinaryReader reader)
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

            sectionHeader.Type = reader.ReadUInt32(); // sh_type
            
            // sh_flags (skip)
            sectionHeader.Flags = file.Is64Bit ? reader.ReadUInt64() : reader.ReadUInt32();
            sectionHeader.Address = file.Is64Bit ? reader.ReadUInt64() : reader.ReadUInt32(); // sh_addr
            sectionHeader.Offset = file.Is64Bit ? reader.ReadUInt64() : reader.ReadUInt32(); // sh_offset
            sectionHeader.Size = file.Is64Bit ? reader.ReadUInt64() : reader.ReadUInt32(); // sh_size
            sectionHeader.Link = reader.ReadUInt32(); // sh_link
            sectionHeader.Info = reader.ReadUInt32(); // sh_info
            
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

            file.Sections.Add(new ElfSection(header, name, data));
        }
    }
    
    private static byte[] ReadSectionData(BinaryReader reader, ulong offset, ulong size)
    {
        reader.BaseStream.Seek((long)offset, SeekOrigin.Begin);
        return reader.ReadBytes((int)size);
    }
}
