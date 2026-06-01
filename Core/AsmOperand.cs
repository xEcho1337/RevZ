using System;
using Revbro.Core.Utils;

namespace Revbro.Core;

public interface IAsmOperand
{
    public string Formatted => OperandFormatter.Format(this);
}

public record RegisterOperand(string Name, byte Size) : IAsmOperand
{
    public string Formatted => OperandFormatter.Format(this);
}

public record ImmediateOperand(long Value, byte Size, string? ReferenceName = null) : IAsmOperand
{
    public string? ReferenceName { get; set; } = ReferenceName;

    public string Formatted => OperandFormatter.Format(this);
}

public record MemoryOperand(RegisterOperand? Base, RegisterOperand? Index, RegisterOperand? Segment, byte Scale, long Displacement, byte Size, string? ReferenceName = null) : IAsmOperand
{
    public string? ReferenceName { get; set; } = ReferenceName;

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

    public string SizeAsCode
    {
        get
        {
            var sizeLabel = Size switch
            {
                1 => "char",
                2 => "short",
                4 => "int",
                8 => "long",

                _ => throw new Exception("Size must be 1, 2, 4 or 8"),
            };
            return $"{sizeLabel}";
        }
    }
}

public record LabelOperand(ulong Address, byte Size, bool IsMemory, string? ReferenceName = null) : IAsmOperand
{
    public string? ReferenceName { get; set; } = ReferenceName;

    public string Formatted => OperandFormatter.Format(this);
}
