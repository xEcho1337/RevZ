using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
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
    
    public static readonly FrozenDictionary<X86InstructionId, BinaryOperation.Operator> BinaryOperators =
         new Dictionary<X86InstructionId, BinaryOperation.Operator>
        {
            [X86InstructionId.X86_INS_ADD] = BinaryOperation.Operator.Add,
            [X86InstructionId.X86_INS_SUB] = BinaryOperation.Operator.Sub,
            [X86InstructionId.X86_INS_AND] = BinaryOperation.Operator.And,
            [X86InstructionId.X86_INS_OR] = BinaryOperation.Operator.Or,
            [X86InstructionId.X86_INS_XOR] = BinaryOperation.Operator.Xor,

            [X86InstructionId.X86_INS_SAL] = BinaryOperation.Operator.LShift,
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
            // Capstone exposes the SIB scale as a multiplier (1, 2, 4 or 8),
            // while the IR shift operation expects the logarithm of that
            // multiplier.  A scale of one is the common unscaled-index case.
            var scale = mem.Scale switch
            {
                1 => 0,
                2 => 1,
                4 => 2,
                8 => 3,
                _ => throw new InvalidEncodingException(mem),
            };

            if (scale == 0)
            {
                values[idx++] = index;
            }
            else
            {
                var shift = CreateConstValue(false, TypeInfo.Bit8, scale);
                values[idx] = CreateNamedValue("lshift_mem", new IntType(false, PointerSize));
                Add(new BinaryOperation(BinaryOperation.Operator.LShift, (NamedValue)values[idx++], index, shift), [index, shift], addr);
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
                                SetRegister(destReg, srcValue);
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
                        SetRegister(CallConvs[0].Output, result);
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

                        SetRegister(Registers.GetRegister(dest.Register), ComputeMemAddr(src.Memory, instr));
                        break;
                    }

                case X86InstructionId.X86_INS_XADD:
                    ParseXadd(instr);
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
        SetRegister(destinationRegister, result);
    }

    private void InvalidateUnsupportedInstruction(X86Instruction instr)
    {
        _lastComparison = null;

        foreach (var operand in instr.Details.Operands)
        {
            if (operand.Type != X86OperandType.Register)
                continue;

            var register = Registers.GetRegister(operand.Register);
            SetRegister(register, CreateNamedValue(null, new UnknownType(register.Size)));
        }

        switch (instr.Id)
        {
            case X86InstructionId.X86_INS_MUL:
            case X86InstructionId.X86_INS_IMUL:
            case X86InstructionId.X86_INS_DIV:
            case X86InstructionId.X86_INS_IDIV:
                SetRegister(Registers.RAX, CreateNamedValue(null, new UnknownType(Registers.RAX.Size)));
                SetRegister(Registers.RDX, CreateNamedValue(null, new UnknownType(Registers.RDX.Size)));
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
        SetRegister(Registers.GetRegister(dest.Register), destinationResult);

        var sourceResult = CreateNamedValue("xadd", new IntType(null, source.Size));
        Add(new Copy(sourceResult, oldDestination), oldDestination, address);
        SetRegister(Registers.GetRegister(source.Register), sourceResult);

        _lastComparison = null;
    }

    public void ParseBinaryOperator(X86Instruction instr, BinaryOperation.Operator op)
    {
        var addr = (ulong)instr.Address;
        var details = instr.Details;

        var src = instr.Details.Operands[1]; // source operand
        var dest = instr.Details.Operands[0]; // destination operand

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
                    X86InstructionId.X86_INS_SAR => false,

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
        switch (dest.Type)
        {
            case X86OperandType.Register:
                {
                    destValue = GetRegister(dest.Register, instr);
                    resultValue = CreateNamedValue("arith", type);

                    Add(new BinaryOperation(op, resultValue, destValue, srcValue), [destValue, srcValue], addr);
                    SetRegister(Registers.GetRegister(dest.Register), resultValue);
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

        switch (instr.Id)
        {
            case X86InstructionId.X86_INS_ADD:
            case X86InstructionId.X86_INS_SUB:
            case X86InstructionId.X86_INS_SAL:
            case X86InstructionId.X86_INS_SAR:
                CreateComparison(destValue, srcValue, addr);
                break;
            case X86InstructionId.X86_INS_AND:
            case X86InstructionId.X86_INS_OR:
            case X86InstructionId.X86_INS_XOR:
                CreateComparison(
                    resultValue,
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
            // Unmodeled flag producers: keep control flow as an unconditional branch.
            var (fallbackTarget, fallbackValue) = GetOperatorTarget(instr, dest);
            AddBlock(new Branch(fallbackTarget, null), [fallbackValue], addr);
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
