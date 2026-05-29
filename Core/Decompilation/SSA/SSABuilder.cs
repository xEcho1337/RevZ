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

sealed class InvalidEncodingException : Exception
{
    public InvalidEncodingException(X86Instruction instr)
        : base($"Invalid encoding for instruction {instr.Id}")
    { }

    public InvalidEncodingException(X86MemoryOperandValue mem)
        : base($"Invalid encoding for memory operand {mem}")
    { }
}

sealed class Rex
{
    public static bool W(byte rex) => (rex & (1 << 3)) != 0;
}

sealed class ModRm
{
    public static byte GetReg(byte mod_rm) => (byte)((mod_rm >> 3) & 0b111);
}

public class SSABuilder(byte PointerSize)
{
    // TODO: when C# 15 will be released use a union
    public record LastComparison(Value LHS, Value RHS, SourceInfo Address);

    public class FreezedBlockState(FrozenDictionary<Registers.X86Register, Value> _regs, LastComparison? _last_comparison)
    {
        public FrozenDictionary<Registers.X86Register, Value> Regs => _regs;
        public LastComparison? LastCmp => _last_comparison;
    }
    sealed class BlockState()
    {
        public Dictionary<Registers.X86Register, Value> Regs = [];
        public LastComparison? LastComparison;

        public FreezedBlockState Freeze()
            => new(Regs.ToFrozenDictionary(), LastComparison);
    }

    public byte PointerSize { get; init; } = PointerSize;
    private readonly List<BasicBlock> blocks = [];

    // Current block
    private List<(Instruction, SourceInfo)> block = [];

    private BlockState state = new();

    private readonly string generic_name = "x";
    // Dictionary<variable name, variable number>
    private Dictionary<string, uint> vars = [];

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

    private void AddBlock((Instruction, SourceInfo) terminator)
    {
        blocks.Add(new(block, terminator));
        vars = [];
        block = [];
    }

    private Value CreateValue(string name, TypeInfo typeInfo)
    {
        if (vars.TryGetValue(name, out var version))
        {
            return new(name, version++, typeInfo);
        }
        else
        {
            vars[name] = 1;
            return new(name, 0, typeInfo);
        }
    }

    private Value GetRegister(Registers.X86Register reg, SourceInfo address)
    {
        if (state.Regs.TryGetValue(reg, out var v))
            return v;

        Value val = CreateValue(Registers.ToString(reg), new UnknownType(Registers.GetSize(reg)));
        block.Add((new Input(val, reg), address));

        state.Regs[reg] = val;
        return val;
    }

    private Value GetRegister(CapstoneX86Register cs_reg, SourceInfo address)
    {
        var reg = Registers.GetRegister(cs_reg);
        return GetRegister(reg, address);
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
            values[idx++] = GetRegister(mem.Segment, address);

        if (mem.Base != null)
            values[idx++] = GetRegister(mem.Base, address);

        if (mem.Index != null)
        {
            Value index = GetRegister(mem.Index, address);
            Value scale = CreateValue("scale_mem", new IntType(false, PointerSize));

            values[idx] = CreateValue("lshift_mem", new IntType(false, PointerSize));
            block.Add((new BinaryOperation(BinaryOperation.Operator.LShift, values[idx++], index, scale), address));
        }

        if (mem.Displacement != 0)
        {
            values[idx] = CreateValue("disp_mem", new IntType(true, PointerSize));
            block.Add((new Const(values[idx++], mem.Displacement), address));
        }

        TypeInfo ret_type = new PointerType(new IntType(false, PointerSize));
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

                        OperatorTarget jmp_target;
                        switch (op.Type)
                        {
                            case X86OperandType.Register:
                                jmp_target = new TargetRegister(GetRegister(op.Register, addr));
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
                                lhs_value = GetRegister(lhs.Register, addr);
                                break;
                            case X86OperandType.Memory:
                                var mem_addr = ComputeMemAddr(lhs.Memory, addr);
                                lhs_value = CreateValue(generic_name, new UnknownType(lhs.Size));

                                block.Add((new Load(lhs_value, mem_addr), addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        Value rhs_value;
                        switch (rhs.Type)
                        {
                            case X86OperandType.Register:
                                rhs_value = GetRegister(rhs.Register, addr);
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
                                rhs_value = CreateValue(generic_name, new UnknownType(rhs.Size));

                                block.Add((new Load(rhs_value, mem_addr), addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        Value zero = CreateValue("imm", new UnknownType(TypeInfo.Bit8 /* why not? */));
                        block.Add((new Const(zero, 0), addr));

                        Value res = CreateValue("test", new UnknownType(TypeInfo.Bit32 /* EFLAGS size */));
                        state.LastComparison = new(res, zero, addr);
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
                                lhs_value = GetRegister(lhs.Register, addr);
                                break;
                            case X86OperandType.Memory:
                                var mem_addr = ComputeMemAddr(lhs.Memory, addr);
                                lhs_value = CreateValue(generic_name, new UnknownType(lhs.Size));

                                block.Add((new Load(lhs_value, mem_addr), addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        Value rhs_value;
                        switch (rhs.Type)
                        {
                            case X86OperandType.Register:
                                rhs_value = GetRegister(rhs.Register, addr);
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
                                rhs_value = CreateValue(generic_name, new UnknownType(rhs.Size));

                                block.Add((new Load(rhs_value, mem_addr), addr));
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        state.LastComparison = new(lhs_value, rhs_value, addr);
                        break;
                    }

                // TODO: JCXZ, JECXZ and JRCXZ

                case X86InstructionId.X86_INS_MOV:
                    {
                        //ParseMov(instr);

                        var dest = details.Operands[0];
                        var src = details.Operands[1];

                        Value src_value;
                        switch (src.Type)
                        {
                            case X86OperandType.Register:
                                src_value = GetRegister(src.Register, addr);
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
                                src_value = CreateValue(generic_name, new UnknownType(src.Size));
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
                                state.Regs[dest_reg] = src_value;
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
                                call_target = new TargetRegister(GetRegister(op.Register, addr));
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

                        block.Add((new Call(null, call_target, state.Freeze()), addr));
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
                            args.Add(GetRegister(reg, addr));

                        var number = GetRegister(Registers.X86Register.RAX, addr);
                        Value ret = CreateValue("syscall_res", new UnknownType(PointerSize /* RAX/EAX size */));

                        block.Add((new Syscall(ret, number, args), addr));
                        state.Regs[Registers.X86Register.RAX] = ret;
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

                        state.Regs[Registers.GetRegister(dest.Register)] = ComputeMemAddr(src.Memory, addr);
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

        vars = [];
        state = new();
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

                    _ => throw new NotImplementedException("sign-extend check for " + instr.Id),
                };

                if (sign_extends)
                    src_value = SignExtendImmediate(src.Immediate, src.Size, dest.Size, addr);
                else
                    src_value = ParseImmediate(src.Immediate, false, src.Size, addr);

                break;
            case X86OperandType.Memory:
                var mem = ComputeMemAddr(src.Memory, addr);
                src_value = CreateValue(generic_name, new IntType(false, PointerSize));

                block.Add((new Load(src_value, mem), addr));
                break;

            default:
                throw new InvalidEncodingException(instr);
        }


        IntType type = new(src.Type == X86OperandType.Immediate, dest.Size);
        switch (dest.Type)
        {
            case X86OperandType.Register:
                {
                    Value reg = GetRegister(dest.Register, addr);
                    Value res = CreateValue("arith", type);

                    block.Add((new BinaryOperation(op, res, reg, src_value), addr));
                    state.Regs[Registers.GetRegister(dest.Register)] = res;
                    break;
                }
            case X86OperandType.Memory:
                {
                    Value load_val = CreateValue(generic_name, new IntType(false, dest.Size));
                    Value mem = ComputeMemAddr(dest.Memory, addr);

                    Value res = CreateValue("arith", type);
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

    public void ParseJcc(X86Instruction instr, (Comparison.Operand, bool) info)
    {
        var addr = (nuint)instr.Address;

        var op = info.Item1;
        var signed = info.Item2;

        var dest = instr.Details.Operands[0];
        if (dest.Type != X86OperandType.Immediate)
            throw new InvalidEncodingException(instr);

        if (state.LastComparison == null)
            throw new Exception("A Jcc must be preceded with a cmp or a test");

        Value cmp_val = CreateValue("cmp", new BooleanType());
        block.Add((
            new Comparison(cmp_val, state.LastComparison.LHS, state.LastComparison.RHS, op, signed),
            state.LastComparison.Address
        ));
        AddBlock((new CBranch(cmp_val, new TargetRelative(ParseImmediate(dest.Immediate, true, dest.Size, addr)), null, null), addr));
    }

    /*public static Instruction ParseMov(X86Instruction instr, bool zero_extend)
    {

    }*/
}
