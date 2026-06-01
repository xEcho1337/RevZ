using System.Linq;

namespace Revbro.Core;

public abstract class DisassemblyEntry
{
    public required ulong Address { get; init; }
    public string AddressFormatted => $"0x{Address:X8}";
}

public class InstructionEntry : DisassemblyEntry
{
    public required AsmInstruction Instruction { get; init; }
    public string Mnemonic => Instruction.Mnemonic;
    public string OperandsFormatted => string.Join(", ", Instruction.Operands.Select(Utils.OperandFormatter.Format));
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
    private string _value = "";
    public string Value
    {
        get => "/// " + _value;
        set => _value = value ?? "";
    }
}

public class PaddingEntry : DisassemblyEntry;


public class DataEntry : DisassemblyEntry
{
    public required string Text { get; init; }
    public bool IsString { get; init; }
}
