using System;
using System.IO;
using RevZ.Core.Decompilation;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.Elf.Parser.Impl;

namespace RevZ.Core.Elf.Parser;

public class InvalidElfFile : Exception;

public class ElfParser
{
    private readonly ElfFile _file;
    private readonly BinaryReader _binaryReader;

    public ElfParser(string path)
    {
        // Keep a snapshot so saving a patch can also replace the source file.
        var fileStream = new MemoryStream(File.ReadAllBytes(path), writable: false);
        _binaryReader = new BinaryReader(fileStream);

        _file = new ElfFile();
        var magic = _binaryReader.ReadBytes(4);

        if (!magic.SequenceEqual(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' }))
            throw new InvalidElfFile();

        var bits = _binaryReader.ReadByte(); // 1 = 32 bit, 2 = 64 bit
        var endianness = _binaryReader.ReadByte(); // 1 = LE

        _file.Path = path;
        _file.Is64Bit = bits == 2;
        _file.IsLittleEndian = endianness == 1;

        _binaryReader.BaseStream.Seek(16, SeekOrigin.Begin);

        _file.Type = (ElfType)_binaryReader.ReadUInt16(); // e_type
        _file.Architecture = (ElfArch)_binaryReader.ReadUInt16(); // e_machine

        _file.Version = _binaryReader.ReadUInt32(); // e_version
        _file.EntryPoint = _file.Is64Bit ? _binaryReader.ReadUInt64() : _binaryReader.ReadUInt32(); // e_entry
        _binaryReader.BaseStream.Seek(_file.Is64Bit ? 8 : 4, SeekOrigin.Current); // e_phoff

        _file.SectionHeaderOffset = _file.Is64Bit ? _binaryReader.ReadUInt64() : _binaryReader.ReadUInt32(); // e_shoff

        _binaryReader.ReadUInt32(); // e_flags
        _binaryReader.ReadUInt16(); // e_ehsize
        _binaryReader.ReadUInt16(); // e_phentsize
        _binaryReader.ReadUInt16(); // e_phnum

        _file.SectionHeaderEntrySize = _binaryReader.ReadUInt16(); // e_shentsize
        _file.SectionHeaderCount = _binaryReader.ReadUInt16(); // e_shnum
        _file.SectionNameTableIndex = _binaryReader.ReadUInt16(); // e_shstrndx
    }

    public void TraversePipeline()
    {
        new SectionProcessor().Process(_file, _binaryReader);
        new SymTableProcessor().Process(_file, _binaryReader);
        new RelocationProcessor().Process(_file, _binaryReader);
    }

    public Decompiler CreateDecompiler(X86CpuProfile x86CpuProfile = X86CpuProfile.RyzenZen4)
    {
        return new Decompiler(_file, x86CpuProfile);
    }
}
