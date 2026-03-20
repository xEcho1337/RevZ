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
    /*[
        new(0x10A0, "push", [new RegisterOperand("rbp")]),
        new(0x10A1, "mov",  [new RegisterOperand("rbp"), new RegisterOperand("rsp")]),
        new(0x10A4, "sub",  [new RegisterOperand("rsp"), new ImmediateOperand(0x10)]),
        new(0x10A8, "mov",  [new RegisterOperand("DWORD PTR [rbp-0x4]"), new ImmediateOperand(1)]),
        new(0x10AF, "mov",  [new RegisterOperand("eax"), new RegisterOperand("DWORD PTR [rbp-0x4]")]),
        new(0x10B2, "add",  [new RegisterOperand("eax"), new ImmediateOperand(1)]),
        new(0x10B5, "mov",  [new RegisterOperand("DWORD PTR [rbp-0x8]"), new RegisterOperand("eax")]),
        new(0x10B8, "mov",  [new RegisterOperand("eax"), new RegisterOperand("DWORD PTR [rbp-0x8]")]),
        new(0x10BB, "mov",  [new RegisterOperand("esi"), new RegisterOperand("eax")]),
        new(0x10BD, "lea",  [new RegisterOperand("rdi"), new RegisterOperand("[rip+0xf3c]")]),
        new(0x10C4, "mov",  [new RegisterOperand("eax"), new ImmediateOperand(0x0)]),
        new(0x10C9, "call", [new ImmediateOperand(1020)]),
        new(0x10CE, "mov",  [new RegisterOperand("eax"), new ImmediateOperand(0x0)]),
        new(0x10D3, "leave", []),
        new(0x10D4, "ret",   [])
    ];*/
    public string Disassembled { get; } = 
        """
        00000000000010A0 <main>:
        10A0:   55                      push    rbp
        10A1:   48 89 E5                mov     rbp, rsp
        10A4:   48 83 EC 10             sub     rsp, 0x10
        10A8:   C7 45 FC 01 00 00 00    mov     DWORD PTR [rbp-0x4], 1
        10AF:   8B 45 FC                mov     eax, DWORD PTR [rbp-0x4]
        10B2:   83 C0 01                add     eax, 1
        10B5:   89 45 F8                mov     DWORD PTR [rbp-0x8], eax
        10B8:   8B 45 F8                mov     eax, DWORD PTR [rbp-0x8]
        10BB:   89 C6                   mov     esi, eax
        10BD:   48 8D 3D 3C 0F 00 00    lea     rdi, [rip+0xf3c] ; "Result: %d\n"
        10C4:   B8 00 00 00 00          mov     eax, 0x0
        10C9:   E8 52 FF FF FF          call    1020 <printf@plt>
        10CE:   B8 00 00 00 00          mov     eax, 0x0
        10D3:   C9                      leave
        10D4:   C3                      ret
        """;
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
