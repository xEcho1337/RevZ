using System.Collections.Generic;
using Disassembler.Core;
using Disassembler.Core.Elf;

namespace Disassembler.ViewModels;

public class ReversingViewModel(ElfFile file) : ViewModelBase
{
    public ElfFile File { get; } = file;
    public List<ElfFunction> Functions { get; } = file.Functions;
    public ElfFunction SelectedFunction { get; } = file.Functions[0];
    public List<Instruction> Instructions { get; } = file.Instructions;
    
    public string DecompiledCode => "TODO();";

    public string Architecture => File.Is64Bit ? "ELF64" : "ELF32";
    public string Endianness => File.IsLittleEndian ? "Little Endian" : "Big Endian";
    public int SectionCount => File.Sections.Count;
}
