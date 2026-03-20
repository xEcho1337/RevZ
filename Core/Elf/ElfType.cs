namespace Disassembler.Core.Elf;

public enum ElfType : ushort
{
    None = 0,
    Rel  = 1, // Relocatable file
    Exec = 2, // Executable file
    Dyn  = 3, // Shared object (o PIE executable)
    Core = 4  // Core dump
}

public enum ElfArch : ushort
{
    None  = 0,
    x86   = 3,      // EM_386 (Intel 80386)
    Arm   = 40,     // EM_ARM (ARM 32-bit)
    x64   = 62,     // EM_X86_64 (AMD x86-64)
    Arm64 = 183     // EM_AARCH64 (ARM 64-bit)
}