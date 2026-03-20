using System;

namespace Disassembler.Core;

public interface IOperand;

public class RegisterOperand(string register) : IOperand
{
    public string Register { get; set; } = register; // rax, rbp

    public static RegisterOperand FromVal(int val, bool extended, bool is64)
    {
        var index = val + (extended ? 8 : 0);

        string[] regs64 =
        [
            "rax", "rcx", "rdx", "rbx",
            "rsp", "rbp", "rsi", "rdi",
            "r8", "r9", "r10", "r11",
            "r12", "r13", "r14", "r15"
        ];

        string[] regs32 =
        [
            "eax", "ecx", "edx", "ebx",
            "esp", "ebp", "esi", "edi",
            "r8d", "r9d", "r10d", "r11d",
            "r12d", "r13d", "r14d", "r15d"
        ];

        return new RegisterOperand(is64 ? regs64[index] : regs32[index]);
    }
}

public class ImmediateOperand(long value) : IOperand
{
    public string ValueFormatted => Value < 0 ? $"-0x{-Value:X}" : $"0x{Value:X}";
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