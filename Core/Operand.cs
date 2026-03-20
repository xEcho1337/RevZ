using System;

namespace Disassembler.Core;

public interface IOperand;

public class RegisterOperand(string register) : IOperand
{
    public string Register { get; set; } = register; // rax, rbp

    public static RegisterOperand FromVal(int val)
    {
        string[] regs = [
            "rax", "rcx", "rdx", "rbx",
            "rsp", "rbp", "rsi", "rdi"
        ];

        if (val is < 0 or > 7)
            throw new Exception("Invalid register");

        return new RegisterOperand(regs[val]);
    }
    
    public static RegisterOperand FromVal(int val, bool extended)
    {
        string[] regs = [
            "rax", "rcx", "rdx", "rbx",
            "rsp", "rbp", "rsi", "rdi",
            "r8", "r9", "r10", "r11",
            "r12", "r13", "r14", "r15"
        ];

        return new RegisterOperand(regs[val + (extended ? 8 : 0)]);
    }
}

public class ImmediateOperand(long value) : IOperand
{
    public string ValueFormatted => $"0x{Value:X8}";
    public long Value { get; set; } = value;
}

public class MemoryOperand(string baseValue, int offset) : IOperand
{
    public string Formatted = $"{baseValue}+{offset}";
    public string Base { get; set; } = baseValue;   // rbp
    public int Offset { get; set; } = offset; // -0x4
}

public class LabelOperand(ulong address) : IOperand
{
    public ulong Address { get; set; } = address;
}