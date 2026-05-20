using Revbrrr.Core.Utils;

namespace Revbrrr.Core;

public interface IOperand
{
    public string Formatted => OperandFormatter.Format(this);
}

public enum RegisterId
{
    // TODO
    EAX, EBX, ECX, EDX,
    FS, GS, CS, SS, DS, ES,
    
    RAX, RBX, RCX, RDX,
    RSP, RBP, RSI, RDI,
    R8, R9, R10, R11,
    R12, R13, R14, R15,
    RIP
}

public class RegisterOperand(RegisterId register, int size) : IOperand
{
    public RegisterId Register { get; } = register;
    public int Size { get; } = size;
    public string Formatted => OperandFormatter.Format(this);

    public static RegisterOperand FromVal(int val, bool extended, int size)
    {
        var index = val + (extended ? 8 : 0);

        RegisterId[] regs =
        [
            RegisterId.RAX, RegisterId.RCX, RegisterId.RDX, RegisterId.RBX,
            RegisterId.RSP, RegisterId.RBP, RegisterId.RSI, RegisterId.RDI,
            RegisterId.R8,  RegisterId.R9,  RegisterId.R10, RegisterId.R11,
            RegisterId.R12, RegisterId.R13, RegisterId.R14, RegisterId.R15
        ];

        return new RegisterOperand(regs[index], size);
    }
}

public class ImmediateOperand(long value, int size) : IOperand
{
    public long Value { get; } = value;
    public int Size { get; } = size;
    public string? ReferenceName { get; set; }
    public string Formatted => OperandFormatter.Format(this);
}

public class MemoryOperand(RegisterId? @base, RegisterId? index, RegisterId? segment, int scale, long displacement, int size) : IOperand
{
    public RegisterId? Base { get; } = @base;
    public RegisterId? Index { get; } = index;
    public RegisterId? Segment { get; } = segment;
    public int Scale { get; } = scale;
    public long Displacement { get; } = displacement;
    public int Size { get; } = size;
    public string? ReferenceName { get; set; }
    public string Formatted
    {
        get
        {
            var sizeLabel = Size switch {
                8 => "byte ptr",
                16 => "word ptr",
                32 => "dword ptr",
                64 => "qword ptr",
                _ => ""
            };
            return $"{sizeLabel} {OperandFormatter.Format(this)}";
        }
    }

    public string SizeAsCode
    {
        get
        {
            var sizeLabel = Size switch {
                8 => "char",
                16 => "short",
                32 => "int",
                64 => "long",
                _ => "undefined"
            };
            return $"{sizeLabel}";
        }
    }
}

public class LabelOperand(ulong address, int size, bool isMemory = false) : IOperand
{
    public ulong Address { get; set; } = address;
    public int Size { get; } = size;
    public bool IsMemory { get; } = isMemory;
    public string? ReferenceName { get; set; }
    public string Formatted => OperandFormatter.Format(this);
}