namespace Revbro.Core;

public record AsmInstruction(ulong Address, string Mnemonic, IAsmOperand[] Operands)
{
    public string Mnemonic { get; init; } = Mnemonic.ToLower();
    public string? Comment { get; set; }
}
