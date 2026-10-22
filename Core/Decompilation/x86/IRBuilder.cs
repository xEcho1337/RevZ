using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Gee.External.Capstone.X86;
using Revbro.Core.IR;
using Revbro.Core.IR.IRBuilder;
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

public class IRBuilder(byte PointerSize, ImmutableArray<CallingConvention>? CallConvs = null) : IR.IRBuilder.IRBuilder
{
    // TODO: when C# 15 will be released use a union
    public record LastComparison(Value LHS, Value RHS, SourceInfo Address);

    public LastComparison? last_comparison;

    public byte PointerSize { get; init; } = PointerSize;

    public ImmutableArray<CallingConvention> CallConvs { get; init; } = CallConvs ?? CallingConventions.Conventions;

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
        last_comparison = new(lhs, _rhs ?? CreateConstValue(null, TypeInfo.Bit8, 0), address);
    }

    private Value GetRegister(CapstoneX86Register cs_reg, X86Instruction instr)
    {
        if (cs_reg.Id == X86RegisterId.X86_REG_RIP)
            return CreateConstValue(false, TypeInfo.Bit64, instr.Address + instr.Bytes.Length);
        else
            return GetRegister(Registers.GetRegister(cs_reg), (SourceInfo)instr.Address);
    }

    public Value ComputeMemAddr(X86MemoryOperandValue mem, X86Instruction instr)
    {
        if ((mem.Base != null && mem.Base.Id == X86RegisterId.Invalid) ||
                (mem.Index != null && mem.Index.Id == X86RegisterId.Invalid) ||
                (mem.Segment != null && mem.Segment.Id == X86RegisterId.Invalid))
        {
            throw new Exception("invalid encoding of memory address");
        }

        var addr = (SourceInfo)instr.Address;

        // RIP-relative operands already identify an absolute address, so keep it as a
        // single constant instead of rebuilding "next instruction + displacement".
        if (mem.Base is { Id: X86RegisterId.X86_REG_RIP })
        {
            var target = unchecked((long)((ulong)instr.Address + (ulong)instr.Bytes.Length + (ulong)mem.Displacement));
            return CreateConstValue(false, PointerSize, target);
        }

        Value[] values = new Value[4];
        byte idx = 0;

        if (mem.Segment != null)
            values[idx++] = GetRegister(mem.Segment, instr);

        if (mem.Base != null)
            values[idx++] = GetRegister(mem.Base, instr);

        if (mem.Index != null)
        {
            var index = GetRegister(mem.Index, instr);
            var scale = CreateConstValue(false, IntType.Bit8 /* 2-bit field */, mem.Scale);

            values[idx] = CreateNamedValue("lshift_mem", new IntType(false, PointerSize));
            Add(new BinaryOperation(BinaryOperation.Operator.LShift, (NamedValue)values[idx++], index, scale), [index, scale], addr);
        }

        if (mem.Displacement != 0)
            values[idx++] = CreateConstValue(true, PointerSize, mem.Displacement);

        TypeInfo ret_type = new PointerType(new IntType(false, PointerSize), PointerSize);
        switch (idx)
        {
            case 1:
                {
                    var ret = CreateNamedValue("mem", ret_type);
                    Add(new Copy(ret, values[0]), values[0], addr);

                    return ret;
                }
            case 2:
                {
                    var ret = CreateNamedValue("mem", ret_type);
                    Add(
                        new BinaryOperation(BinaryOperation.Operator.Add, ret, values[0], values[1]),
                        [values[0], values[1]],
                        addr
                    );

                    return ret;
                }
            case 3:
                {
                    var v1 = CreateNamedValue("comp_mem", new IntType(false, PointerSize));
                    Add(
                        new BinaryOperation(BinaryOperation.Operator.Add, v1, values[0], values[1]),
                        [values[0], values[1]],
                        addr
                    );

                    var ret = CreateNamedValue("mem", ret_type);
                    Add(
                        new BinaryOperation(BinaryOperation.Operator.Add, ret, v1, values[2]),
                        [v1, values[2]],
                        addr
                    );

                    return ret;
                }
            case 4:
                {
                    var v1 = CreateNamedValue("comp_mem", new IntType(false, PointerSize));
                    Add(
                        new BinaryOperation(BinaryOperation.Operator.Add, v1, values[0], values[1]),
                        [values[0], values[1]],
                        addr
                    );

                    var v2 = CreateNamedValue("comp_mem", new IntType(false, PointerSize));
                    Add(
                        new BinaryOperation(BinaryOperation.Operator.Add, v2, v1, values[2]),
                        [v1, values[2]],
                        addr
                    );

                    var ret = CreateNamedValue("mem", ret_type);
                    Add(
                        new BinaryOperation(BinaryOperation.Operator.Add, ret, v2, values[3]),
                        [v2, values[3]],
                        addr
                    );

                    return ret;
                }

            default:
                throw new InvalidEncodingException(mem);
        }
    }

    private static bool IsUndefinedArgument(Value value, Register register)
        => value is InitialRegisterValue v && v.Register == register;

    private (FrozenDictionary<Register, Value>, FrozenSet<Register>) CaptureCallRegisters(SourceInfo address)
    {
        var values = new Dictionary<Register, Value>();
        var defined = new HashSet<Register>();

        foreach (var register in CallConvs.SelectMany(callConv => callConv.Arguments).Distinct())
        {
            var hasValue = regs.ContainsKey(register)
                || predecessors.Any(pred => pred.Item2.ContainsKey(register));

            if (!hasValue)
                continue;

            var value = GetRegister(register, address);
            values[register] = value;

            if (!IsUndefinedArgument(value, register))
                defined.Add(register);
        }

        return (values.ToFrozenDictionary(), defined.ToFrozenSet());
    }

    private void ClobberCallerSaved()
    {
        // Call results are not modeled yet, so keep output registers as-is instead of
        // turning them into fake function parameters after the call.
        var outputs = CallConvs.Select(callConv => callConv.Output).ToHashSet();

        foreach (var register in CallConvs.SelectMany(callConv => callConv.CallerSaved).Distinct())
        {
            if (!outputs.Contains(register))
                regs.Remove(register);
        }
    }

    private (OperatorTarget, Value) GetOperatorTarget(X86Instruction instr, X86Operand op)
    {
        OperatorTarget target;
        Value value_used;
        switch (op.Type)
        {
            case X86OperandType.Register:
                value_used = GetRegister(op.Register, instr);
                target = new TargetRegister(value_used);
                break;
            case X86OperandType.Immediate:
                value_used = CreateConstValue(true, op.Size, op.Immediate);
                target = new TargetAbsolute((Const)value_used);
                break;
            case X86OperandType.Memory:
                value_used = ComputeMemAddr(op.Memory, instr);
                target = new TargetMemAddress(value_used);
                break;

            default:
                throw new InvalidEncodingException(instr);
        }

        return (target, value_used);
    }

    public IR.Function Build(string function_name, X86Instruction[] asm)
    {
        foreach (var instr in asm)
        {
            var details = instr.Details;
            SourceInfo addr = (SourceInfo)instr.Address;

            switch (instr.Id)
            {
                case X86InstructionId.Invalid:
                    throw new Exception("Found an invalid instruction");

                case X86InstructionId.X86_INS_NOP:
                    continue;

                case X86InstructionId.X86_INS_JE:
                case X86InstructionId.X86_INS_JNE:
                case X86InstructionId.X86_INS_JA:
                case X86InstructionId.X86_INS_JAE:
                case X86InstructionId.X86_INS_JB:
                case X86InstructionId.X86_INS_JBE:
                case X86InstructionId.X86_INS_JG:
                case X86InstructionId.X86_INS_JGE:
                case X86InstructionId.X86_INS_JL:
                case X86InstructionId.X86_INS_JLE:
                case X86InstructionId.X86_INS_JMP:
                    {
                        var (jmp_target, value_used) = GetOperatorTarget(instr, details.Operands[0]);

                        AddBlock(new Branch(jmp_target, null), [value_used], addr);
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
                                lhs_value = GetRegister(lhs.Register, instr);
                                break;
                            case X86OperandType.Memory:
                                var mem_addr = ComputeMemAddr(lhs.Memory, instr);
                                lhs_value = CreateNamedValue(null, new UnknownType(lhs.Size));

                                Add(new Load((NamedValue)lhs_value, mem_addr), mem_addr, addr);
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        Value rhs_value;
                        switch (rhs.Type)
                        {
                            case X86OperandType.Register:
                                rhs_value = GetRegister(rhs.Register, instr);
                                break;
                            case X86OperandType.Immediate:
                                bool sign_extend = (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0xA9 })) // REX.W + A9 id
                                    || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0xF7 }) && (ModRm.GetReg(details.ModRm) == 0)); // REX.W + F7 /0 id

                                rhs_value = CreateConstValue(sign_extend, rhs.Size, rhs.Immediate);
                                break;
                            case X86OperandType.Memory:
                                var mem_addr = ComputeMemAddr(rhs.Memory, instr);
                                rhs_value = CreateNamedValue(null, new UnknownType(rhs.Size));

                                Add(new Load((NamedValue)rhs_value, mem_addr), mem_addr, addr);
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        var res = CreateNamedValue("test", new UnknownType(TypeInfo.Bit64));
                        Add(new BinaryOperation(BinaryOperation.Operator.And, res, lhs_value, rhs_value), [lhs_value, rhs_value], addr);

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
                                lhs_value = GetRegister(lhs.Register, instr);
                                break;
                            case X86OperandType.Memory:
                                var mem_addr = ComputeMemAddr(lhs.Memory, instr);
                                lhs_value = CreateNamedValue(null, new UnknownType(lhs.Size));

                                Add(new Load((NamedValue)lhs_value, mem_addr), mem_addr, addr);
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        Value rhs_value;
                        switch (rhs.Type)
                        {
                            case X86OperandType.Register:
                                rhs_value = GetRegister(rhs.Register, instr);
                                break;
                            case X86OperandType.Immediate:
                                bool sign_extend = (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x3D })) // REX.W + 3D id
                                    || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && (ModRm.GetReg(details.ModRm) == 7)); // REX.W + 81 /7 id

                                rhs_value = CreateConstValue(sign_extend, rhs.Size, rhs.Immediate);
                                break;
                            case X86OperandType.Memory:
                                var mem_addr = ComputeMemAddr(rhs.Memory, instr);
                                rhs_value = CreateNamedValue(null, new UnknownType(rhs.Size));

                                Add(new Load((NamedValue)rhs_value, mem_addr), mem_addr, addr);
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
                                src_value = GetRegister(src.Register, instr);
                                break;

                            case X86OperandType.Immediate:
                                if (dest.Type == X86OperandType.Immediate)
                                    throw new InvalidEncodingException(instr);

                                bool? signed;
                                if (details.Opcode.SequenceEqual(new byte[] { 0x8C }) && (details.ModRm != 0)) // REX.W + 8C /r, 8C /r
                                    signed = false;
                                else if (details.Opcode.SequenceEqual(new byte[] { 0xC7 }) && (ModRm.GetReg(details.ModRm) == 0)) // REX.W + C7 /0 id
                                    signed = true;
                                else
                                    signed = null;

                                src_value = CreateConstValue(signed, src.Size, src.Immediate);
                                break;

                            case X86OperandType.Memory:
                                src_value = CreateNamedValue(null, new UnknownType(src.Size));
                                var mem_addr = ComputeMemAddr(src.Memory, instr);

                                Add(new Load((NamedValue)src_value, mem_addr), mem_addr, addr);
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        switch (dest.Type)
                        {
                            case X86OperandType.Memory:
                                var mem_addr = ComputeMemAddr(dest.Memory, instr);

                                Add(new Store(mem_addr, src_value), [mem_addr, src_value], addr);
                                break;

                            case X86OperandType.Register:
                                var dest_reg = Registers.GetRegister(dest.Register);
                                var res = CreateNamedValue(dest_reg.ToString(), new UnknownType(src.Size));

                                Add(new Copy(res, src_value), src_value, addr);
                                regs[dest_reg] = src_value;
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        break;
                    }

                case X86InstructionId.X86_INS_CALL:
                    {
                        var (call_target, value_used) = GetOperatorTarget(instr, details.Operands[0]);
                        var (call_regs, defined_regs) = CaptureCallRegisters(addr);

                        Add(new Call(null, call_target, call_regs, defined_regs), value_used, addr);
                        ClobberCallerSaved();
                        break;
                    }
                case X86InstructionId.X86_INS_RET:
                    AddBlock(new Return(), null, addr);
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
                        // TODO: just save register state. Then there is the
                        // SyscallResolver pass.
                        break;
                        //List<Value> args = [];
                        //foreach (var reg in Registers.SyscallCallingConvention)
                        //    args.Add(GetRegister(reg, addr));

                        //var number = GetRegister(Registers.RAX, addr);
                        //var ret = CreateValue("syscall_res", new UnknownType(PointerSize /* RAX/EAX size */));

                        //block.Add((new Syscall(ret, number, args), addr));
                        //regs[Registers.RAX] = ret;
                        //break;
                    }

                case X86InstructionId.X86_INS_LEA:
                    {
                        var src = details.Operands[1]; // source operand
                        var dest = details.Operands[0]; // destination operand

                        if (src.Type != X86OperandType.Memory)
                            throw new InvalidEncodingException(instr);

                        if (dest.Type != X86OperandType.Register)
                            throw new InvalidEncodingException(instr);

                        regs[Registers.GetRegister(dest.Register)] = ComputeMemAddr(src.Memory, instr);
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

        if (!IsBlockEmpty())
            AddBlock(new Unreachable(), null, (SourceInfo)asm[^1].Address);

        return new(function_name, (SourceInfo)asm[0].Address)
        {
            Blocks = blocks,
            Values = values,
        };
    }

    public void ParseBinaryOperator(X86Instruction instr, BinaryOperation.Operator op)
    {
        var addr = (SourceInfo)instr.Address;
        var details = instr.Details;

        var src = instr.Details.Operands[1]; // source operand
        var dest = instr.Details.Operands[0]; // destination operand

        Value src_value;
        switch (src.Type)
        {
            case X86OperandType.Register:
                src_value = GetRegister(src.Register, instr);
                break;
            case X86OperandType.Immediate:
                bool sign_extend = instr.Id switch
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

                src_value = CreateConstValue(sign_extend, src.Size, src.Immediate);
                break;
            case X86OperandType.Memory:
                var mem = ComputeMemAddr(src.Memory, instr);
                src_value = CreateNamedValue(null, new IntType(false, PointerSize));

                Add(new Load((NamedValue)src_value, mem), mem, addr);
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
                    dest_value = GetRegister(dest.Register, instr);
                    var res = CreateNamedValue("arith", type);

                    Add(new BinaryOperation(op, res, dest_value, src_value), [dest_value, src_value], addr);
                    regs[Registers.GetRegister(dest.Register)] = res;
                    break;
                }
            case X86OperandType.Memory:
                {
                    dest_value = CreateNamedValue(null, new IntType(false, dest.Size));
                    var mem = ComputeMemAddr(dest.Memory, instr);

                    var res = CreateNamedValue("arith", type);
                    AddRange(
                        [
                            (new Load((NamedValue)dest_value, mem), [mem]),
                            (new BinaryOperation(op, res, dest_value, src_value), [dest_value, src_value]),
                            (new Store(mem, res), [mem, res]),
                        ],
                        addr
                    );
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
        var addr = (SourceInfo)instr.Address;

        var op = info.Item1;
        var signed = info.Item2;

        var dest = instr.Details.Operands[0];
        if (dest.Type != X86OperandType.Immediate)
            throw new InvalidEncodingException(instr);

        if (last_comparison == null)
            throw new Exception($"0x{addr:X8}: Jcc must be preceded with an instruction that \"produces\" flags");

        var cmp_val = CreateNamedValue("cmp", new BooleanType());
        Add(
            new Comparison(cmp_val, last_comparison.LHS, last_comparison.RHS, op, signed),
            [last_comparison.LHS, last_comparison.RHS],
            last_comparison.Address
        );

        // Capstone (or Capstone.NET) already "convert" the relative immediate into absolute addresses
        var jump_to = CreateConstValue(true, dest.Size, dest.Immediate);
        AddBlock(new CBranch(cmp_val, new TargetAbsolute(jump_to), null, null), [cmp_val, jump_to], addr);
    }
}
