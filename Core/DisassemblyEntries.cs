using System;

namespace RevZ.Core;

public abstract class DisassemblyEntry
{
    public required ulong Address { get; init; }
    public string AddressFormatted => $"0x{Address:X8}";
}

public class InstructionEntry : DisassemblyEntry
{
    public required AsmInstruction Instruction { get; init; }
    public string BytesFormatted => BitConverter.ToString(Instruction.Bytes).Replace('-', ' ');
    public bool HasComment => !string.IsNullOrEmpty(Comment);
    public string Comment { get; init; } = string.Empty;
}

public class FunctionEntry : DisassemblyEntry
{
    public required string Name { get; set; }
}

public class LabelEntry : DisassemblyEntry
{
    public required string Name { get; set; }
}

public class CommentEntry : DisassemblyEntry
{
    public string? Value
    {
        get => "/// " + field;
        set => field = value ?? "";
    } = "";
}

public class PaddingEntry : DisassemblyEntry;

public class DataEntry : DisassemblyEntry
{
    public required string Text { get; init; }
}
