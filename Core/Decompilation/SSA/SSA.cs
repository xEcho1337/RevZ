using System;
using System.Collections.Generic;
using Gee.External.Capstone.X86;

using CapstoneX86Register = Gee.External.Capstone.X86.X86Register;

namespace Revbro.Core.Decompilation.SSA;

// Address of where the assembly instruction lives
using SourceInfo = nuint;

public class InvalidEncodingException : Exception
{
    public X86Instruction Instruction { get; init; }

    public InvalidEncodingException(X86Instruction instr)
        : base($"Invalid encoding for instruction {instr.Id}")
    {
        Instruction = instr;
    }
}

public class SSABuilder()
{
    private Dictionary<Registers.X86Register, Value> regState = new();
    private string name = "x";
    private uint version = 0;

    private Value GetRegister(ref List<(Instruction, SourceInfo)> ssa, Registers.X86Register reg, nuint address)
    {
        if (regState.TryGetValue(reg, out var v))
            return v;

        Value val = new(name, version++, new UnknownType(Registers.GetSize(reg)));
        ssa.Add((new Input(val, reg), address));

        return val;
    }

    private Value GetRegister(ref List<(Instruction, SourceInfo)> ssa, CapstoneX86Register cs_reg, nuint address)
    {
        var reg = Registers.GetRegister(cs_reg);
        return GetRegister(ref ssa, reg, address);
    }
    public List<(Instruction, SourceInfo)> Build(X86Instruction[] asm)
    {
        var ssa = new List<(Instruction, SourceInfo)>();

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
                                            Value v = GetRegister(ref ssa, src.Register, addr);
                                            ssa.Add((new Store(new MemoryAddress(dest.Memory), v), addr));
                                            break;
                                        }
                                    case X86OperandType.Immediate:
                                        {
                                            Value v = new(name, version++, new UnknownType(src.Size));
                                            ssa.AddRange([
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
                                            Value src_value = GetRegister(ref ssa, src.Register, addr);
                                            Value dest_value = new(name, version++, src_value.Type);
                                            ssa.Add((new Copy(dest_value, src_value), addr));

                                            regState[dest_reg] = dest_value;
                                            break;
                                        }
                                    case X86OperandType.Immediate:
                                        {
                                            Value v = new(name, version++, new UnknownType(src.Size));
                                            ssa.Add((new Const(v, src.Immediate), addr));

                                            regState[dest_reg] = v;
                                            break;
                                        }
                                    case X86OperandType.Memory:
                                        {
                                            Value v = new(name, version++, new UnknownType(dest.Size));
                                            ssa.Add((new Load(v, new MemoryAddress(src.Memory)), addr));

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

                        CallTarget call_target = op.Type switch
                        {
                            X86OperandType.Register => new TargetRegister(GetRegister(ref ssa, op.Register, addr)),
                            X86OperandType.Immediate => new TargetRelative(op.Immediate),
                            X86OperandType.Memory => new TargetMemAddress(new MemoryAddress(op.Memory)),

                            _ => throw new InvalidEncodingException(instr),
                        };

                        List<Value> args = new();
                        // FIXME: this does not make any sense: there are a lot of calling conventions,
                        // so just relying on one is not good. We shouldn't do this and instead on optimization
                        // phase see what register are used.
                        foreach (var reg in Registers.CallingConvention)
                            args.Add(GetRegister(ref ssa, reg, addr));

                        Value ret = new(name, version++, new UnknownType(op.Size));

                        ssa.Add((new Call(ret, call_target, args), addr));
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
                        List<Value> args = new();
                        foreach (var reg in Registers.SyscallCallingConvention)
                            args.Add(GetRegister(ref ssa, reg, addr));

                        var number = GetRegister(ref ssa, Registers.X86Register.RAX, addr);
                        Value ret = new(name, version++, new UnknownType(8 /* RAX size */));

                        ssa.Add((new Syscall(ret, number, args), addr));
                        regState[Registers.X86Register.RAX] = ret;
                        break;
                    }

                case X86InstructionId.X86_INS_ADD:
                case X86InstructionId.X86_INS_SUB:
                    {
                        var op = instr.Id == X86InstructionId.X86_INS_ADD ? BinaryOperation.Operator.Add : BinaryOperation.Operator.Sub;

                        var rhs = instr.Details.Operands[1]; // source operand
                        var lhs = instr.Details.Operands[0]; // destination operand

                        Value rhs_value;
                        switch (rhs.Type)
                        {
                            case X86OperandType.Register:
                                rhs_value = GetRegister(ref ssa, rhs.Register, addr);
                                break;
                            case X86OperandType.Immediate:
                                rhs_value = new(name, version++, new IntType(true /* with an immediate ADD/SUB sign-extends */, rhs.Size));
                                ssa.Add((new Const(rhs_value, rhs.Immediate), addr));
                                break;
                            case X86OperandType.Memory:
                                rhs_value = new(name, version++, new IntType(false, IntType.Bit64));
                                ssa.Add((new Load(rhs_value, new MemoryAddress(rhs.Memory)), addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }


                        IntType type = new(rhs.Type == X86OperandType.Immediate, lhs.Size);
                        switch (lhs.Type)
                        {
                            case X86OperandType.Register:
                                {
                                    Value res = new(name, version++, type);
                                    ssa.Add((new BinaryOperation(op, res, GetRegister(ref ssa, lhs.Register, addr), rhs_value), addr));

                                    regState[Registers.GetRegister(lhs.Register)] = res;
                                    break;
                                }
                            case X86OperandType.Memory:
                                {
                                    Value load_val = new(name, version++, new IntType(false, lhs.Size));
                                    MemoryAddress mem = new(lhs.Memory);

                                    Value res = new(name, version++, type);
                                    ssa.AddRange([
                                            (new Load(load_val, mem), addr),
                                            (new BinaryOperation(op, res, load_val, rhs_value), addr),
                                            (new Store(mem, res), addr),
                                    ]);
                                    break;
                                }

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        break;
                    }

                    /* TODO: uncomment me
                    default:
                        throw new NotImplementedException(instr.Id);
                    */
            }

        }

        return ssa;
    }

    /*public static Instruction ParseMov(X86Instruction instr, bool zero_extend)
    {

    }*/
}
