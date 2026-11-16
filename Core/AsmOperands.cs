using System;
using RevZ.Core.Utils;

namespace RevZ.Core;

public interface IAsmOperand;

public record RegisterOperand(string Name, byte Size) : IAsmOperand
{
    public string Formatted => OperandFormatter.Format(this);
}

public record ImmediateOperand(long Value, byte Size, string? ReferenceName = null) : IAsmOperand
{
    public string? ReferenceName { get; set; } = ReferenceName;

    public string Formatted => OperandFormatter.Format(this);
}

public record MemoryOperand(RegisterOperand? Base, RegisterOperand? Index, RegisterOperand? Segment, byte Scale, 
    long Displacement, byte Size, string? ReferenceName = null) : IAsmOperand
{
    public string Formatted
    {
        get
        {
            var sizeLabel = Size switch
            {
                1 => "byte ptr",
                2 => "word ptr",
                4 => "dword ptr",
                8 => "qword ptr",

                _ => throw new Exception("Size must be 1, 2, 4 or 8"),
            };
            return $"{sizeLabel} {OperandFormatter.Format(this)}";
        }
    }
}

public record LabelOperand(ulong Address, bool IsMemory, string? ReferenceName = null, byte Size = 0) : IAsmOperand
{
    public string? ReferenceName { get; set; } = ReferenceName;

    public string Formatted => OperandFormatter.Format(this);
}
