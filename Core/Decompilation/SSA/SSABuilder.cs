using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Gee.External.Capstone.X86;
using Revbro.Core.Decompilation.Model;
using CapstoneX86Register = Gee.External.Capstone.X86.X86Register;

// Address of where the assembly instruction lives
using SourceInfo = nuint;

namespace Revbro.Core.Decompilation.SSA;

sealed class InvalidEncodingException(X86Instruction Instruction)
    : Exception($"Invalid encoding for instruction {Instruction.Id}")
{ }

sealed class Rex
{
    public static bool W(byte rex) => (rex & (1 << 3)) != 0;
}

sealed class ModRM
{
    public static byte GetReg(byte mod_rm) => (byte)((mod_rm >> 3) & 0b111);
}

public class SSABuilder()
{
    private List<BasicBlock> blocks = [];

    // Current block
    private List<(Instruction, SourceInfo)> block = [];

    private readonly Dictionary<Registers.X86Register, Value> regState = [];
    private readonly string name = "x";
    private uint version;

    // Dictionary<Binary operator, operator>
    public static readonly FrozenDictionary<X86InstructionId, BinaryOperation.Operator> BinaryOperators =
        new Dictionary<X86InstructionId, BinaryOperation.Operator>()
        {
            [X86InstructionId.X86_INS_ADD] = BinaryOperation.Operator.Add,
            [X86InstructionId.X86_INS_SUB] = BinaryOperation.Operator.Sub,
            [X86InstructionId.X86_INS_AND] = BinaryOperation.Operator.And,
            [X86InstructionId.X86_INS_OR] = BinaryOperation.Operator.Or,
            [X86InstructionId.X86_INS_XOR] = BinaryOperation.Operator.Xor,
        }.ToFrozenDictionary();

    // Dictionary<Jcc instruction, (Condition operator, signed)>
    public static readonly FrozenDictionary<X86InstructionId, (CBranch.Operator, bool)> JccInfo =
        new Dictionary<X86InstructionId, (CBranch.Operator, bool)>()
        {
            [X86InstructionId.X86_INS_JE] = (CBranch.Operator.Equal, false),
        }.ToFrozenDictionary();

    private void AddBlock((Instruction, SourceInfo) terminator)
    {
        blocks.Add(new(block, terminator));
        block = [];
    }

    private Value GetRegister(Registers.X86Register reg, nuint address)
    {
        if (regState.TryGetValue(reg, out var v))
            return v;

        Value val = new(name, version++, new UnknownType(Registers.GetSize(reg)));
        block.Add((new Input(val, reg), address));

        return val;
    }

    private Value GetRegister(CapstoneX86Register cs_reg, nuint address)
    {
        var reg = Registers.GetRegister(cs_reg);
        return GetRegister(reg, address);
    }
    public SSA Build(X86Instruction[] asm)
    {
        foreach (var instr in asm)
        {
            var details = instr.Details;
            var addr = (nuint)instr.Address;

            switch (instr.Id)
            {
                case X86InstructionId.Invalid:
                    throw new Exception("Found an invalid instruction");

                case X86InstructionId.X86_INS_NOP:
                    continue;

                case X86InstructionId.X86_INS_JMP:
                    {
                        var op = details.Operands[0];

                        OperatorTarget jmp_target = op.Type switch
                        {
                            X86OperandType.Register => new TargetRegister(GetRegister(op.Register, addr)),
                            X86OperandType.Immediate => new TargetRelative(op.Immediate),
                            X86OperandType.Memory => new TargetMemAddress(new MemoryAddress(op.Memory)),

                            _ => throw new InvalidEncodingException(instr),
                        };


                        AddBlock((new Branch(jmp_target), addr));
                        break;
                    }

                case X86InstructionId.X86_INS_MOV:
                    {
                        //ParseMov(instr);

                        var dest = details.Operands[0];
                        var src = details.Operands[1];

                        switch (dest.Type)
                        {
                            case X86OperandType.Memory:
                                switch (src.Type)
                                {
                                    case X86OperandType.Register:
                                        {
                                            Value v = GetRegister(src.Register, addr);
                                            block.Add((new Store(new MemoryAddress(dest.Memory), v), addr));
                                            break;
                                        }
                                    case X86OperandType.Immediate:
                                        {
                                            Value v = new(name, version++, new UnknownType(src.Size));
                                            block.AddRange([
                                                (new Const(v, src.Immediate), addr),
                                                (new Store(new MemoryAddress(dest.Memory), v), addr)
                                            ]);
                                            break;
                                        }

                                    default:
                                        throw new InvalidEncodingException(instr);
                                }
                                break;

                            case X86OperandType.Register:
                                var dest_reg = Registers.GetRegister(dest.Register);
                                switch (src.Type)
                                {
                                    case X86OperandType.Register:
                                        {
                                            Value src_value = GetRegister(src.Register, addr);
                                            Value dest_value = new(name, version++, src_value.Type);
                                            block.Add((new Copy(dest_value, src_value), addr));

                                            regState[dest_reg] = dest_value;
                                            break;
                                        }
                                    case X86OperandType.Immediate:
                                        {
                                            Value v = new(name, version++, new UnknownType(src.Size));
                                            block.Add((new Const(v, src.Immediate), addr));

                                            regState[dest_reg] = v;
                                            break;
                                        }
                                    case X86OperandType.Memory:
                                        {
                                            Value v = new(name, version++, new UnknownType(dest.Size));
                                            block.Add((new Load(v, new MemoryAddress(src.Memory)), addr));

                                            regState[dest_reg] = v;
                                            break;
                                        }

                                    default:
                                        throw new InvalidEncodingException(instr);
                                }
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        break;
                    }

                case X86InstructionId.X86_INS_CALL:
                    {
                        var op = instr.Details.Operands[0];

                        OperatorTarget call_target = op.Type switch
                        {
                            X86OperandType.Register => new TargetRegister(GetRegister(op.Register, addr)),
                            X86OperandType.Immediate => new TargetRelative(op.Immediate),
                            X86OperandType.Memory => new TargetMemAddress(new MemoryAddress(op.Memory)),

                            _ => throw new InvalidEncodingException(instr),
                        };

                        block.Add((new Call(null, call_target, regState.ToFrozenDictionary()), addr));
                        break;
                    }

                case X86InstructionId.X86_INS_INT:
                    {
                        var op = instr.Details.Operands[0];

                        if (op.Immediate == 0x80)
                            goto case X86InstructionId.X86_INS_SYSCALL;

                        throw new NotImplementedException($"int 0x{op.Immediate:X8}");
                    }
                case X86InstructionId.X86_INS_SYSENTER:
                case X86InstructionId.X86_INS_SYSCALL:
                    {
                        List<Value> args = [];
                        foreach (var reg in Registers.SyscallCallingConvention)
                            args.Add(GetRegister(reg, addr));

                        var number = GetRegister(Registers.X86Register.RAX, addr);
                        Value ret = new(name, version++, new UnknownType(8 /* RAX size */));

                        block.Add((new Syscall(ret, number, args), addr));
                        regState[Registers.X86Register.RAX] = ret;
                        break;
                    }

                default:
                    {
                        if (BinaryOperators.TryGetValue(instr.Id, out var op))
                            ParseBinaryOperator(instr, op);
                        break;
                    }
            }

        }

        if (block.Count != 0)
            AddBlock((new Unreachable(), (nuint)asm.Last().Address));

        version = 0;
        return new(blocks);
    }

    public void ParseBinaryOperator(X86Instruction instr, BinaryOperation.Operator op)
    {
        nuint addr = (nuint)instr.Address;
        var details = instr.Details;

        var src = instr.Details.Operands[1]; // source operand
        var dest = instr.Details.Operands[0]; // destination operand

        Value src_value;
        switch (src.Type)
        {
            case X86OperandType.Register:
                src_value = GetRegister(src.Register, addr);
                break;
            case X86OperandType.Immediate:
                bool sign_extends = instr.Id switch
                {
                    X86InstructionId.X86_INS_ADD =>
                        (Rex.W(details.Rex) && (details.Opcode[0] == 0x05)) // REX.W + 05 id
                        || (Rex.W(details.Rex) && (details.Opcode[0] == 0x81) && (ModRM.GetReg(details.ModRm) == 0)) // REX.W + 81 /0 id
                        || ((details.Opcode[0] == 0x83) && (ModRM.GetReg(details.ModRm) == 0)), // REX.W + 83 /0 ib, 83 /0 ib
                    X86InstructionId.X86_INS_OR =>
                        (Rex.W(details.Rex) && (details.Opcode[0] == 0x0D)) // REX.W + 0D id
                        || (Rex.W(details.Rex) && (details.Opcode[0] == 0x81) && (ModRM.GetReg(details.ModRm) == 1)) // REX.W + 81 /1 id
                        || ((details.Opcode[0] == 0x83) && (ModRM.GetReg(details.ModRm) == 1)), // REX.W + 83 /1 ib, 83 /1 ib
                    X86InstructionId.X86_INS_AND =>
                        (Rex.W(details.Rex) && (details.Opcode[0] == 0x25)) // REX.W + 25 id
                        || (Rex.W(details.Rex) && (details.Opcode[0] == 0x81) && (ModRM.GetReg(details.ModRm) == 4)) // REX.W + 81 /4 id
                        || ((details.Opcode[0] == 0x83) && (ModRM.GetReg(details.ModRm) == 4)), // REX.W + 83 /4 ib, 83 /4 ib
                    X86InstructionId.X86_INS_SUB =>
                        (Rex.W(details.Rex) && (details.Opcode[0] == 0x2D)) // REX.W + 2D id
                        || (Rex.W(details.Rex) && (details.Opcode[0] == 0x81) && (ModRM.GetReg(details.ModRm) == 5)) // REX.W + 81 /5 id
                        || ((details.Opcode[0] == 0x83) && (ModRM.GetReg(details.ModRm) == 5)), // REX.W + 83 /5 ib, 83 /5 ib
                    X86InstructionId.X86_INS_XOR =>
                        (Rex.W(details.Rex) && (details.Opcode[0] == 0x35)) // REX.W + 35 id
                        || (Rex.W(details.Rex) && (details.Opcode[0] == 0x81) && (ModRM.GetReg(details.ModRm) == 6)) // REX.W + 81 /6 id
                        || ((details.Opcode[0] == 0x83) && (ModRM.GetReg(details.ModRm) == 6)), // REX.W + 83 /6 ib, 83 /6 ib

                    _ => throw new NotImplementedException("sign-extend check for " + instr.Id),
                };

                src_value = new(name, version++, new IntType(sign_extends, src.Size));
                block.Add((new Const(src_value, src.Immediate), addr));
                break;
            case X86OperandType.Memory:
                src_value = new(name, version++, new IntType(false, IntType.Bit64));
                block.Add((new Load(src_value, new MemoryAddress(src.Memory)), addr));
                break;

            default:
                throw new InvalidEncodingException(instr);
        }


        IntType type = new(src.Type == X86OperandType.Immediate, dest.Size);
        switch (dest.Type)
        {
            case X86OperandType.Register:
                {
                    Value res = new(name, version++, type);
                    block.Add((new BinaryOperation(op, res, GetRegister(dest.Register, addr), src_value), addr));

                    regState[Registers.GetRegister(dest.Register)] = res;
                    break;
                }
            case X86OperandType.Memory:
                {
                    Value load_val = new(name, version++, new IntType(false, dest.Size));
                    MemoryAddress mem = new(dest.Memory);

                    Value res = new(name, version++, type);
                    block.AddRange([
                        (new Load(load_val, mem), addr),
                        (new BinaryOperation(op, res, load_val, src_value), addr),
                        (new Store(mem, res), addr),
                    ]);
                    break;
                }

            default:
                throw new InvalidEncodingException(instr);
        }

    }

    /*public static Instruction ParseMov(X86Instruction instr, bool zero_extend)
    {

    }*/
}
