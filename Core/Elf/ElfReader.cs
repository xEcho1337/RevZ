using System;
using System.IO;
using System.Linq;
using Disassembler.Core.Elf.Parser;

namespace Disassembler.Core.Elf;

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

        var parser = new ElfParser(elf, reader);
        parser.TraversePipeline();
        
        var symbolMap = elf.Symbols
            .Where(s => !string.IsNullOrEmpty(s.Name))
            .GroupBy(s => s.Entry.Address)
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var inst in elf.Instructions)
        {
            if (symbolMap.TryGetValue(inst.Address, out var symbol))
            {
                elf.Functions.Add(new ElfFunction(symbol.Name, symbol.Entry.Address));
            }
        }
        
        return elf;
    }
}
