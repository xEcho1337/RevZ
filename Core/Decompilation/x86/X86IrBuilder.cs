using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Gee.External.Capstone.X86;
using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder;
using CapstoneX86Register = Gee.External.Capstone.X86.X86Register;

namespace RevZ.Core.Decompilation.x86;

sealed class InvalidEncodingException : Exception
{
    public InvalidEncodingException(X86Instruction instr)
        : base($"Invalid encoding for instruction {instr.Id}")
    { }

    public InvalidEncodingException(X86MemoryOperandValue mem)
        : base($"Invalid encoding for memory operand {mem}")
    { }
}

public class X86IrBuilder(byte pointerSize, ImmutableArray<CallingConvention>? callConvs = null) : IrBuilder
{
    // TODO: when C# 15 will be released use a union
    private record LastComparison(Value Lhs, Value Rhs, ulong Address);

    public byte PointerSize { get; init; } = pointerSize;
    public ImmutableArray<CallingConvention> CallConvs { get; init; } = callConvs ?? CallingConventions.Conventions;

    private LastComparison? _lastComparison;
    private Value? _lastOverflow;

    public static readonly FrozenDictionary<X86InstructionId, BinaryOperation.Operator> BinaryOperators =
         new Dictionary<X86InstructionId, BinaryOperation.Operator>
        {
            [X86InstructionId.X86_INS_ADD] = BinaryOperation.Operator.Add,
            [X86InstructionId.X86_INS_SUB] = BinaryOperation.Operator.Sub,
            [X86InstructionId.X86_INS_AND] = BinaryOperation.Operator.And,
            [X86InstructionId.X86_INS_OR] = BinaryOperation.Operator.Or,
            [X86InstructionId.X86_INS_XOR] = BinaryOperation.Operator.Xor,

            [X86InstructionId.X86_INS_IMUL] = BinaryOperation.Operator.Mul,

            [X86InstructionId.X86_INS_SAL] = BinaryOperation.Operator.LShift,
            [X86InstructionId.X86_INS_SHL] = BinaryOperation.Operator.LShift,
            [X86InstructionId.X86_INS_SHR] = BinaryOperation.Operator.RShiftLogical,
            [X86InstructionId.X86_INS_SAR] = BinaryOperation.Operator.RShift,
        }.ToFrozenDictionary();

    // JCXZ, JECXZ and JRCXZ are not included.
    public static readonly FrozenDictionary<X86InstructionId, (Comparison.Operand, bool)> JccInfo =
        new Dictionary<X86InstructionId, (Comparison.Operand, bool)>
        {
            [X86InstructionId.X86_INS_JE] = (Comparison.Operand.Equal, false),

            [X86InstructionId.X86_INS_JG] = (Comparison.Operand.Greater, true),
            [X86InstructionId.X86_INS_JGE] = (Comparison.Operand.GreaterEqual, true),

            [X86InstructionId.X86_INS_JL] = (Comparison.Operand.Less, true),
            [X86InstructionId.X86_INS_JLE] = (Comparison.Operand.LessEqual, true),

            [X86InstructionId.X86_INS_JNE] = (Comparison.Operand.NotEqual, false),

            // TODO: JNO, JNP, JNS

            // TODO: JO, JP

            [X86InstructionId.X86_INS_JS] = (Comparison.Operand.Less, true),

            [X86InstructionId.X86_INS_JA] = (Comparison.Operand.Greater, false),
            [X86InstructionId.X86_INS_JAE] = (Comparison.Operand.GreaterEqual, false),

            [X86InstructionId.X86_INS_JB] = (Comparison.Operand.Less, false),
            [X86InstructionId.X86_INS_JBE] = (Comparison.Operand.LessEqual, false),

            // TODO: JC
        }.ToFrozenDictionary();

    private void CreateComparison(Value lhs, Value? rhs, ulong address)
    {
        _lastComparison = new LastComparison(lhs, rhs ?? CreateConstValue(null, TypeInfo.Bit8, 0), address);
    }

    private static bool TryGetConst(Value value, out long result)
    {
        if (value is Const constant)
        {
            result = constant.Immediate;
            return true;
        }

        result = 0;
        return false;
    }

    private Value UnknownRegister(Register register)
        => CreateInitialRegisterValue(register with { Size = TypeInfo.Bit64, Offset = 0 }, new UnknownType(TypeInfo.Bit64));

    private void SetConditionCode(X86Instruction instr, X86InstructionId id, Register destination)
    {
        Value result;
        if (id == X86InstructionId.X86_INS_SETO && _lastOverflow is { } overflow)
        {
            result = overflow;
        }
        else if (_lastComparison is { } comparison
                 && TryGetConst(comparison.Lhs, out var lhs)
                 && TryGetConst(comparison.Rhs, out var rhs))
        {
            var equal = lhs == rhs;
            var condition = id switch
            {
                X86InstructionId.X86_INS_SETE or X86InstructionId.X86_INS_CMOVE => equal,
                X86InstructionId.X86_INS_SETNE or X86InstructionId.X86_INS_CMOVNE => !equal,
                _ => (bool?)null
            };
            result = condition.HasValue
                ? CreateConstValue(false, TypeInfo.Bit8, condition.Value ? 1 : 0)
                : UnknownRegister(destination);
        }
        else
        {
            result = UnknownRegister(destination);
        }

        WriteRegister(destination, result, (ulong)instr.Address);
        _lastComparison = null;
        _lastOverflow = null;
    }

    private void ParseImul(X86Instruction instr)
    {
        var operands = instr.Details.Operands;
        if (operands.Length == 3
            && operands[0].Type == X86OperandType.Register
            && operands[1].Type == X86OperandType.Register
            && operands[2].Type == X86OperandType.Immediate)
        {
            var dest = Registers.GetRegister(operands[0].Register);
            var lhs = GetRegister(operands[1].Register, instr);
            var rhs = CreateConstValue(true, operands[2].Size, operands[2].Immediate);
            var result = CreateNamedValue("imul", new IntType(true, operands[0].Size));
            Add(new BinaryOperation(BinaryOperation.Operator.Mul, result, lhs, rhs), [lhs, rhs], (ulong)instr.Address);
            WriteRegister(dest, result, (ulong)instr.Address);
            CreateComparison(result, null, (ulong)instr.Address);
            return;
        }

        ParseBinaryOperator(instr, BinaryOperation.Operator.Mul, false);
    }

    private void ParseMul(X86Instruction instr, bool signed)
    {
        var operand = instr.Details.Operands[0];
        var source = operand.Type switch
        {
            X86OperandType.Register => GetRegister(operand.Register, instr),
            X86OperandType.Immediate => CreateConstValue(signed, operand.Size, operand.Immediate),
            X86OperandType.Memory => LoadOperand(operand, instr),
            _ => throw new InvalidEncodingException(instr)
        };
        var rax = GetRegister(Registers.RAX with { Size = operand.Size }, (ulong)instr.Address);
        var low = CreateNamedValue("mul", new IntType(signed, operand.Size));
        Add(new BinaryOperation(BinaryOperation.Operator.Mul, low, rax, source), [rax, source], (ulong)instr.Address);
        WriteRegister(Registers.RAX with { Size = operand.Size }, low, (ulong)instr.Address);
        _lastOverflow = TryGetConst(rax, out var lhs) && TryGetConst(source, out var rhs)
            ? CreateConstValue(false, TypeInfo.Bit8, OverflowHigh(lhs, rhs, operand.Size, signed) ? 1 : 0)
            : UnknownRegister(Registers.RAX);
        WriteRegister(Registers.RDX with { Size = operand.Size }, UnknownRegister(Registers.RDX), (ulong)instr.Address);
        _lastComparison = null;
    }

    private void ParseDiv(X86Instruction instr, bool signed)
    {
        var operand = instr.Details.Operands[0];
        var source = operand.Type switch
        {
            X86OperandType.Register => GetRegister(operand.Register, instr),
            X86OperandType.Memory => LoadOperand(operand, instr),
            _ => throw new InvalidEncodingException(instr)
        };
        var width = operand.Size;
        var eax = GetRegister(Registers.RAX with { Size = width }, (ulong)instr.Address);
        var edx = GetRegister(Registers.RDX with { Size = width }, (ulong)instr.Address);
        if (TryGetConst(eax, out var low) && TryGetConst(edx, out var high) && TryGetConst(source, out var divisor) && divisor != 0)
        {
            var bits = width * 8;
            var numerator = (new BigInteger(unchecked((ulong)high)) << bits) | new BigInteger(unchecked((ulong)low));
            if (signed)
            {
                var sign = BigInteger.One << (bits * 2 - 1);
                if ((numerator & sign) != 0) numerator -= BigInteger.One << (bits * 2);
            }
            var divisorBig = signed ? new BigInteger(divisor) : new BigInteger(unchecked((ulong)divisor));
            var quotient = numerator / divisorBig;
            var remainder = numerator % divisorBig;
            WriteRegister(Registers.RAX with { Size = width }, CreateConstValue(signed, width, (long)quotient), (ulong)instr.Address);
            WriteRegister(Registers.RDX with { Size = width }, CreateConstValue(signed, width, (long)remainder), (ulong)instr.Address);
        }
        else
        {
            WriteRegister(Registers.RAX with { Size = width }, UnknownRegister(Registers.RAX), (ulong)instr.Address);
            WriteRegister(Registers.RDX with { Size = width }, UnknownRegister(Registers.RDX), (ulong)instr.Address);
        }

        _lastComparison = null;
        _lastOverflow = null;
    }

    private Value LoadOperand(X86Operand operand, X86Instruction instr)
    {
        var address = ComputeMemAddr(operand.Memory, instr);
        var value = CreateNamedValue("load", new UnknownType(operand.Size));
        Add(new Load(value, address), address, (ulong)instr.Address);
        return value;
    }

    private static bool OverflowHigh(long lhs, long rhs, byte size, bool signed)
    {
        var bits = size * 8;
        if (!signed)
            return (new BigInteger(unchecked((ulong)lhs)) * new BigInteger(unchecked((ulong)rhs))) >= (BigInteger.One << bits);

        var product = new BigInteger(lhs) * new BigInteger(rhs);
        var min = -(BigInteger.One << (bits - 1));
        var max = (BigInteger.One << (bits - 1)) - 1;
        return product < min || product > max;
    }

    private Value GetRegister(CapstoneX86Register csReg, X86Instruction instr)
    {
        if (csReg.Id == X86RegisterId.X86_REG_RIP)
            return CreateConstValue(false, TypeInfo.Bit64, instr.Address + instr.Bytes.Length);

        return GetRegister(Registers.GetRegister(csReg), (ulong)instr.Address);
    }

    public Value ComputeMemAddr(X86MemoryOperandValue mem, X86Instruction instr)
    {
        if ((mem.Base != null && mem.Base.Id == X86RegisterId.Invalid) ||
                (mem.Index != null && mem.Index.Id == X86RegisterId.Invalid) ||
                (mem.Segment != null && mem.Segment.Id == X86RegisterId.Invalid))
        {
            throw new Exception("invalid encoding of memory address");
        }

        var addr = (ulong)instr.Address;

        // Keep RIP-relative operands as an absolute constant.
        if (mem.Base is { Id: X86RegisterId.X86_REG_RIP })
        {
            var target = unchecked((long)((ulong)instr.Address + (ulong)instr.Bytes.Length + (ulong)mem.Displacement));
            return CreateConstValue(false, PointerSize, target);
        }

        if (mem is { Segment: not null, Base: null, Index: null })
        {
            var segment = Registers.GetRegisterInfo(mem.Segment).Item1;
            return new SegmentMemoryAddress(
                segment,
                mem.Displacement,
                new PointerType(new IntType(false, PointerSize), PointerSize));
        }

        if (mem.Base == null && mem.Index == null)
            return CreateConstValue(true, PointerSize, mem.Displacement);

        Value[] values = new Value[4];
        byte idx = 0;

        if (mem.Base != null)
            values[idx++] = GetRegister(mem.Base, instr);

        if (mem.Index != null)
        {
            var index = GetRegister(mem.Index, instr);

            if (mem.Scale == 1)
            {
                values[idx++] = index;
            }
            else
            {
                var shift = CreateConstValue(true, TypeInfo.Bit8, mem.Scale);
                values[idx] = CreateNamedValue("mul_mem", new IntType(false, PointerSize));
                Add(new BinaryOperation(BinaryOperation.Operator.Mul, (NamedValue)values[idx++], index, shift), [index, shift], addr);
            }
        }

        if (mem.Displacement != 0)
            values[idx++] = CreateConstValue(true, PointerSize, mem.Displacement);

        TypeInfo retType = new PointerType(new IntType(false, PointerSize), PointerSize);
        switch (idx)
        {
            case 1:
                {
                    var ret = CreateNamedValue("mem", retType);
                    Add(new Copy(ret, values[0]), values[0], addr);

                    return ret;
                }
            case 2:
                {
                    var ret = CreateNamedValue("mem", retType);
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

                    var ret = CreateNamedValue("mem", retType);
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

                    var ret = CreateNamedValue("mem", retType);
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

    private (FrozenDictionary<Register, Value>, FrozenSet<Register>) CaptureCallRegisters(ulong address)
    {
        var values = new Dictionary<Register, Value>();
        var defined = new HashSet<Register>();

        foreach (var register in CallConvs.SelectMany(callConv => callConv.Arguments).Distinct())
        {
            var hasValue = Regs.ContainsKey(register)
                || Predecessors.Any(pred => pred.Item2.ContainsKey(register));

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
        // Call results are not modeled yet: treat output registers as clobbered.
        var outputs = CallConvs.Select(callConv => callConv.Output).ToHashSet();

        foreach (var register in CallConvs.SelectMany(callConv => callConv.CallerSaved).Distinct())
        {
            if (!outputs.Contains(register))
                Regs.Remove(register);
        }
    }

    private (OperatorTarget, Value) GetOperatorTarget(X86Instruction instr, X86Operand op)
    {
        OperatorTarget target;
        Value valueUsed;
        switch (op.Type)
        {
            case X86OperandType.Register:
                valueUsed = GetRegister(op.Register, instr);
                target = new TargetRegister(valueUsed);
                break;
            case X86OperandType.Immediate:
                valueUsed = CreateConstValue(true, op.Size, op.Immediate);
                target = new TargetAbsolute((Const)valueUsed);
                break;
            case X86OperandType.Memory:
                valueUsed = ComputeMemAddr(op.Memory, instr);
                target = new TargetMemAddress(valueUsed);
                break;

            default:
                throw new InvalidEncodingException(instr);
        }

        return (target, valueUsed);
    }

    // Function entry, instructions after control flow, and direct jump targets.
    private static HashSet<ulong> CollectLeaders(X86Instruction[] asm)
    {
        HashSet<ulong> leaders = [];
        if (asm.Length == 0)
            return leaders;

        var instructionAddresses = asm.Select(instr => (ulong)instr.Address).ToHashSet();
        leaders.Add((ulong)asm[0].Address);

        for (var i = 0; i < asm.Length; i++)
        {
            var instr = asm[i];
            var isJump = instr.Id == X86InstructionId.X86_INS_JMP || JccInfo.ContainsKey(instr.Id);
            if (!isJump && instr.Id != X86InstructionId.X86_INS_RET)
                continue;

            if (isJump
                && instr.Details.Operands.Length > 0
                && instr.Details.Operands[0].Type == X86OperandType.Immediate)
            {
                var target = unchecked((ulong)instr.Details.Operands[0].Immediate);
                if (instructionAddresses.Contains(target))
                    leaders.Add(target);
            }

            if (i + 1 < asm.Length)
                leaders.Add((ulong)asm[i + 1].Address);
        }

        return leaders;
    }

    public Function Build(string functionName, X86Instruction[] asm)
    {
        var leaders = CollectLeaders(asm);

        foreach (var instr in asm)
        {
            var details = instr.Details;
            var addr = (ulong)instr.Address;

            // Jump targets and the following instruction start a new block.
            if (instr.Id != X86InstructionId.X86_INS_NOP && leaders.Contains((ulong)instr.Address) && ShouldSplitAt(addr))
            {
                var fallThrough = CreateConstValue(false, PointerSize, instr.Address);
                SplitBlock(new TargetAbsolute(fallThrough), fallThrough, addr);
            }

            // NOP padding must not become the entry address of the next block.
            if (instr.Id != X86InstructionId.X86_INS_NOP)
                BeginBlock(addr);

            switch (instr.Id)
            {
                case X86InstructionId.Invalid:
                    throw new Exception("Found an invalid instruction");

                case X86InstructionId.X86_INS_NOP:
                    continue;

                case X86InstructionId.X86_INS_JMP:
                    {
                        var (jmpTarget, valueUsed) = GetOperatorTarget(instr, details.Operands[0]);

                        AddBlock(new Branch(jmpTarget, null), [valueUsed], addr);
                        break;
                    }

                case X86InstructionId.X86_INS_TEST:
                    {
                        var lhs = details.Operands[0];
                        var rhs = details.Operands[1];

                        Value lhsValue;
                        switch (lhs.Type)
                        {
                            case X86OperandType.Register:
                                lhsValue = GetRegister(lhs.Register, instr);
                                break;
                            case X86OperandType.Memory:
                                var memAddr = ComputeMemAddr(lhs.Memory, instr);
                                lhsValue = CreateNamedValue(null, new UnknownType(lhs.Size));

                                Add(new Load((NamedValue)lhsValue, memAddr), memAddr, addr);
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        Value rhsValue;
                        switch (rhs.Type)
                        {
                            case X86OperandType.Register:
                                rhsValue = GetRegister(rhs.Register, instr);
                                break;
                            case X86OperandType.Immediate:
                                bool signExtend = (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0xA9 })) // REX.W + A9 id
                                    || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0xF7 }) && (ModRm.GetReg(details.ModRm) == 0)); // REX.W + F7 /0 id

                                rhsValue = CreateConstValue(signExtend, rhs.Size, rhs.Immediate);
                                break;
                            case X86OperandType.Memory:
                                var memAddr = ComputeMemAddr(rhs.Memory, instr);
                                rhsValue = CreateNamedValue(null, new UnknownType(rhs.Size));

                                Add(new Load((NamedValue)rhsValue, memAddr), memAddr, addr);
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        var res = CreateNamedValue("test", new UnknownType(TypeInfo.Bit64));
                        Add(new BinaryOperation(BinaryOperation.Operator.And, res, lhsValue, rhsValue), [lhsValue, rhsValue], addr);

                        CreateComparison(res, null, addr);
                        break;
                    }
                case X86InstructionId.X86_INS_CMP:
                    {
                        var lhs = details.Operands[0];
                        var rhs = details.Operands[1];

                        Value lhsValue;
                        switch (lhs.Type)
                        {
                            case X86OperandType.Register:
                                lhsValue = GetRegister(lhs.Register, instr);
                                break;
                            case X86OperandType.Memory:
                                var memAddr = ComputeMemAddr(lhs.Memory, instr);
                                lhsValue = CreateNamedValue(null, new UnknownType(lhs.Size));

                                Add(new Load((NamedValue)lhsValue, memAddr), memAddr, addr);
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        Value rhsValue;
                        switch (rhs.Type)
                        {
                            case X86OperandType.Register:
                                rhsValue = GetRegister(rhs.Register, instr);
                                break;
                            case X86OperandType.Immediate:
                                bool signExtend = (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x3D })) // REX.W + 3D id
                                    || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && (ModRm.GetReg(details.ModRm) == 7)); // REX.W + 81 /7 id

                                rhsValue = CreateConstValue(signExtend, rhs.Size, rhs.Immediate);
                                break;
                            case X86OperandType.Memory:
                                var memAddr = ComputeMemAddr(rhs.Memory, instr);
                                rhsValue = CreateNamedValue(null, new UnknownType(rhs.Size));

                                Add(new Load((NamedValue)rhsValue, memAddr), memAddr, addr);
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        CreateComparison(lhsValue, rhsValue, addr);
                        break;
                    }

                // TODO: JCXZ, JECXZ and JRCXZ

                case X86InstructionId.X86_INS_MOVZX:
                case X86InstructionId.X86_INS_MOVSX:
                case X86InstructionId.X86_INS_MOVSXD:
                    ParseMoveExtend(instr, instr.Id != X86InstructionId.X86_INS_MOVZX);
                    break;

                case X86InstructionId.X86_INS_MOV:
                    {
                        var dest = details.Operands[0];
                        var src = details.Operands[1];

                        Value srcValue;
                        switch (src.Type)
                        {
                            case X86OperandType.Register:
                                srcValue = GetRegister(src.Register, instr);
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

                                srcValue = CreateConstValue(signed, src.Size, src.Immediate);
                                break;

                            case X86OperandType.Memory:
                                srcValue = CreateNamedValue(null, new UnknownType(src.Size));
                                var memAddr = ComputeMemAddr(src.Memory, instr);

                                Add(new Load((NamedValue)srcValue, memAddr), memAddr, addr);
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        switch (dest.Type)
                        {
                            case X86OperandType.Memory:
                                var memAddr = ComputeMemAddr(dest.Memory, instr);

                                Add(new Store(memAddr, srcValue), [memAddr, srcValue], addr);
                                break;

                            case X86OperandType.Register:
                                var destReg = Registers.GetRegister(dest.Register);
                                var res = CreateNamedValue(destReg.ToString(), new UnknownType(src.Size));

                                Add(new Copy(res, srcValue), srcValue, addr);
                                WriteRegister(destReg, srcValue, addr);
                                break;

                            default:
                                throw new InvalidEncodingException(instr);
                        }

                        break;
                    }

                case X86InstructionId.X86_INS_CALL:
                    {
                        var (callTarget, valueUsed) = GetOperatorTarget(instr, details.Operands[0]);
                        var (callRegs, definedRegs) = CaptureCallRegisters(addr);

                        var result = CreateNamedValue("call", new UnknownType(PointerSize));
                        Add(new Call(result, callTarget, callRegs, definedRegs), valueUsed, addr);

                        // The call result is saved in RAX
                        WriteRegister(CallConvs[0].Output, result, addr);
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
                        // TODO: save register state and add a SyscallResolver pass.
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

                        WriteRegister(Registers.GetRegister(dest.Register), ComputeMemAddr(src.Memory, instr), (ulong)instr.Address);
                        break;
                    }

                case X86InstructionId.X86_INS_XADD:
                    ParseXadd(instr);
                    break;

                case X86InstructionId.X86_INS_IMUL:
                    ParseImul(instr);
                    break;

                case X86InstructionId.X86_INS_MUL:
                    ParseMul(instr, false);
                    break;

                case X86InstructionId.X86_INS_DIV:
                    ParseDiv(instr, false);
                    break;

                case X86InstructionId.X86_INS_IDIV:
                    ParseDiv(instr, true);
                    break;

                case X86InstructionId.X86_INS_SETO:
                case X86InstructionId.X86_INS_SETNO:
                case X86InstructionId.X86_INS_SETE:
                case X86InstructionId.X86_INS_SETNE:
                    {
                        var destination = details.Operands[0];
                        if (destination.Type != X86OperandType.Register)
                            throw new InvalidEncodingException(instr);
                        SetConditionCode(instr, instr.Id, Registers.GetRegister(destination.Register));
                        break;
                    }

                case X86InstructionId.X86_INS_CMOVE:
                case X86InstructionId.X86_INS_CMOVNE:
                    ParseConditionalMove(instr);
                    break;

                case X86InstructionId.X86_INS_SHLD:
                    ParseShiftDouble(instr);
                    break;

                default:
                    {
                        if (BinaryOperators.TryGetValue(instr.Id, out var op))
                            ParseBinaryOperator(instr, op);
                        else if (JccInfo.TryGetValue(instr.Id, out var jcc))
                            ParseJcc(instr, jcc);
                        else
                            InvalidateUnsupportedInstruction(instr);

                        break;
                    }
            }

        }

        if (!IsBlockEmpty())
            AddBlock(new Unreachable(), null, (ulong)asm[^1].Address);

        return new Function(functionName, (ulong)asm[0].Address)
        {
            Blocks = Blocks,
            Values = Values,
        };
    }

    private void ParseMoveExtend(X86Instruction instr, bool signed)
    {
        var details = instr.Details;
        var source = details.Operands[1];
        var destination = details.Operands[0];
        if (destination.Type != X86OperandType.Register)
            throw new InvalidEncodingException(instr);

        Value sourceValue;
        if (source.Type == X86OperandType.Register)
        {
            sourceValue = GetRegister(source.Register, instr);
        }
        else if (source.Type == X86OperandType.Memory)
        {
            var address = ComputeMemAddr(source.Memory, instr);
            sourceValue = CreateNamedValue(null, new UnknownType(source.Size));
            Add(new Load((NamedValue)sourceValue, address), address, (ulong)instr.Address);
        }
        else
        {
            throw new InvalidEncodingException(instr);
        }

        var destinationRegister = Registers.GetRegister(destination.Register);
        var result = CreateNamedValue(
            destinationRegister.ToString(),
            new IntType(signed, destination.Size));
        Instruction extension = signed
            ? new SignExtend(result, sourceValue, destination.Size)
            : new ZeroExtend(result, sourceValue, destination.Size);
        Add(extension, sourceValue, (ulong)instr.Address);
        WriteRegister(destinationRegister, result, (ulong)instr.Address);
    }

    private void InvalidateUnsupportedInstruction(X86Instruction instr)
    {
        _lastComparison = null;

        foreach (var operand in instr.Details.Operands)
        {
            if (operand.Type != X86OperandType.Register)
                continue;

            var register = Registers.GetRegister(operand.Register);
            WriteRegister(register, UnknownRegister(register), (ulong)instr.Address);
        }

        switch (instr.Id)
        {
            case X86InstructionId.X86_INS_MUL:
            case X86InstructionId.X86_INS_IMUL:
            case X86InstructionId.X86_INS_DIV:
            case X86InstructionId.X86_INS_IDIV:
                WriteRegister(Registers.RAX, UnknownRegister(Registers.RAX), (ulong)instr.Address);
                WriteRegister(Registers.RDX, UnknownRegister(Registers.RDX), (ulong)instr.Address);
                break;
        }
    }

    private void ParseXadd(X86Instruction instr)
    {
        var dest = instr.Details.Operands[0];
        var source = instr.Details.Operands[1];
        if (dest.Type != X86OperandType.Register || source.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var address = (ulong)instr.Address;
        var oldDestination = GetRegister(dest.Register, instr);
        var oldSource = GetRegister(source.Register, instr);

        var destinationResult = CreateNamedValue("xadd", new IntType(null, dest.Size));
        Add(
            new BinaryOperation(BinaryOperation.Operator.Add, destinationResult, oldDestination, oldSource),
            [oldDestination, oldSource],
            address);
        WriteRegister(Registers.GetRegister(dest.Register), destinationResult, address);

        var sourceResult = CreateNamedValue("xadd", new IntType(null, source.Size));
        Add(new Copy(sourceResult, oldDestination), oldDestination, address);
        WriteRegister(Registers.GetRegister(source.Register), sourceResult, address);

        _lastComparison = null;
    }

    private void ParseConditionalMove(X86Instruction instr)
    {
        var destination = instr.Details.Operands[0];
        var source = instr.Details.Operands[1];
        if (destination.Type != X86OperandType.Register)
            throw new InvalidEncodingException(instr);

        var destinationRegister = Registers.GetRegister(destination.Register);
        var oldValue = GetRegister(destinationRegister, (ulong)instr.Address);
        var sourceValue = source.Type switch
        {
            X86OperandType.Register => GetRegister(source.Register, instr),
            X86OperandType.Memory => LoadOperand(source, instr),
            _ => throw new InvalidEncodingException(instr)
        };

        Value selected = UnknownRegister(destinationRegister);
        if (_lastComparison is { } comparison
            && TryGetConst(comparison.Lhs, out var lhs)
            && TryGetConst(comparison.Rhs, out var rhs))
        {
            var take = instr.Id == X86InstructionId.X86_INS_CMOVE ? lhs == rhs : lhs != rhs;
            selected = take ? sourceValue : oldValue;
        }

        WriteRegister(destinationRegister, selected, (ulong)instr.Address);
        _lastComparison = null;
        _lastOverflow = null;
    }

    private void ParseShiftDouble(X86Instruction instr)
    {
        var operands = instr.Details.Operands;
        if (operands.Length != 3
            || operands[0].Type != X86OperandType.Register
            || operands[1].Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var destination = Registers.GetRegister(operands[0].Register);
        var lhs = GetRegister(operands[0].Register, instr);
        var rhs = GetRegister(operands[1].Register, instr);
        var count = operands[2].Type switch
        {
            X86OperandType.Immediate => CreateConstValue(false, operands[2].Size, operands[2].Immediate),
            X86OperandType.Register => GetRegister(operands[2].Register, instr),
            _ => throw new InvalidEncodingException(instr)
        };

        if (TryGetConst(lhs, out var left)
            && TryGetConst(rhs, out var right)
            && TryGetConst(count, out var amount))
        {
            var bits = destination.Size * 8;
            var shift = (int)(amount & (bits - 1));
            var result = shift == 0
                ? left
                : (long)((unchecked((ulong)left) << shift)
                         | (unchecked((ulong)right) >> (bits - shift)));
            WriteRegister(destination, CreateConstValue(false, destination.Size, result), (ulong)instr.Address);
        }
        else
        {
            WriteRegister(destination, UnknownRegister(destination), (ulong)instr.Address);
        }

        _lastComparison = null;
        _lastOverflow = null;
    }

    public void ParseBinaryOperator(X86Instruction instr, BinaryOperation.Operator op, bool createFlags = true)
    {
        var addr = (ulong)instr.Address;
        var details = instr.Details;

        var src = instr.Details.Operands[1]; // source operand
        var dest = instr.Details.Operands[0]; // destination operand
        var selfOperation = dest.Type == X86OperandType.Register
                            && src.Type == X86OperandType.Register
                            && dest.Register.Id == src.Register.Id
                            && op is BinaryOperation.Operator.Xor or BinaryOperation.Operator.Sub;

        Value srcValue;
        switch (src.Type)
        {
            case X86OperandType.Register:
                srcValue = GetRegister(src.Register, instr);
                break;
            case X86OperandType.Immediate:
                bool signExtend = instr.Id switch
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
                    X86InstructionId.X86_INS_SHL => false,
                    X86InstructionId.X86_INS_SHR => false,
                    X86InstructionId.X86_INS_SAR => false,
                    X86InstructionId.X86_INS_IMUL => false,

                    _ => throw new NotImplementedException("sign-extend check for " + instr.Id),
                };

                srcValue = CreateConstValue(signExtend, src.Size, src.Immediate);
                break;
            case X86OperandType.Memory:
                var mem = ComputeMemAddr(src.Memory, instr);
                srcValue = CreateNamedValue(null, new IntType(false, PointerSize));

                Add(new Load((NamedValue)srcValue, mem), mem, addr);
                break;

            default:
                throw new InvalidEncodingException(instr);
        }


        IntType type = new(src.Type == X86OperandType.Immediate, dest.Size);
        Value destValue;
        NamedValue resultValue;
        Value? flagResult = null;
        switch (dest.Type)
        {
            case X86OperandType.Register:
                {
                    destValue = selfOperation ? srcValue : GetRegister(dest.Register, instr);
                    resultValue = CreateNamedValue("arith", type);

                    Value produced = resultValue;

                    if (selfOperation)
                        produced = CreateConstValue(false, dest.Size, 0);
                    else
                        Add(new BinaryOperation(op, resultValue, destValue, srcValue), [destValue, srcValue], addr);

                    WriteRegister(Registers.GetRegister(dest.Register), produced, addr);

                    flagResult = produced;
                    resultValue = produced as NamedValue ?? resultValue;
                    break;
                }
            case X86OperandType.Memory:
                {
                    destValue = CreateNamedValue(null, new IntType(false, dest.Size));
                    var mem = ComputeMemAddr(dest.Memory, instr);

                    resultValue = CreateNamedValue("arith", type);
                    AddRange(
                        [
                            (new Load((NamedValue)destValue, mem), [mem]),
                            (new BinaryOperation(op, resultValue, destValue, srcValue), [destValue, srcValue]),
                            (new Store(mem, resultValue), [mem, resultValue]),
                        ],
                        addr
                    );
                    break;
                }

            default:
                throw new InvalidEncodingException(instr);
        }

        if (!createFlags)
        {
            _lastComparison = null;
            _lastOverflow = null;
            return;
        }

        switch (instr.Id)
        {
            case X86InstructionId.X86_INS_ADD:
            case X86InstructionId.X86_INS_SUB:
            case X86InstructionId.X86_INS_SAL:
            case X86InstructionId.X86_INS_SAR:
            case X86InstructionId.X86_INS_SHL:
            case X86InstructionId.X86_INS_SHR:
                CreateComparison(
                    flagResult ?? resultValue,
                    CreateConstValue(false, dest.Size, 0),
                    addr);
                break;
            case X86InstructionId.X86_INS_AND:
            case X86InstructionId.X86_INS_OR:
            case X86InstructionId.X86_INS_XOR:
                CreateComparison(
                    flagResult ?? resultValue,
                    CreateConstValue(null, dest.Size, 0),
                    addr);
                break;
            default:
                throw new NotSupportedException($"Comparison flags for {instr.Id} are not implemented.");
        }
    }

    public void ParseJcc(X86Instruction instr, (Comparison.Operand, bool) info)
    {
        var addr = (ulong)instr.Address;

        var op = info.Item1;
        var signed = info.Item2;

        var dest = instr.Details.Operands[0];
        if (dest.Type != X86OperandType.Immediate)
            throw new InvalidEncodingException(instr);

        if (_lastComparison == null)
        {
            // Unmodeled flag producers still leave a conditional edge. Preserve both
            // paths instead of inventing an unconditional branch.
            var fallbackJump = CreateConstValue(true, dest.Size, dest.Immediate);
            var condition = CreateNamedValue("flag", new BooleanType());
            AddBlock(new CBranch(condition, new TargetAbsolute(fallbackJump), null, null), [condition, fallbackJump], addr);
            return;
        }

        var cmpVal = CreateNamedValue("cmp", new BooleanType());
        Add(
            new Comparison(cmpVal, _lastComparison.Lhs, _lastComparison.Rhs, op, signed),
            [_lastComparison.Lhs, _lastComparison.Rhs],
            _lastComparison.Address
        );

        var jumpTo = CreateConstValue(true, dest.Size, dest.Immediate);
        AddBlock(new CBranch(cmpVal, new TargetAbsolute(jumpTo), null, null), [cmpVal, jumpTo], addr);
    }
}
