namespace Revbro.Core.Elf;

public record ElfExternalFunction(string Name, ulong Address, string? Signature);
