using Disassembler.Core;

namespace Disassembler.ViewModels;

public class ReversingViewModel(ElfFile file) : ViewModelBase
{
    public ElfFile File { get; } = file;
    public string Architecture => File.Is64Bit ? "ELF64" : "ELF32";
    public string Endianness => File.IsLittleEndian ? "Little Endian" : "Big Endian";
    public int SectionCount => File.Sections.Count;
}
