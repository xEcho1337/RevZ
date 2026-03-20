using System.Collections.Generic;
using Disassembler.Core;
using Disassembler.Core.Elf;

namespace Disassembler.ViewModels;

public class ReversingViewModel(ElfFile file) : ViewModelBase
{
    public ElfFile File { get; } = file;
    public List<ElfFunction> Functions { get; } = file.Functions;
    public ElfFunction SelectedFunction { get; } = file.Functions[0];
    public List<InstructionX64> Instructions { get; } = file.Instructions;
    
    public string DecompiledCode { get; } = 
        """
        int main() {
            int a = 1;
            int b = a + 1;

            printf("Result: %d\n", b);

            return 0;
        }
        """;
    
    public string Architecture => File.Is64Bit ? "ELF64" : "ELF32";
    public string Endianness => File.IsLittleEndian ? "Little Endian" : "Big Endian";
    public int SectionCount => File.Sections.Count;
}
