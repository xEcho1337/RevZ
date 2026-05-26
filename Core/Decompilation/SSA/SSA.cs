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

public class InvalidEncodingException(X86Instruction Instruction)
    : Exception($"Invalid encoding for instruction {Instruction.Id}")
{ }

public class SSA(List<BasicBlock> blocks)
{
    public List<BasicBlock> Blocks { get; } = blocks;
}

public class SSABuilder()
{
    private List<BasicBlock> blocks = [];

    // Current block
    private List<(Instruction, SourceInfo)> block = [];

    private readonly Dictionary<Registers.X86Register, Value> regState = [];
    private readonly string name = "x";
    private uint version;

    // Dictionary<Jcc instructions, (Condition operator, signed)>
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

                        Value ret = new(name, version++, new UnknownType(op.Size));
                        block.Add((new Call(ret, call_target, regState.ToFrozenDictionary()), addr));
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
                                rhs_value = GetRegister(rhs.Register, addr);
                                break;
                            case X86OperandType.Immediate:
                                rhs_value = new(name, version++, new IntType(true /* with an immediate ADD/SUB sign-extends */, rhs.Size));
                                block.Add((new Const(rhs_value, rhs.Immediate), addr));
                                break;
                            case X86OperandType.Memory:
                                rhs_value = new(name, version++, new IntType(false, IntType.Bit64));
                                block.Add((new Load(rhs_value, new MemoryAddress(rhs.Memory)), addr));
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
                                    block.Add((new BinaryOperation(op, res, GetRegister(lhs.Register, addr), rhs_value), addr));

                                    regState[Registers.GetRegister(lhs.Register)] = res;
                                    break;
                                }
                            case X86OperandType.Memory:
                                {
                                    Value load_val = new(name, version++, new IntType(false, lhs.Size));
                                    MemoryAddress mem = new(lhs.Memory);

                                    Value res = new(name, version++, type);
                                    block.AddRange([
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

        if (block.Count != 0)
            AddBlock((new Unreachable(), (nuint)asm.Last().Address));

        return new(blocks);
    }

    /*public static Instruction ParseMov(X86Instruction instr, bool zero_extend)
    {

    }*/
}
