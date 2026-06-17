using System;
using System.Collections.Immutable;
using System.IO;
using Revbro.Core.Decompilation;
using Revbro.Core.Elf.Parser.Impl;

namespace Revbro.Core.Elf.Parser;

public class ElfParser
{
    public class InvalidElfFile : Exception
    { }

    public bool HasRunPipeline { get; private set; }

    private readonly ElfFile file;
    private readonly BinaryReader binaryReader;

    public ElfParser(string path)
    {
        var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read);
        binaryReader = new BinaryReader(fileStream);

        file = new ElfFile();
        var magic = binaryReader.ReadBytes(4);

        if (!magic.SequenceEqual(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' }))
            throw new InvalidElfFile();

        var bits = binaryReader.ReadByte(); // 1 = 32 bit, 2 = 64 bit
        var endianness = binaryReader.ReadByte(); // 1 = LE

        file.Path = path;
        file.Is64Bit = bits == 2;
        file.IsLittleEndian = endianness == 1;

        binaryReader.BaseStream.Seek(16, SeekOrigin.Begin);

        file.Type = (ElfType)binaryReader.ReadUInt16(); // e_type
        file.Architecture = (ElfArch)binaryReader.ReadUInt16(); // e_machine

        file.Version = binaryReader.ReadUInt32(); // e_version
        file.EntryPoint = binaryReader.ReadUInt64(); // e_entry
        binaryReader.ReadUInt64(); // e_phoff

        file.SectionHeaderOffset = binaryReader.ReadUInt64(); // e_shoff

        binaryReader.ReadUInt32(); // e_flags
        binaryReader.ReadUInt16(); // e_ehsize
        binaryReader.ReadUInt16(); // e_phentsize
        binaryReader.ReadUInt16(); // e_phnum

        file.SectionHeaderEntrySize = binaryReader.ReadUInt16(); // e_shentsize
        file.SectionHeaderCount = binaryReader.ReadUInt16(); // e_shnum
        file.SectionNameTableIndex = binaryReader.ReadUInt16(); // e_shstrndx
    }

    private readonly ImmutableArray<IProcessor> _pipeline = [
        new SectionProcessor(),
        new SymTableProcessor(),
        //new RelocationProcessor(),
        //new FunctionsProcessor(),
        //new OperandReferenceProcessor(),
    ];

    public void TraversePipeline()
    {
        foreach (var reader in _pipeline)
            reader.Process(file, binaryReader);
        HasRunPipeline = true;
    }

    public Decompiler GetDecompiler()
    {
        return new(file);
    }
}
