using System;
using System.Linq;
using Gee.External.Capstone.X86;
using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder;
using CapstoneX86Register = Gee.External.Capstone.X86.X86Register;

namespace RevZ.Core.Decompilation.x86;

public partial class X86IrBuilder
{
    private static bool IsStackPointer(CapstoneX86Register register)
        => register.Id is X86RegisterId.X86_REG_RSP or X86RegisterId.X86_REG_RBP;

    private Value UnknownRegister(Register register)
        => CreateNamedValue($"unknown_{register.Name}", new UnknownType(TypeInfo.Bit64));

    private void ParseCmpxchg(X86Instruction instr)
    {
        var operands = instr.Details.Operands;
        if (operands.Length != 2
            || operands[0].Type != X86OperandType.Register
            || operands[1].Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var destination = Registers.GetRegister(operands[0].Register);
        var source = GetRegister(operands[1].Register, instr);
        var accumulator = Registers.RAX with { Size = destination.Size };
        var accumulatorValue = GetRegister(accumulator, (ulong)instr.Address);
        var destinationValue = GetRegister(destination, (ulong)instr.Address);
        _lastComparison = new LastComparison(accumulatorValue, destinationValue, (ulong)instr.Address);

        if (!TryGetConst(accumulatorValue, out var lhs)
            || !TryGetConst(destinationValue, out var rhs))
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        _lastCarry = CreateConstValue(false, TypeInfo.Bit8, UnsignedLess(lhs, rhs, destination.Size) ? 1 : 0);
        if (lhs == rhs)
            WriteRegister(destination, source, (ulong)instr.Address);
        else
            WriteRegister(accumulator, destinationValue, (ulong)instr.Address);
    }

    private NamedValue LoadOperand(X86Operand operand, X86Instruction instr)
    {
        var address = ComputeMemAddr(operand.Memory, instr);
        var value = CreateNamedValue("load", new UnknownType(operand.Size));
        Add(new Load(value, address), address, (ulong)instr.Address);
        return value;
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
                    var v1 = CreateNamedValue("comp_mem", AddressType);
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
                    var v1 = CreateNamedValue("comp_mem", AddressType);
                    Add(
                        new BinaryOperation(BinaryOperation.Operator.Add, v1, values[0], values[1]),
                        [values[0], values[1]],
                        addr
                    );

                    var v2 = CreateNamedValue("comp_mem", AddressType);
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
        if (sourceValue is Const constant)
        {
            var bits = source.Size * 8;
            var raw = unchecked((ulong)constant.Immediate);
            var value = signed && bits < 64
                ? unchecked((long)((raw ^ (1UL << (bits - 1))) - (1UL << (bits - 1))))
                : unchecked((long)raw);
            if (destination.Size < 8)
                value = unchecked((long)((ulong)value & ((1UL << (destination.Size * 8)) - 1)));
            WriteRegister(destinationRegister,
                CreateConstValue(signed, destination.Size, value), (ulong)instr.Address);
            return;
        }
        var result = CreateNamedValue(
            destinationRegister.ToString(),
            new IntType(signed, destination.Size));
        Instruction extension = signed
            ? new SignExtend(result, sourceValue, destination.Size)
            : new ZeroExtend(result, sourceValue, destination.Size);
        Add(extension, sourceValue, (ulong)instr.Address);
        // Remember the narrow source so later low-alias reads can skip the mask.
        if (!signed)
            _zeroExtendedSources[result] = sourceValue;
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

    private Value ReadRegisterOperand(X86Operand src, X86Operand dest, X86Instruction instr, bool zerosItself)
    {
        return zerosItself ? CreateConstValue(false, dest.Size, 0) : GetRegister(src.Register, instr);
    }

    private NamedValue ReadMemoryOperand(X86Operand src, X86Instruction instr, ulong addr)
    {
        var mem = ComputeMemAddr(src.Memory, instr);
        var srcValue = CreateNamedValue(null, new IntType(false, PointerSize));
        Add(new Load(srcValue, mem), mem, addr);
        return srcValue;
    }

    private Const ReadImmediateOperand(X86Operand src, X86Instruction instr, X86InstructionDetail details)
    {
        var signExtend = instr.Id switch
        {
            X86InstructionId.X86_INS_ADD =>
                (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x05 })) // REX.W + 05 id
                || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && ModRm.GetReg(details.ModRm) == 0) // REX.W + 81 /0 id
                || (details.Opcode.SequenceEqual(new byte[] { 0x83 }) && ModRm.GetReg(details.ModRm) == 0), // REX.W + 83 /0 ib, 83 /0 ib
            X86InstructionId.X86_INS_OR =>
                (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x0D })) // REX.W + 0D id
                || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && ModRm.GetReg(details.ModRm) == 1) // REX.W + 81 /1 id
                || (details.Opcode.SequenceEqual(new byte[] { 0x83 }) && ModRm.GetReg(details.ModRm) == 1), // REX.W + 83 /1 ib, 83 /1 ib
            X86InstructionId.X86_INS_AND =>
                (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x25 })) // REX.W + 25 id
                || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && ModRm.GetReg(details.ModRm) == 4) // REX.W + 81 /4 id
                || (details.Opcode.SequenceEqual(new byte[] { 0x83 }) && ModRm.GetReg(details.ModRm) == 4), // REX.W + 83 /4 ib, 83 /4 ib
            X86InstructionId.X86_INS_SUB =>
                (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x2D })) // REX.W + 2D id
                || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && ModRm.GetReg(details.ModRm) == 5) // REX.W + 81 /5 id
                || (details.Opcode.SequenceEqual(new byte[] { 0x83 }) && ModRm.GetReg(details.ModRm) == 5), // REX.W + 83 /5 ib, 83 /5 ib
            X86InstructionId.X86_INS_XOR =>
                (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x35 })) // REX.W + 35 id
                || (Rex.W(details.Rex) && details.Opcode.SequenceEqual(new byte[] { 0x81 }) && ModRm.GetReg(details.ModRm) == 6) // REX.W + 81 /6 id
                || (details.Opcode.SequenceEqual(new byte[] { 0x83 }) && ModRm.GetReg(details.ModRm) == 6), // REX.W + 83 /6 ib, 83 /6 ib

            X86InstructionId.X86_INS_SAL => false,
            X86InstructionId.X86_INS_SHL => false,
            X86InstructionId.X86_INS_SHR => false,
            X86InstructionId.X86_INS_SAR => false,
            X86InstructionId.X86_INS_IMUL => false,

            _ => throw new NotImplementedException("sign-extend check for " + instr.Id),
        };

        return CreateConstValue(signExtend, src.Size, src.Immediate);
    }
}
