using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Gee.External.Capstone.X86;
using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder;

namespace RevZ.Core.Decompilation.x86;

internal sealed class InvalidEncodingException : Exception
{
    public InvalidEncodingException(X86Instruction instr)
        : base($"Invalid encoding for instruction {instr.Id}")
    { }

    public InvalidEncodingException(X86MemoryOperandValue mem)
        : base($"Invalid encoding for memory operand {mem}")
    { }
}

public partial class X86IrBuilder(
    byte pointerSize,
    ImmutableArray<CallingConvention>? callConvs = null,
    X86CpuProfile cpuProfile = X86CpuProfile.RyzenZen4,
    IReadOnlySet<ulong>? noReturnTargets = null,
    bool hasReturnAddress = true) : IrBuilder
{
    public byte PointerSize { get; init; } = pointerSize;

    public X86CpuProfile CpuProfile { get; init; } = cpuProfile;

    private IReadOnlySet<ulong> NoReturnTargets { get; } = noReturnTargets ?? new HashSet<ulong>();

    private bool UsesRyzenSemantics => CpuProfile == X86CpuProfile.RyzenZen4;

    private PointerType AddressType
        => new(new IntType(false, PointerSize), PointerSize);

    public ImmutableArray<CallingConvention> CallConvs { get; init; } = callConvs ?? CallingConventions.Conventions;

    public Function Build(string functionName, X86Instruction[] asm)
    {
        var leaders = CollectLeaders(asm);
        ConfigureRegisterControlFlow(CollectPredecessors(asm, leaders));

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

                case X86InstructionId.X86_INS_PUSH:
                    ParsePush(instr);
                    break;

                case X86InstructionId.X86_INS_POP:
                    ParsePop(instr);
                    break;

                case X86InstructionId.X86_INS_LEAVE:
                    WriteRegister(StackRegister, GetRegister(FrameRegister, addr), addr);
                    PopRegister(FrameRegister, PointerSize, addr);
                    break;

                case X86InstructionId.X86_INS_ENTER:
                    ParseEnter(instr);
                    break;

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
                        _lastCarry = TryGetConst(lhsValue, out var compareLhs)
                                     && TryGetConst(rhsValue, out var compareRhs)
                            ? CreateConstValue(false, TypeInfo.Bit8,
                                UnsignedLess(compareLhs, compareRhs, lhs.Size) ? 1 : 0)
                            : null;
                        break;
                    }

                // TODO: JCXZ, JECXZ and JRCXZ

                case X86InstructionId.X86_INS_MOVZX:
                case X86InstructionId.X86_INS_MOVSX:
                case X86InstructionId.X86_INS_MOVSXD:
                    ParseMoveExtend(instr, instr.Id != X86InstructionId.X86_INS_MOVZX);
                    break;

                case X86InstructionId.X86_INS_MOVABS:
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
                        var noReturn = IsNoReturnTarget(callTarget);

                        var result = noReturn
                            ? null
                            : CreateNamedValue("call", new UnknownType(PointerSize));
                        Add(new Call(result, callTarget, callRegs, definedRegs), valueUsed, addr);

                        if (noReturn)
                        {
                            AddBlock(new Unreachable(), null, addr);
                            break;
                        }

                        // The call result is saved in RAX
                        WriteRegister(CallConvs[0].Output, result!, addr);
                        ClobberCallerSaved();
                        break;
                    }
                case X86InstructionId.X86_INS_RET:
                    var returnValue = GetRegister(Registers.RAX, (ulong)instr.Address);
                    AddBlock(new Return(returnValue), null, (ulong)instr.Address);
                    break;

                case X86InstructionId.X86_INS_INC:
                    {
                        var destination = details.Operands[0];
                        var one = CreateConstValue(false, destination.Size, 1);
                        // Keep the addition wide until the result is explicitly truncated.
                        ParseBinaryOperation(instr, one, BinaryOperation.Operator.Add,
                            new IntType(false, TypeInfo.Bit64), false);
                        break;
                    }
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
                        var is64Bit = PointerSize == 8;
                        var number = GetRegister(Registers.RAX, addr);

                        // TODO: use CallingConventions
                        // Linux x64 syscalls pass argument 4 in R10 instead of RCX.
                        Register[] arguments = is64Bit
                            ? [Registers.RDI, Registers.RSI, Registers.RDX, Registers.R10, Registers.R8, Registers.R9]
                            : [Registers.RBX, Registers.RCX, Registers.RDX, Registers.RSI, Registers.RDI, Registers.RBP];

                        var count = is64Bit && number is Const { Immediate: >= 0 } syscallNumber
                            && syscallNumber.Immediate < Data.SyscallTable.syscalls.Length
                            && Data.SyscallTable.syscalls[syscallNumber.Immediate] is { } info
                            ? info.NumberOfParams : arguments.Length;

                        var operands = new[] { number }.Concat(arguments.Take(count)
                            .Select(register => GetRegister(register with { Size = PointerSize }, addr))).ToArray();

                        // Linux syscall errors are returned as negative errno values.
                        var result = CreateNamedValue("syscall", new IntType(true, PointerSize));
                        Add(new Syscall(result, operands), operands, addr);
                        WriteRegister(Registers.RAX with { Size = PointerSize }, result, addr);

                        // x64 SYSCALL overwrites RCX with the return RIP and R11 with RFLAGS.
                        if (is64Bit)
                        {
                            WriteRegister(Registers.RCX, UnknownRegister(Registers.RCX), addr);
                            WriteRegister(Registers.R11, UnknownRegister(Registers.R11), addr);
                        }

                        _lastComparison = null;
                        _lastOverflow = null;
                        _lastCarry = null;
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

                case X86InstructionId.X86_INS_CMPXCHG:
                    ParseCmpxchg(instr);
                    break;

                case X86InstructionId.X86_INS_SBB:
                    ParseSbb(instr);
                    break;

                case X86InstructionId.X86_INS_ROR:
                    ParseRotate(instr);
                    break;

                case X86InstructionId.X86_INS_RCL:
                    ParseRotateThroughCarry(instr);
                    break;

                case X86InstructionId.X86_INS_LZCNT:
                    ParseLzcnt(instr);
                    break;

                case X86InstructionId.X86_INS_NEG:
                    ParseUnaryConstant(instr, value => unchecked(-value));
                    break;

                case X86InstructionId.X86_INS_NOT:
                    ParseUnaryConstant(instr, value => unchecked(~value));
                    break;

                case X86InstructionId.X86_INS_STC:
                    _lastCarry = CreateConstValue(false, TypeInfo.Bit8, 1);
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
                case X86InstructionId.X86_INS_SETNP:
                case X86InstructionId.X86_INS_SETL:
                case X86InstructionId.X86_INS_SETLE:
                case X86InstructionId.X86_INS_SETG:
                case X86InstructionId.X86_INS_SETGE:
                case X86InstructionId.X86_INS_SETA:
                case X86InstructionId.X86_INS_SETAE:
                case X86InstructionId.X86_INS_SETB:
                case X86InstructionId.X86_INS_SETBE:
                case X86InstructionId.X86_INS_SETS:
                case X86InstructionId.X86_INS_SETNS:
                    SetConditionCode(instr, instr.Id, details.Operands[0]);
                    break;

                case X86InstructionId.X86_INS_CMOVE:
                case X86InstructionId.X86_INS_CMOVNE:
                case X86InstructionId.X86_INS_CMOVL:
                case X86InstructionId.X86_INS_CMOVLE:
                case X86InstructionId.X86_INS_CMOVG:
                case X86InstructionId.X86_INS_CMOVGE:
                case X86InstructionId.X86_INS_CMOVA:
                case X86InstructionId.X86_INS_CMOVAE:
                case X86InstructionId.X86_INS_CMOVB:
                case X86InstructionId.X86_INS_CMOVBE:
                case X86InstructionId.X86_INS_CMOVS:
                case X86InstructionId.X86_INS_CMOVNS:
                    ParseConditionalMove(instr);
                    break;

                case X86InstructionId.X86_INS_BT:
                    ParseBitTest(instr);
                    break;

                case X86InstructionId.X86_INS_SHLD:
                    ParseShiftDouble(instr);
                    break;

                case X86InstructionId.X86_INS_BSF:
                    ParseBitScan(instr, false);
                    break;

                case X86InstructionId.X86_INS_BSR:
                    ParseBitScan(instr, true);
                    break;

                default:
                    {
                        if (BinaryOperators.TryGetValue(instr.Id, out var op))
                            ParseComplexBinaryOperation(instr, op);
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

        CompleteRegisterControlFlow();

        return new Function(functionName, (ulong)asm[0].Address)
        {
            Blocks = Blocks,
            Values = Values,
            PointerSize = PointerSize,
            HasReturnAddress = hasReturnAddress,
            RegisterWrites = _stackRegisterWrites.Select(write => write with { Value = ResolveRegisterValue(write.Value) }).ToArray(),
        };
    }
}
