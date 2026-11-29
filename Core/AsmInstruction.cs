namespace RevZ.Core;

public record AsmInstruction(ulong Address, string Mnemonic, IAsmOperand[] Operands)
{
    public byte[] Bytes { get; init; } = [];
    public string Mnemonic { get; init; } = Mnemonic.ToLower();
    public string? Comment { get; set; }
}
