using System.Collections.Immutable;
using System.Linq;
using System;
using Gee.External.Capstone.X86;
using RevZ.Core.IR.IRBuilder;
using CapstoneX86Register = Gee.External.Capstone.X86.X86Register;

namespace RevZ.Core.Decompilation.x86;

public static class AsmInstruction
{
    private static IAsmOperand Translate(X86Instruction instr, X86Operand op)
    {
        switch (op.Type)
        {
            case X86OperandType.Register:
                {
                    var (reg, size) = Registers.GetRegisterInfo(op.Register);
                    return new RegisterOperand(reg, size);
                }
            case X86OperandType.Immediate:
                return new ImmediateOperand(op.Immediate, op.Size);
            case X86OperandType.Memory:
                var mem = op.Memory;

                if (mem.Base is { Id: X86RegisterId.Invalid }
                    || mem.Index is { Id: X86RegisterId.Invalid }
                    || mem.Segment is { Id: X86RegisterId.Invalid }) 
                {
                    throw new Exception("invalid encoding of memory address");
                }

                if (mem.Base is { Id: X86RegisterId.X86_REG_RIP })
                {
                    var target = instr.Address + instr.Bytes.Length + mem.Displacement;
                    return new LabelOperand((ulong)target, true, Size: op.Size);
                }

                RegisterOperand? baseReg = null;
                RegisterOperand? indexReg = null;
                RegisterOperand? segmentReg = null;

                if (mem.Base != null)
                {
                    var (reg, size) = Registers.GetRegisterInfo(mem.Base);
                    baseReg = new RegisterOperand(reg, size);
                }

                if (mem.Index != null)
                {
                    var (reg, size) = Registers.GetRegisterInfo(mem.Index);
                    indexReg = new RegisterOperand(reg, size);
                }

                if (mem.Segment != null)
                {
                    var (reg, size) = Registers.GetRegisterInfo(mem.Segment);
                    segmentReg = new RegisterOperand(reg, size);
                }

                return new MemoryOperand(
                    baseReg,
                    indexReg,
                    segmentReg,
                    (byte)mem.Scale,
                    mem.Displacement,
                    op.Size
                );

            default:
                throw new Exception("Found Invalid operand");
        }
    }

    public static Core.AsmInstruction Translate(X86Instruction instr)
    {
        return new Core.AsmInstruction(
            (ulong)instr.Address,
            instr.Mnemonic,
            instr.Details.Operands
                .Select(op => Translate(instr, op))
                .ToArray()
        )
        {
            Bytes = instr.Bytes.ToArray()
        };
    }
}

public static class CallingConventions
{
    // TODO: finish implementing (check https://refspecs.linuxbase.org/elf/x86_64-abi-0.99.pdf )
    private static readonly CallingConvention SysV = new(
        "sysv", true,
        [Registers.RDI, Registers.RSI, Registers.RDX, Registers.RCX, Registers.R8, Registers.R9],
        Registers.RAX
    )
    {
        CallerSaved =
        [
            Registers.RAX, Registers.RCX, Registers.RDX,
            Registers.RSI, Registers.RDI,
            Registers.R8, Registers.R9, Registers.R10, Registers.R11,
        ]
    };

    public static readonly ImmutableArray<CallingConvention> Conventions = [
        SysV,
    ];
}

public static class CTypes
{
    public static readonly ImmutableArray<string?> IntTypesX64 = [
        null,
        "char",
        "short",
        null,
        "int",
        null,
        null,
        null,
        "long",
    ];

    public static readonly ImmutableArray<string?> IntTypesX86 = [
        null,
        "char",
        "short",
        null,
        "int",
        null,
        null,
        null,
        "long long",
    ];
}

internal static class Rex
{
    public static bool W(byte rex) => (rex & (1 << 3)) != 0;
}

internal static class ModRm
{
    public static byte GetReg(byte modRm) => (byte)((modRm >> 3) & 0b111);
}

public static class Registers
{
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

    // Aliases address the same storage, so they share the dictionary key.
    public static Register GetRegister(CapstoneX86Register reg)
    {
        if (TryGetVectorRegister(reg, out var vectorRegister))
            return vectorRegister;

        return reg.Id switch
        {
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
            X86RegisterId.X86_REG_R14 => R14,
            X86RegisterId.X86_REG_R15 => R15,

            X86RegisterId.X86_REG_CS => CS,
            X86RegisterId.X86_REG_DS => DS,
            X86RegisterId.X86_REG_SS => SS,
            X86RegisterId.X86_REG_ES => ES,
            X86RegisterId.X86_REG_FS => FS,
            X86RegisterId.X86_REG_GS => GS,

            X86RegisterId.X86_REG_EAX => RAX with { Size = 4 },
            X86RegisterId.X86_REG_EBX => RBX with { Size = 4 },
            X86RegisterId.X86_REG_ECX => RCX with { Size = 4 },
            X86RegisterId.X86_REG_EDX => RDX with { Size = 4 },
            X86RegisterId.X86_REG_ESI => RSI with { Size = 4 },
            X86RegisterId.X86_REG_EDI => RDI with { Size = 4 },
            X86RegisterId.X86_REG_ESP => RSP with { Size = 4 },
            X86RegisterId.X86_REG_EBP => RBP with { Size = 4 },
            X86RegisterId.X86_REG_R8D => R8 with { Size = 4 },
            X86RegisterId.X86_REG_R9D => R9 with { Size = 4 },
            X86RegisterId.X86_REG_R10D => R10 with { Size = 4 },
            X86RegisterId.X86_REG_R11D => R11 with { Size = 4 },
            X86RegisterId.X86_REG_R12D => R12 with { Size = 4 },
            X86RegisterId.X86_REG_R13D => R13 with { Size = 4 },
            X86RegisterId.X86_REG_R14D => R14 with { Size = 4 },
            X86RegisterId.X86_REG_R15D => R15 with { Size = 4 },

            X86RegisterId.X86_REG_AX => RAX with { Size = 2 },
            X86RegisterId.X86_REG_BX => RBX with { Size = 2 },
            X86RegisterId.X86_REG_CX => RCX with { Size = 2 },
            X86RegisterId.X86_REG_DX => RDX with { Size = 2 },
            X86RegisterId.X86_REG_SI => RSI with { Size = 2 },
            X86RegisterId.X86_REG_DI => RDI with { Size = 2 },
            X86RegisterId.X86_REG_SP => RSP with { Size = 2 },
            X86RegisterId.X86_REG_BP => RBP with { Size = 2 },
            X86RegisterId.X86_REG_R8W => R8 with { Size = 2 },
            X86RegisterId.X86_REG_R9W => R9 with { Size = 2 },
            X86RegisterId.X86_REG_R10W => R10 with { Size = 2 },
            X86RegisterId.X86_REG_R11W => R11 with { Size = 2 },
            X86RegisterId.X86_REG_R12W => R12 with { Size = 2 },
            X86RegisterId.X86_REG_R13W => R13 with { Size = 2 },
            X86RegisterId.X86_REG_R14W => R14 with { Size = 2 },
            X86RegisterId.X86_REG_R15W => R15 with { Size = 2 },

            X86RegisterId.X86_REG_AH => RAX with { Size = 1, Offset = 1 },
            X86RegisterId.X86_REG_BH => RBX with { Size = 1, Offset = 1 },
            X86RegisterId.X86_REG_CH => RCX with { Size = 1, Offset = 1 },
            X86RegisterId.X86_REG_DH => RDX with { Size = 1, Offset = 1 },

            X86RegisterId.X86_REG_AL => RAX with { Size = 1 },
            X86RegisterId.X86_REG_BL => RBX with { Size = 1 },
            X86RegisterId.X86_REG_CL => RCX with { Size = 1 },
            X86RegisterId.X86_REG_DL => RDX with { Size = 1 },

            X86RegisterId.X86_REG_SIL => RSI with { Size = 1 },
            X86RegisterId.X86_REG_DIL => RDI with { Size = 1 },
            X86RegisterId.X86_REG_SPL => RSP with { Size = 1 },
            X86RegisterId.X86_REG_BPL => RBP with { Size = 1 },
            X86RegisterId.X86_REG_R8B => R8 with { Size = 1 },
            X86RegisterId.X86_REG_R9B => R9 with { Size = 1 },
            X86RegisterId.X86_REG_R10B => R10 with { Size = 1 },
            X86RegisterId.X86_REG_R11B => R11 with { Size = 1 },
            X86RegisterId.X86_REG_R12B => R12 with { Size = 1 },
            X86RegisterId.X86_REG_R13B => R13 with { Size = 1 },
            X86RegisterId.X86_REG_R14B => R14 with { Size = 1 },
            X86RegisterId.X86_REG_R15B => R15 with { Size = 1 },

            _ => new Register(NormalizeRegisterName(reg), 8, false),
        };
    }

    public static (string, byte) GetRegisterInfo(CapstoneX86Register reg)
    {
        if (TryGetVectorRegister(reg, out var vectorRegister))
            return (vectorRegister.Name, vectorRegister.Size);

        return reg.Id switch
        {
            X86RegisterId.X86_REG_RIP => ("rip", 8),

            X86RegisterId.X86_REG_RAX => ("rax", 8),
            X86RegisterId.X86_REG_RBX => ("rbx", 8),
            X86RegisterId.X86_REG_RCX => ("rcx", 8),
            X86RegisterId.X86_REG_RDX => ("rdx", 8),
            X86RegisterId.X86_REG_RSI => ("rsi", 8),
            X86RegisterId.X86_REG_RDI => ("rdi", 8),
            X86RegisterId.X86_REG_RSP => ("rsp", 8),
            X86RegisterId.X86_REG_RBP => ("rbp", 8),
            X86RegisterId.X86_REG_R8 => ("r8", 8),
            X86RegisterId.X86_REG_R9 => ("r9", 8),
            X86RegisterId.X86_REG_R10 => ("r10", 8),
            X86RegisterId.X86_REG_R11 => ("r11", 8),
            X86RegisterId.X86_REG_R12 => ("r12", 8),
            X86RegisterId.X86_REG_R13 => ("r13", 8),
            X86RegisterId.X86_REG_R14 => ("r14", 8),
            X86RegisterId.X86_REG_R15 => ("r15", 8),

            X86RegisterId.X86_REG_EAX => ("eax", 4),
            X86RegisterId.X86_REG_EBX => ("ebx", 4),
            X86RegisterId.X86_REG_ECX => ("ecx", 4),
            X86RegisterId.X86_REG_EDX => ("edx", 4),
            X86RegisterId.X86_REG_ESI => ("esi", 4),
            X86RegisterId.X86_REG_EDI => ("edi", 4),
            X86RegisterId.X86_REG_ESP => ("esp", 4),
            X86RegisterId.X86_REG_EBP => ("ebp", 4),
            X86RegisterId.X86_REG_R8D => ("r8d", 4),
            X86RegisterId.X86_REG_R9D => ("r9d", 4),
            X86RegisterId.X86_REG_R10D => ("r10d", 4),
            X86RegisterId.X86_REG_R11D => ("r11d", 4),
            X86RegisterId.X86_REG_R12D => ("r12d", 4),
            X86RegisterId.X86_REG_R13D => ("r13d", 4),
            X86RegisterId.X86_REG_R14D => ("r14d", 4),
            X86RegisterId.X86_REG_R15D => ("r15d", 4),

            X86RegisterId.X86_REG_AX => ("ax", 2),
            X86RegisterId.X86_REG_BX => ("bx", 2),
            X86RegisterId.X86_REG_CX => ("cx", 2),
            X86RegisterId.X86_REG_DX => ("dx", 2),
            X86RegisterId.X86_REG_SI => ("si", 2),
            X86RegisterId.X86_REG_DI => ("di", 2),
            X86RegisterId.X86_REG_SP => ("sp", 2),
            X86RegisterId.X86_REG_BP => ("bp", 2),
            X86RegisterId.X86_REG_R8W => ("r8w", 2),
            X86RegisterId.X86_REG_R9W => ("r9w", 2),
            X86RegisterId.X86_REG_R10W => ("r10w", 2),
            X86RegisterId.X86_REG_R11W => ("r11w", 2),
            X86RegisterId.X86_REG_R12W => ("r12w", 2),
            X86RegisterId.X86_REG_R13W => ("r13w", 2),
            X86RegisterId.X86_REG_R14W => ("r14w", 2),
            X86RegisterId.X86_REG_R15W => ("r15w", 2),

            X86RegisterId.X86_REG_AH => ("ah", 1),
            X86RegisterId.X86_REG_BH => ("bh", 1),
            X86RegisterId.X86_REG_CH => ("ch", 1),
            X86RegisterId.X86_REG_DH => ("dh", 1),

            X86RegisterId.X86_REG_AL => ("al", 1),
            X86RegisterId.X86_REG_BL => ("bl", 1),
            X86RegisterId.X86_REG_CL => ("cl", 1),
            X86RegisterId.X86_REG_DL => ("dl", 1),

            X86RegisterId.X86_REG_SIL => ("sil", 1),
            X86RegisterId.X86_REG_DIL => ("dil", 1),
            X86RegisterId.X86_REG_SPL => ("spl", 1),
            X86RegisterId.X86_REG_BPL => ("bpl", 1),
            X86RegisterId.X86_REG_R8B => ("r8b", 1),
            X86RegisterId.X86_REG_R9B => ("r9b", 1),
            X86RegisterId.X86_REG_R10B => ("r10b", 1),
            X86RegisterId.X86_REG_R11B => ("r11b", 1),
            X86RegisterId.X86_REG_R12B => ("r12b", 1),
            X86RegisterId.X86_REG_R13B => ("r13b", 1),
            X86RegisterId.X86_REG_R14B => ("r14b", 1),
            X86RegisterId.X86_REG_R15B => ("r15b", 1),

            X86RegisterId.X86_REG_CS => ("cs", 2),
            X86RegisterId.X86_REG_DS => ("ds", 2),
            X86RegisterId.X86_REG_SS => ("ss", 2),
            X86RegisterId.X86_REG_ES => ("es", 2),
            X86RegisterId.X86_REG_FS => ("fs", 2),
            X86RegisterId.X86_REG_GS => ("gs", 2),

            _ => (NormalizeRegisterName(reg), 8),
        };
    }

    private static string NormalizeRegisterName(CapstoneX86Register reg)
    {
        const string prefix = "X86_REG_";
        var name = reg.Id.ToString();
        return name.StartsWith(prefix, StringComparison.Ordinal)
            ? name[prefix.Length..].ToLowerInvariant()
            : name.ToLowerInvariant();
    }

    private static bool TryGetVectorRegister(CapstoneX86Register reg, out Register register)
    {
        var name = reg.Id.ToString();
        if (name.StartsWith("X86_REG_XMM", StringComparison.Ordinal))
        {
            register = new Register(name[8..].ToLowerInvariant(), 16, false);
            return true;
        }

        if (name.StartsWith("X86_REG_YMM", StringComparison.Ordinal))
        {
            register = new Register(name[8..].ToLowerInvariant(), 32, false);
            return true;
        }

        if (name.StartsWith("X86_REG_ZMM", StringComparison.Ordinal))
        {
            register = new Register(name[8..].ToLowerInvariant(), 64, false);
            return true;
        }

        register = default;
        return false;
    }
}

public enum X86CpuProfile
{
    RyzenZen4,
    Architectural
}
