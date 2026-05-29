using System;
using Gee.External.Capstone.X86;

using CapstoneX86Register = Gee.External.Capstone.X86.X86Register;

namespace Revbro.Core.Decompilation.x86;

sealed class Rex
{
    public static bool W(byte rex) => (rex & (1 << 3)) != 0;
}

sealed class ModRm
{
    public static byte GetReg(byte mod_rm) => (byte)((mod_rm >> 3) & 0b111);
}

public static class Registers
{
    public enum X86Register
    {
        RIP,

        RAX,
        RBX,
        RCX,
        RDX,
        RSI,
        RDI,
        RSP,
        RBP,
        R8,
        R9,
        R10,
        R11,
        R12,
        R13,
        R14,
        R15,

        CS,
        DS,
        SS,
        ES,
        FS,
        GS,
    }

    public static readonly X86Register[] CallingConvention = [
        X86Register.RDI, X86Register.RSI, X86Register.RDX,
        X86Register.RCX, X86Register.R8, X86Register.R9
    ];

    public static readonly X86Register[] SyscallCallingConvention = [
        X86Register.RDI, X86Register.RSI, X86Register.RDX,
        X86Register.R10, X86Register.R8, X86Register.R9
    ];
    public static X86Register GetRegister(CapstoneX86Register reg)
    {
        return reg.Id switch
        {
            X86RegisterId.X86_REG_RIP => X86Register.RIP,

            X86RegisterId.X86_REG_RAX => X86Register.RAX,
            X86RegisterId.X86_REG_RBX => X86Register.RBX,
            X86RegisterId.X86_REG_RCX => X86Register.RCX,
            X86RegisterId.X86_REG_RDX => X86Register.RDX,
            X86RegisterId.X86_REG_RSI => X86Register.RSI,
            X86RegisterId.X86_REG_RDI => X86Register.RDI,
            X86RegisterId.X86_REG_RSP => X86Register.RSP,
            X86RegisterId.X86_REG_RBP => X86Register.RBP,
            X86RegisterId.X86_REG_R8 => X86Register.R8,
            X86RegisterId.X86_REG_R9 => X86Register.R9,
            X86RegisterId.X86_REG_R10 => X86Register.R10,
            X86RegisterId.X86_REG_R11 => X86Register.R11,
            X86RegisterId.X86_REG_R12 => X86Register.R12,
            X86RegisterId.X86_REG_R13 => X86Register.R13,
            X86RegisterId.X86_REG_R14 => X86Register.R13,
            X86RegisterId.X86_REG_R15 => X86Register.R15,

            X86RegisterId.X86_REG_CS => X86Register.CS,
            X86RegisterId.X86_REG_DS => X86Register.DS,
            X86RegisterId.X86_REG_SS => X86Register.SS,
            X86RegisterId.X86_REG_ES => X86Register.ES,
            X86RegisterId.X86_REG_FS => X86Register.FS,
            X86RegisterId.X86_REG_GS => X86Register.GS,

            // 32-bit to 64-bit

            X86RegisterId.X86_REG_EIP => X86Register.RIP,

            X86RegisterId.X86_REG_EAX => X86Register.RAX,
            X86RegisterId.X86_REG_EBX => X86Register.RBX,
            X86RegisterId.X86_REG_ECX => X86Register.RCX,
            X86RegisterId.X86_REG_EDX => X86Register.RDX,
            X86RegisterId.X86_REG_ESI => X86Register.RSI,
            X86RegisterId.X86_REG_EDI => X86Register.RDI,
            X86RegisterId.X86_REG_ESP => X86Register.RSP,
            X86RegisterId.X86_REG_EBP => X86Register.RBP,
            X86RegisterId.X86_REG_R8D => X86Register.R8,
            X86RegisterId.X86_REG_R9D => X86Register.R9,
            X86RegisterId.X86_REG_R10D => X86Register.R10,
            X86RegisterId.X86_REG_R11D => X86Register.R11,
            X86RegisterId.X86_REG_R12D => X86Register.R12,
            X86RegisterId.X86_REG_R13D => X86Register.R13,
            X86RegisterId.X86_REG_R14D => X86Register.R13,
            X86RegisterId.X86_REG_R15D => X86Register.R15,

            _ => throw new NotImplementedException(reg.Id.ToString()),
        };
    }

    public static byte GetSize(X86Register reg)
    {
        return reg switch
        {
            X86Register.RIP or X86Register.RAX or X86Register.RBX or X86Register.RCX or X86Register.RDX or X86Register.RSI or
            X86Register.RDI or X86Register.RSP or X86Register.RBP or X86Register.R8 or X86Register.R9 or X86Register.R10 or
            X86Register.R11 or X86Register.R12 or X86Register.R13 or X86Register.R14 or X86Register.R15 => 8 /* 64 bits */,

            X86Register.CS or X86Register.DS or X86Register.SS or X86Register.ES or X86Register.FS or X86Register.GS => 2 /* 16 bits */,
        };
    }

    public static string ToString(X86Register reg)
        => reg switch
        {
            X86Register.RIP => "rip",

            X86Register.RAX => "rax",
            X86Register.RBX => "rbx",
            X86Register.RCX => "rcx",
            X86Register.RDX => "rdx",
            X86Register.RSI => "rsi",
            X86Register.RDI => "rdi",
            X86Register.RSP => "rsp",
            X86Register.RBP => "rbp",
            // R[8-15] have an underscore for formatting the registers as `Value`s
            X86Register.R8 => "r8_",
            X86Register.R9 => "r9_",
            X86Register.R10 => "r10_",
            X86Register.R11 => "r11_",
            X86Register.R12 => "r12_",
            X86Register.R13 => "r13_",
            X86Register.R14 => "r14_",
            X86Register.R15 => "r15_",

            X86Register.CS => "cs",
            X86Register.DS => "ds",
            X86Register.SS => "ss",
            X86Register.ES => "es",
            X86Register.FS => "fs",
            X86Register.GS => "gs",
        };
}
