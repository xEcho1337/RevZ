using System.Linq;

namespace Revbrrr.Core;

public abstract class DisassemblyEntry
{
    public ulong Address { get; init; }
    public string AddressFormatted => $"0x{Address:X8}";
}

public class InstructionEntry : DisassemblyEntry
{
    public required Instruction Instruction { get; init; }
    public bool HasMultipleOperands => Instruction.Operands.Count > 1;
    public bool IsAssignment => Instruction.Mnemonic.ToLower().StartsWith("mov");
    public string Mnemonic => Instruction.Mnemonic;
    public string OperandsFormatted => string.Join(", ", Instruction.Operands.Select(Utils.OperandFormatter.Format));
    public bool HasComment => Instruction.HasComment;
    public string Comment => Instruction.Comment ?? string.Empty;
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
