namespace Revbro.Core.Elf;

public record ElfFunction(string Name, ulong Address, int SectionIndex, ulong Size);
