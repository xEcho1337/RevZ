using System;
using Gee.External.Capstone.X86;
using Revbro.Core.IR.IRBuilder;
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
    public static readonly Register RIP = new("rip", 8, false);

    public static readonly Register RAX = new("rax", 8, false);
    public static readonly Register RBX = new("rbx", 8, false);
    public static readonly Register RCX = new("rcx", 8, false);
    public static readonly Register RDX = new("rdx", 8, false);
    public static readonly Register RSI = new("rsi", 8, false);
    public static readonly Register RDI = new("rdi", 8, false);
    public static readonly Register RSP = new("rsp", 8, true);
    public static readonly Register RBP = new("rbp", 8, true);
    public static readonly Register R8 = new("r8", 8, false);
    public static readonly Register R9 = new("r9", 8, false);
    public static readonly Register R10 = new("r10", 8, false);
    public static readonly Register R11 = new("r11", 8, false);
    public static readonly Register R12 = new("r12", 8, false);
    public static readonly Register R13 = new("r13", 8, false);
    public static readonly Register R14 = new("r14", 8, false);
    public static readonly Register R15 = new("r15", 8, false);

    public static readonly Register CS = new("cs", 2, false);
    public static readonly Register DS = new("ds", 2, false);
    public static readonly Register SS = new("ss", 2, false);
    public static readonly Register ES = new("es", 2, false);
    public static readonly Register FS = new("fs", 2, false);
    public static readonly Register GS = new("gs", 2, false);

    public static readonly Register[] SyscallCallingConvention = [RDI, RSI, RDX, R10, R8, R9];

    public static Register GetRegister(CapstoneX86Register reg)
    {
        return reg.Id switch
        {
            X86RegisterId.X86_REG_RIP => RIP,

            X86RegisterId.X86_REG_RAX => RAX,
            X86RegisterId.X86_REG_RBX => RBX,
            X86RegisterId.X86_REG_RCX => RCX,
            X86RegisterId.X86_REG_RDX => RDX,
            X86RegisterId.X86_REG_RSI => RSI,
            X86RegisterId.X86_REG_RDI => RDI,
            X86RegisterId.X86_REG_RSP => RSP,
            X86RegisterId.X86_REG_RBP => RBP,
            X86RegisterId.X86_REG_R8 => R8,
            X86RegisterId.X86_REG_R9 => R9,
            X86RegisterId.X86_REG_R10 => R10,
            X86RegisterId.X86_REG_R11 => R11,
            X86RegisterId.X86_REG_R12 => R12,
            X86RegisterId.X86_REG_R13 => R13,
            X86RegisterId.X86_REG_R14 => R13,
            X86RegisterId.X86_REG_R15 => R15,

            X86RegisterId.X86_REG_CS => CS,
            X86RegisterId.X86_REG_DS => DS,
            X86RegisterId.X86_REG_SS => SS,
            X86RegisterId.X86_REG_ES => ES,
            X86RegisterId.X86_REG_FS => FS,
            X86RegisterId.X86_REG_GS => GS,

            // 32-bit to 64-bit

            X86RegisterId.X86_REG_EIP => RIP,

            X86RegisterId.X86_REG_EAX => RAX,
            X86RegisterId.X86_REG_EBX => RBX,
            X86RegisterId.X86_REG_ECX => RCX,
            X86RegisterId.X86_REG_EDX => RDX,
            X86RegisterId.X86_REG_ESI => RSI,
            X86RegisterId.X86_REG_EDI => RDI,
            X86RegisterId.X86_REG_ESP => RSP,
            X86RegisterId.X86_REG_EBP => RBP,
            X86RegisterId.X86_REG_R8D => R8,
            X86RegisterId.X86_REG_R9D => R9,
            X86RegisterId.X86_REG_R10D => R10,
            X86RegisterId.X86_REG_R11D => R11,
            X86RegisterId.X86_REG_R12D => R12,
            X86RegisterId.X86_REG_R13D => R13,
            X86RegisterId.X86_REG_R14D => R13,
            X86RegisterId.X86_REG_R15D => R15,

            _ => throw new NotImplementedException(reg.Id.ToString()),
        };
    }
}
