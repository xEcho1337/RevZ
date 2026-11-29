using System;
using System.Linq;
using Gee.External.Capstone.X86;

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
