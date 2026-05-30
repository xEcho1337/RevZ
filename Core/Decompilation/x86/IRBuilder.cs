using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Gee.External.Capstone.X86;
using Revbro.Core.IR;
using CapstoneX86Register = Gee.External.Capstone.X86.X86Register;

namespace Revbro.Core.Decompilation.x86;

sealed class InvalidEncodingException : Exception
{
    public InvalidEncodingException(X86Instruction instr)
        : base($"Invalid encoding for instruction {instr.Id}")
    { }

    public InvalidEncodingException(X86MemoryOperandValue mem)
        : base($"Invalid encoding for memory operand {mem}")
    { }
}

public class IRBuilder(byte PointerSize) : IRBuilder<Registers.X86Register>
{
    // TODO: when C# 15 will be released use a union
    public record LastComparison(Value LHS, Value RHS, SourceInfo Address);

    public LastComparison? last_comparison;

    public byte PointerSize { get; init; } = PointerSize;

    // Dictionary<Binary operator, operator>
    public static readonly FrozenDictionary<X86InstructionId, BinaryOperation.Operator> BinaryOperators =
        new Dictionary<X86InstructionId, BinaryOperation.Operator>()
        {
            [X86InstructionId.X86_INS_ADD] = BinaryOperation.Operator.Add,
            [X86InstructionId.X86_INS_SUB] = BinaryOperation.Operator.Sub,
            [X86InstructionId.X86_INS_AND] = BinaryOperation.Operator.And,
            [X86InstructionId.X86_INS_OR] = BinaryOperation.Operator.Or,
            [X86InstructionId.X86_INS_XOR] = BinaryOperation.Operator.Xor,

            [X86InstructionId.X86_INS_SAL] = BinaryOperation.Operator.LShift,
            [X86InstructionId.X86_INS_SAR] = BinaryOperation.Operator.RShift,
        }.ToFrozenDictionary();

    // JCXZ, JECXZ and JRCXZ are not included (storing also a nullable register just for implementing three instruction)
    // Dictionary<Jcc instruction, (Condition operator, signed, OPTIONAL register to check)>
    public static readonly FrozenDictionary<X86InstructionId, (Comparison.Operand, bool)> JccInfo =
        new Dictionary<X86InstructionId, (Comparison.Operand, bool)>()
        {
            // JC

            [X86InstructionId.X86_INS_JE] = (Comparison.Operand.Equal, false),

            [X86InstructionId.X86_INS_JG] = (Comparison.Operand.Greater, true),
            [X86InstructionId.X86_INS_JGE] = (Comparison.Operand.GreaterEqual, true),

            [X86InstructionId.X86_INS_JL] = (Comparison.Operand.Less, true),
            [X86InstructionId.X86_INS_JLE] = (Comparison.Operand.LessEqual, true),

            // JNA, JNAE, JNB, JNBE, JNC

            [X86InstructionId.X86_INS_JNE] = (Comparison.Operand.NotEqual, false),

            // JNG, JNGE, JNL, JNLE

            // TODO: JNO, JNP, JNS

            // JNZ

            // TODO: JO, JP

            // JPE, JPO

            [X86InstructionId.X86_INS_JS] = (Comparison.Operand.Less, true),

            // JZ

            [X86InstructionId.X86_INS_JA] = (Comparison.Operand.Greater, false),
            [X86InstructionId.X86_INS_JAE] = (Comparison.Operand.GreaterEqual, false),

            [X86InstructionId.X86_INS_JB] = (Comparison.Operand.Less, false),
            [X86InstructionId.X86_INS_JBE] = (Comparison.Operand.LessEqual, false),

            // TODO: JC
        }.ToFrozenDictionary();

    private void CreateComparison(Value lhs, Value? _rhs, SourceInfo address)
    {
        Value rhs;
        if (_rhs == null)
        {
            rhs = CreateValue("imm", new UnknownType(TypeInfo.Bit8 /* why not? */));
            block.Add((new Const(rhs, 0), address));
        }
        else
        {
            rhs = _rhs;
        }

        last_comparison = new(lhs, rhs, address);
    }

    private Value GetRegister(Registers.X86Register reg)
    {
        // Check if the register was already assign in this block
        if (regs.TryGetValue(reg, out var reg_v))
            return reg_v;

        HashSet<Value> reg_list = [];
        bool all_types_equal = true;
        byte max_type_size = 0;

        {
            TypeInfo? last_type = null;
            foreach (var (_, pred_regs) in predecessors)
            {
                if (pred_regs.TryGetValue(reg, out var preg_v))
                {
                    if (last_type == null)
                        last_type = preg_v.Type;

                    if (all_types_equal && preg_v.Type != last_type)
                        all_types_equal = false;

                    if (preg_v.Type.Size > max_type_size)
                        max_type_size = preg_v.Type.Size;

                    reg_list.Add(preg_v);
                }
            }
        }

        Value v;
        switch (reg_list.Count)
        {
            // If the register was not found in the predecessors create a value
            case 0:
                v = CreateInitialRegisterValue(Registers.ToString(reg), new UnknownType(Registers.GetSize(reg)));
                break;
            case 1:
                v = reg_list.First();
                break;

            // Create Phi
            default:
                TypeInfo type = all_types_equal ? reg_list.First().Type : new UnknownType(max_type_size);
                v = CreatePhiValue(Registers.ToString(reg), type, reg_list.ToFrozenSet());
                break;
        }

        regs[reg] = v;
        return v;
    }

    private Value GetRegister(CapstoneX86Register cs_reg)
    {
        return GetRegister(Registers.GetRegister(cs_reg));
    }

    public Value ComputeMemAddr(X86MemoryOperandValue mem, SourceInfo address)
    {
        if ((mem.Base != null && mem.Base.Id == X86RegisterId.Invalid) ||
                (mem.Index != null && mem.Index.Id == X86RegisterId.Invalid) ||
                (mem.Segment != null && mem.Segment.Id == X86RegisterId.Invalid))
        {
            throw new Exception("invalid encoding of memory address");
        }

        Value[] values = new Value[4];
        byte idx = 0;

        if (mem.Segment != null)
            values[idx++] = GetRegister(mem.Segment);

        if (mem.Base != null)
            values[idx++] = GetRegister(mem.Base);

        if (mem.Index != null)
        {
            Value index = GetRegister(mem.Index);
            Value scale = CreateValue("scale_mem", new IntType(false, PointerSize));

            values[idx] = CreateValue("lshift_mem", new IntType(false, PointerSize));
            block.Add((new BinaryOperation(BinaryOperation.Operator.LShift, values[idx++], index, scale), address));
        }

        if (mem.Displacement != 0)
        {
            values[idx] = CreateValue("disp_mem", new IntType(true, PointerSize));
            block.Add((new Const(values[idx++], mem.Displacement), address));
        }

        TypeInfo ret_type = new PointerType(new IntType(false, PointerSize), PointerSize);
        switch (idx)
        {
            case 1:
                {
                    Value ret = CreateValue("mem", ret_type);
                    block.Add((new Copy(ret, values[0]), address));

                    return ret;
                }
            case 2:
                {
                    Value ret = CreateValue("mem", ret_type);
                    block.Add((new BinaryOperation(BinaryOperation.Operator.Add, ret, values[0], values[1]), address));

                    return ret;
                }
            case 3:
                {
                    Value v1 = CreateValue("comp_mem", new IntType(false, PointerSize));
                    block.Add((new BinaryOperation(BinaryOperation.Operator.Add, v1, values[0], values[1]), address));

                    Value ret = CreateValue("mem", ret_type);
                    block.Add((new BinaryOperation(BinaryOperation.Operator.Add, ret, v1, values[2]), address));

                    return ret;
                }
            case 4:
                {
                    Value v1 = CreateValue("comp_mem", new IntType(false, PointerSize));
                    block.Add((new BinaryOperation(BinaryOperation.Operator.Add, v1, values[0], values[1]), address));

                    Value v2 = CreateValue("comp_mem", new IntType(false, PointerSize));
                    block.Add((new BinaryOperation(BinaryOperation.Operator.Add, v2, v1, values[2]), address));

                    Value ret = CreateValue("mem", ret_type);
                    block.Add((new BinaryOperation(BinaryOperation.Operator.Add, ret, v2, values[3]), address));

                    return ret;
                }

            default:
                throw new InvalidEncodingException(mem);
        }
    }

    public Value ParseImmediate(long immediate, bool? signed, byte size, SourceInfo address)
    {
        Value imm_val = CreateValue("imm", (signed != null) ? new IntType(signed.Value, size) : new UnknownType(size));
        block.Add((new Const(imm_val, immediate), address));

        return imm_val;
    }

    public Value SignExtendImmediate(long immediate, byte fromSize, byte toSize, SourceInfo address)
    {
        Value imm_val = CreateValue("imm", new IntType(true, fromSize));
        Value sext_val = CreateValue("sext", new IntType(true, toSize));

        block.AddRange([
            (new Const(imm_val, immediate), address),
            (new SignExtend(sext_val, imm_val, toSize), address)
        ]);

        return sext_val;
    }

    public Value ZeroExtendImmediate(long immediate, byte fromSize, byte toSize, SourceInfo address)
    {
        Value imm_val = CreateValue("imm", new IntType(false, fromSize));
        Value zext_val = CreateValue("zext", new IntType(false, toSize));

        block.AddRange([
            (new Const(imm_val, immediate), address),
            (new SignExtend(zext_val, imm_val, toSize), address)
        ]);

        return zext_val;
    }

    public IR.Function Build(string function_name, X86Instruction[] asm)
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

                        OperatorTarget jmp_target;
                        switch (op.Type)
                        {
                            case X86OperandType.Register:
                                jmp_target = new TargetRegister(GetRegister(op.Register));
                                break;

                            case X86OperandType.Immediate:
                                Value rel;
                                if (details.Opcode.SequenceEqual(new byte[] { 0xEB }) // EB cb
                                   || details.Opcode.SequenceEqual(new byte[] { 0xE9 }) // E9 cd
                                )
                                {
                                    rel = SignExtendImmediate(op.Immediate, op.Size, TypeInfo.Bit64, addr);
                                }
                                else
                                {
                                    rel = ParseImmediate(op.Immediate, true, op.Size, addr);
                                }

                                jmp_target = new TargetRelative(rel);
                                break;

                            case X86OperandType.Memory:
                                jmp_target = new TargetMemAddress(ComputeMemAddr(op.Memory, addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        AddBlock((new Branch(jmp_target), addr));
                        break;
                    }

                case X86InstructionId.X86_INS_TEST:
                    {
                        var lhs = details.Operands[0];
                        var rhs = details.Operands[1];

                        Value lhs_value;
                        switch (lhs.Type)
                        {
                            case X86OperandType.Register:
                                lhs_value = GetRegister(lhs.Register);
                                break;
                            case X86OperandType.Memory:
                                var mem_addr = ComputeMemAddr(lhs.Memory, addr);
                                lhs_value = CreateValue(null, new UnknownType(lhs.Size));

                                block.Add((new Load(lhs_value, mem_addr), addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        Value rhs_value;
                        switch (rhs.Type)
                        {
                            case X86OperandType.Register:
                                rhs_value = GetRegister(rhs.Register);
                                break;
                            case X86OperandType.Immediate:
                                if ((Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0xA9 })) // REX.W + A9 id
                                    || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0xF7 }) && (ModRm.GetReg(details.ModRm) == 0)) // REX.W + F7 /0 id
                                )
                                {
                                    rhs_value = SignExtendImmediate(rhs.Immediate, rhs.Size, lhs.Size, addr);
                                }
                                else
                                {
                                    rhs_value = ParseImmediate(rhs.Immediate, null, rhs.Size, addr);
                                }
                                break;
                            case X86OperandType.Memory:
                                var mem_addr = ComputeMemAddr(rhs.Memory, addr);
                                rhs_value = CreateValue(null, new UnknownType(rhs.Size));

                                block.Add((new Load(rhs_value, mem_addr), addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        Value res = CreateValue("test", new UnknownType(TypeInfo.Bit64));
                        block.Add((new BinaryOperation(BinaryOperation.Operator.And, res, lhs_value, rhs_value), addr));

                        CreateComparison(res, null, addr);
                        break;
                    }
                case X86InstructionId.X86_INS_CMP:
                    {
                        var lhs = details.Operands[0];
                        var rhs = details.Operands[1];

                        Value lhs_value;
                        switch (lhs.Type)
                        {
                            case X86OperandType.Register:
                                lhs_value = GetRegister(lhs.Register);
                                break;
                            case X86OperandType.Memory:
                                var mem_addr = ComputeMemAddr(lhs.Memory, addr);
                                lhs_value = CreateValue(null, new UnknownType(lhs.Size));

                                block.Add((new Load(lhs_value, mem_addr), addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        Value rhs_value;
                        switch (rhs.Type)
                        {
                            case X86OperandType.Register:
                                rhs_value = GetRegister(rhs.Register);
                                break;
                            case X86OperandType.Immediate:
                                if ((Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x3D })) // REX.W + 3D id
                                    || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && (ModRm.GetReg(details.ModRm) == 7)) // REX.W + 81 /7 id
                                )
                                {
                                    rhs_value = SignExtendImmediate(rhs.Immediate, rhs.Size, lhs.Size, addr);
                                }
                                else
                                {
                                    rhs_value = ParseImmediate(rhs.Immediate, null, rhs.Size, addr);
                                }
                                break;
                            case X86OperandType.Memory:
                                var mem_addr = ComputeMemAddr(rhs.Memory, addr);
                                rhs_value = CreateValue(null, new UnknownType(rhs.Size));

                                block.Add((new Load(rhs_value, mem_addr), addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        CreateComparison(lhs_value, rhs_value, addr);
                        break;
                    }

                // TODO: JCXZ, JECXZ and JRCXZ

                case X86InstructionId.X86_INS_MOV:
                    {
                        var dest = details.Operands[0];
                        var src = details.Operands[1];

                        Value src_value;
                        switch (src.Type)
                        {
                            case X86OperandType.Register:
                                src_value = GetRegister(src.Register);
                                break;

                            case X86OperandType.Immediate:
                                if (dest.Type == X86OperandType.Immediate)
                                    throw new InvalidEncodingException(instr);

                                if (details.Opcode.SequenceEqual(new byte[] { 0x8C }) && (details.ModRm != 0)) // REX.W + 8C /r, 8C /r
                                    src_value = ZeroExtendImmediate(src.Immediate, src.Size, dest.Size, addr);
                                else if (details.Opcode.SequenceEqual(new byte[] { 0xC7 }) && (ModRm.GetReg(details.ModRm) == 0)) // REX.W + C7 /0 id
                                    src_value = SignExtendImmediate(src.Immediate, src.Size, IntType.Bit64, addr);
                                else
                                    src_value = ParseImmediate(src.Immediate, null, src.Size, addr);

                                break;

                            case X86OperandType.Memory:
                                src_value = CreateValue(null, new UnknownType(src.Size));
                                block.Add((new Load(src_value, ComputeMemAddr(src.Memory, addr)), addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        switch (dest.Type)
                        {
                            case X86OperandType.Memory:
                                block.Add((new Store(ComputeMemAddr(dest.Memory, addr), src_value), addr));
                                break;

                            case X86OperandType.Register:
                                var dest_reg = Registers.GetRegister(dest.Register);
                                Value res = CreateValue(Registers.ToString(dest_reg), new UnknownType(src.Size));

                                block.Add((new Copy(res, src_value), addr));
                                regs[dest_reg] = src_value;
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        break;
                    }

                case X86InstructionId.X86_INS_CALL:
                    {
                        var op = details.Operands[0];

                        OperatorTarget call_target;
                        switch (op.Type)
                        {
                            case X86OperandType.Register:
                                call_target = new TargetRegister(GetRegister(op.Register));
                                break;

                            case X86OperandType.Immediate:
                                // TODO: check for REX.W + FF /3, FF /3
                                if (details.Opcode.SequenceEqual(new byte[] { 0xE8 }) && op.Size == 4) // E8 cd (THE FOLLOWING HAPPENS IN LONG MODE)
                                    call_target = new TargetRelative(SignExtendImmediate(op.Immediate, IntType.Bit32, IntType.Bit64, addr));
                                else
                                    call_target = new TargetRelative(ParseImmediate(op.Immediate, true, op.Size, addr));
                                break;

                            case X86OperandType.Memory:
                                call_target = new TargetMemAddress(ComputeMemAddr(op.Memory, addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        block.Add((new Call(null, call_target, null), addr));
                        break;
                    }
                case X86InstructionId.X86_INS_RET:
                    AddBlock((new Return(), addr));
                    break;

                case X86InstructionId.X86_INS_INT:
                    {
                        var op = details.Operands[0];

                        if (op.Immediate == 0x80)
                            goto case X86InstructionId.X86_INS_SYSCALL;

                        throw new NotImplementedException($"int 0x{op.Immediate:X8}");
                    }
                case X86InstructionId.X86_INS_SYSENTER:
                case X86InstructionId.X86_INS_SYSCALL:
                    {
                        List<Value> args = [];
                        foreach (var reg in Registers.SyscallCallingConvention)
                            args.Add(GetRegister(reg));

                        var number = GetRegister(Registers.X86Register.RAX);
                        Value ret = CreateValue("syscall_res", new UnknownType(PointerSize /* RAX/EAX size */));

                        block.Add((new Syscall(ret, number, args), addr));
                        regs[Registers.X86Register.RAX] = ret;
                        break;
                    }

                case X86InstructionId.X86_INS_LEA:
                    {
                        var src = details.Operands[1]; // source operand
                        var dest = details.Operands[0]; // destination operand

                        if (src.Type != X86OperandType.Memory)
                            throw new InvalidEncodingException(instr);

                        if (dest.Type != X86OperandType.Register)
                            throw new InvalidEncodingException(instr);

                        regs[Registers.GetRegister(dest.Register)] = ComputeMemAddr(src.Memory, addr);
                        break;
                    }

                default:
                    {
                        if (BinaryOperators.TryGetValue(instr.Id, out var op))
                            ParseBinaryOperator(instr, op);
                        else if (JccInfo.TryGetValue(instr.Id, out var jcc))
                            ParseJcc(instr, jcc);

                        break;
                    }
            }

        }

        if (block.Count != 0)
            AddBlock((new Unreachable(), (nuint)asm.Last().Address));

        return new(function_name)
        {
            Blocks = blocks,
        };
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
                src_value = GetRegister(src.Register);
                break;
            case X86OperandType.Immediate:
                bool sign_extends = instr.Id switch
                {
                    X86InstructionId.X86_INS_ADD =>
                        (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x05 })) // REX.W + 05 id
                        || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && (ModRm.GetReg(details.ModRm) == 0)) // REX.W + 81 /0 id
                        || (details.Opcode.SequenceEqual(new byte[] { 0x83 }) && (ModRm.GetReg(details.ModRm) == 0)), // REX.W + 83 /0 ib, 83 /0 ib
                    X86InstructionId.X86_INS_OR =>
                        (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x0D })) // REX.W + 0D id
                        || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && (ModRm.GetReg(details.ModRm) == 1)) // REX.W + 81 /1 id
                        || (details.Opcode.SequenceEqual(new byte[] { 0x83 }) && (ModRm.GetReg(details.ModRm) == 1)), // REX.W + 83 /1 ib, 83 /1 ib
                    X86InstructionId.X86_INS_AND =>
                        (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x25 })) // REX.W + 25 id
                        || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && (ModRm.GetReg(details.ModRm) == 4)) // REX.W + 81 /4 id
                        || (details.Opcode.SequenceEqual(new byte[] { 0x83 }) && (ModRm.GetReg(details.ModRm) == 4)), // REX.W + 83 /4 ib, 83 /4 ib
                    X86InstructionId.X86_INS_SUB =>
                        (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x2D })) // REX.W + 2D id
                        || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && (ModRm.GetReg(details.ModRm) == 5)) // REX.W + 81 /5 id
                        || (details.Opcode.SequenceEqual(new byte[] { 0x83 }) && (ModRm.GetReg(details.ModRm) == 5)), // REX.W + 83 /5 ib, 83 /5 ib
                    X86InstructionId.X86_INS_XOR =>
                        (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x35 })) // REX.W + 35 id
                        || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && (ModRm.GetReg(details.ModRm) == 6)) // REX.W + 81 /6 id
                        || (details.Opcode.SequenceEqual(new byte[] { 0x83 }) && (ModRm.GetReg(details.ModRm) == 6)), // REX.W + 83 /6 ib, 83 /6 ib

                    X86InstructionId.X86_INS_SAL => false,
                    X86InstructionId.X86_INS_SAR => false,

                    _ => throw new NotImplementedException("sign-extend check for " + instr.Id),
                };

                if (sign_extends)
                    src_value = SignExtendImmediate(src.Immediate, src.Size, dest.Size, addr);
                else
                    src_value = ParseImmediate(src.Immediate, false, src.Size, addr);

                break;
            case X86OperandType.Memory:
                var mem = ComputeMemAddr(src.Memory, addr);
                src_value = CreateValue(null, new IntType(false, PointerSize));

                block.Add((new Load(src_value, mem), addr));
                break;

            default:
                throw new InvalidEncodingException(instr);
        }


        IntType type = new(src.Type == X86OperandType.Immediate, dest.Size);
        Value dest_value;
        switch (dest.Type)
        {
            case X86OperandType.Register:
                {
                    dest_value = GetRegister(dest.Register);
                    Value res = CreateValue("arith", type);

                    block.Add((new BinaryOperation(op, res, dest_value, src_value), addr));
                    regs[Registers.GetRegister(dest.Register)] = res;
                    break;
                }
            case X86OperandType.Memory:
                {
                    dest_value = CreateValue(null, new IntType(false, dest.Size));
                    Value mem = ComputeMemAddr(dest.Memory, addr);

                    Value res = CreateValue("arith", type);
                    block.AddRange([
                        (new Load(dest_value, mem), addr),
                        (new BinaryOperation(op, res, dest_value, src_value), addr),
                        (new Store(mem, res), addr),
                    ]);
                    break;
                }

            default:
                throw new InvalidEncodingException(instr);
        }

        switch (instr.Id)
        {
            case X86InstructionId.X86_INS_ADD:
            case X86InstructionId.X86_INS_SUB:
            case X86InstructionId.X86_INS_SAL:
            case X86InstructionId.X86_INS_SAR:
                CreateComparison(dest_value, src_value, addr);
                break;
        }
    }

    public void ParseJcc(X86Instruction instr, (Comparison.Operand, bool) info)
    {
        var addr = (nuint)instr.Address;

        var op = info.Item1;
        var signed = info.Item2;

        var dest = instr.Details.Operands[0];
        if (dest.Type != X86OperandType.Immediate)
            throw new InvalidEncodingException(instr);

        if (last_comparison == null)
            throw new Exception($"0x{addr:X8}: Jcc must be preceded with an instruction that \"produces\" flags");

        Value cmp_val = CreateValue("cmp", new BooleanType());
        block.Add((
            new Comparison(cmp_val, last_comparison.LHS, last_comparison.RHS, op, signed),
            last_comparison.Address
        ));
        AddBlock((new CBranch(cmp_val, new TargetRelative(ParseImmediate(dest.Immediate, true, dest.Size, addr)), null, null), addr));
    }
}
