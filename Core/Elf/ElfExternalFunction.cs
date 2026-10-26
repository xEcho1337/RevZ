namespace RevZ.Core.Elf;

public record ElfExternalFunction(string Name, ulong Address, string? Signature);
