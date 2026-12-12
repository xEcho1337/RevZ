using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Numerics;
using Gee.External.Capstone.X86;
using RevZ.Core.IR;

namespace RevZ.Core.Decompilation.x86;

public partial class X86IrBuilder
{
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

    private static bool TryFoldBinary(BinaryOperation.Operator op, Value lhs, Value rhs, byte size, out long result)
    {
        if (lhs is not Const left || rhs is not Const right)
        {
            result = 0;
            return false;
        }

        var bits = size * 8;
        var mask = bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;
        var l = unchecked((ulong)left.Immediate) & mask;
        var r = unchecked((ulong)right.Immediate) & mask;
        var value = op switch
        {
            BinaryOperation.Operator.Add => l + r,
            BinaryOperation.Operator.Sub => l - r,
            BinaryOperation.Operator.Mul => l * r,
            BinaryOperation.Operator.And => l & r,
            BinaryOperation.Operator.Or => l | r,
            BinaryOperation.Operator.Xor => l ^ r,
            BinaryOperation.Operator.LShift => l << (int)(r & (ulong)(bits - 1)),
            BinaryOperation.Operator.RShiftLogical => l >> (int)(r & (ulong)(bits - 1)),
            BinaryOperation.Operator.RShift => unchecked((ulong)((long)(l << (64 - bits)) >> (int)(r & (ulong)(bits - 1)))),
            _ => 0,
        } & mask;
        result = unchecked((long)value);
        return op != BinaryOperation.Operator.Div;
    }

    private void ParseSbb(X86Instruction instr)
    {
        var dest = instr.Details.Operands[0];
        var src = instr.Details.Operands[1];

        if (dest.Type != X86OperandType.Register || src.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var destination = Registers.GetRegister(dest.Register);
        var carry = _lastCarry as Const;

        if (carry == null && _lastComparison is { } comparison
            && TryGetConst(comparison.Lhs, out var cmpLhs)
            && TryGetConst(comparison.Rhs, out var cmpRhs))
            carry = CreateConstValue(false, TypeInfo.Bit8, UnsignedLess(cmpLhs, cmpRhs, dest.Size) ? 1 : 0);

        if (dest.Register.Id == src.Register.Id && carry is not null)
        {
            var result = carry.Immediate == 0 ? 0L : -1L;
            WriteRegister(destination, CreateConstValue(false, destination.Size, result), (ulong)instr.Address);
        }
        else
        {
            InvalidateUnsupportedInstruction(instr);
        }

        _lastComparison = null;
        _lastOverflow = null;
        _lastCarry = null;
    }

    private void ParseUnaryConstant(X86Instruction instr, Func<long, long> operation)
    {
        var destination = instr.Details.Operands[0];

        if (destination.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var register = Registers.GetRegister(destination.Register);
        var value = GetRegister(destination.Register, instr);

        if (!TryGetConst(value, out var raw))
        {
            var address = (ulong)instr.Address;
            var resultValue = CreateNamedValue("unary", new IntType(false, destination.Size));
            var op = instr.Id == X86InstructionId.X86_INS_NEG ? BinaryOperation.Operator.Sub : BinaryOperation.Operator.Xor;
            var constant = CreateConstValue(false, destination.Size, op == BinaryOperation.Operator.Sub ? 0 : -1);
            Add(new BinaryOperation(op, resultValue, constant, value), [constant, value], address);
            WriteRegister(register, resultValue, address);

            if (instr.Id == X86InstructionId.X86_INS_NEG)
            {
                CreateComparison(resultValue, CreateConstValue(false, destination.Size, 0), address);
                _lastOverflow = null;
                _lastCarry = null;
            }

            return;
        }

        var bits = destination.Size * 8;
        var mask = bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;

        var result = operation(raw) & (long)mask;
        WriteRegister(register, CreateConstValue(false, destination.Size, result), (ulong)instr.Address);

        if (instr.Id == X86InstructionId.X86_INS_NEG)
        {
            CreateComparison(CreateConstValue(false, destination.Size, result),
                CreateConstValue(false, destination.Size, 0), (ulong)instr.Address);
            _lastOverflow = CreateConstValue(false, 1, (unchecked((ulong)raw) & mask) == (1UL << (bits - 1)) ? 1 : 0);
            _lastCarry = CreateConstValue(false, 1, (unchecked((ulong)raw) & mask) != 0 ? 1 : 0);
        }
    }

    private void ParseImul(X86Instruction instr)
    {
        var operands = instr.Details.Operands;
        if (operands.Length == 1)
        {
            ParseMul(instr, true);
            return;
        }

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

        ParseComplexBinaryOperation(instr, BinaryOperation.Operator.Mul, false);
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
        if (TryGetConst(rax, out var lhs) && TryGetConst(source, out var rhs))
        {
            var bits = operand.Size * 8;
            var left = ToMultiplyInteger(lhs, operand.Size, signed);
            var right = ToMultiplyInteger(rhs, operand.Size, signed);
            var product = left * right;
            var high = product >> bits;

            _lastOverflow = CreateConstValue(
                false,
                TypeInfo.Bit8,
                OverflowHigh(lhs, rhs, operand.Size, signed) ? 1 : 0);
            WriteRegister(
                Registers.RDX with { Size = operand.Size },
                CreateConstValue(signed, operand.Size, (long)high),
                (ulong)instr.Address);
        }
        else
        {
            _lastOverflow = UnknownRegister(Registers.RAX);
            WriteRegister(Registers.RDX with { Size = operand.Size }, UnknownRegister(Registers.RDX), (ulong)instr.Address);
        }
        _lastComparison = null;
    }

    private static BigInteger ToMultiplyInteger(long value, byte size, bool signed)
    {
        var bits = size * 8;
        var mask = bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;
        var raw = unchecked((ulong)value) & mask;
        if (!signed)
            return new BigInteger(raw);

        var sign = 1UL << (bits - 1);
        return (raw & sign) == 0
            ? new BigInteger(raw)
            : new BigInteger(raw) - (BigInteger.One << bits);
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

    public void ParseBinaryOperation(X86Instruction instr, Value srcValue, BinaryOperation.Operator op, TypeInfo type,
        bool zerosItself, bool createFlags = true)
    {
        var addr = (ulong)instr.Address;
        var dest = instr.Details.Operands[0]; // destination operand

        Value destValue;
        NamedValue resultValue;
        Value? flagResult = null;
        switch (dest.Type)
        {
            case X86OperandType.Register:
                {
                    destValue = zerosItself ? srcValue : GetRegister(dest.Register, instr);
                    // Stack-pointer updates are address arithmetic. Preserve the
                    // pointer type so later stores and AST emission keep the
                    // distinction between an address and an integer value.
                    var isPointerArithmetic = op is BinaryOperation.Operator.Add or BinaryOperation.Operator.Sub
                                              && (destValue.Type is PointerType || IsStackPointer(dest.Register));

                    if (isPointerArithmetic)
                        type = AddressType;

                    resultValue = CreateNamedValue("arith", type);

                    Value produced = resultValue;

                    if (zerosItself)
                        produced = CreateConstValue(false, dest.Size, 0);
                    else if (TryFoldBinary(op, destValue, srcValue, dest.Size, out var folded))
                        produced = CreateConstValue(false, dest.Size, folded);
                    else
                        Add(new BinaryOperation(op, resultValue, destValue, srcValue), [destValue, srcValue], addr);

                    _lastOverflow = op is BinaryOperation.Operator.Add or BinaryOperation.Operator.Sub
                                     && TryGetConst(destValue, out var overflowLhs)
                                     && TryGetConst(srcValue, out var overflowRhs)
                        ? CreateConstValue(false, TypeInfo.Bit8,
                            SignedOverflow(op, overflowLhs, overflowRhs, dest.Size) ? 1 : 0)
                        : op is BinaryOperation.Operator.And
                            or BinaryOperation.Operator.Or
                            or BinaryOperation.Operator.Xor
                            ? CreateConstValue(false, TypeInfo.Bit8, 0)
                            : null;
                    if (instr.Id == X86InstructionId.X86_INS_INC)
                        produced = TruncateIncrement(produced, dest.Size, addr);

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
                        ],
                        addr
                    );

                    var stored = instr.Id == X86InstructionId.X86_INS_INC
                        ? TruncateIncrement(resultValue, dest.Size, addr) : resultValue;
                    Add(new Store(mem, stored), [mem, stored], addr);
                    flagResult = stored;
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

        if (instr.Id == X86InstructionId.X86_INS_INC)
        {
            // INC sets OF when the largest signed value wraps to the smallest.
            var maximum = long.MaxValue >> (64 - dest.Size * 8);
            var limit = CreateConstValue(true, dest.Size, maximum);
            var overflow = CreateNamedValue("overflow", new BooleanType());
            Add(new Comparison(overflow, destValue, limit, Comparison.Operand.Equal, false),
                [destValue, limit], addr);
            _lastOverflow = overflow;
            // INC preserves CF; leave _lastCarry unchanged.
        }

        switch (instr.Id)
        {
            case X86InstructionId.X86_INS_INC:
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

    private Value TruncateIncrement(Value value, byte size, ulong address)
    {
        if (size == 8 || value is Const)
            return value;

        var mask = CreateConstValue(false, TypeInfo.Bit64, (1L << (size * 8)) - 1);
        var result = CreateNamedValue("inc", new IntType(false, size));
        Add(new BinaryOperation(BinaryOperation.Operator.And, result, value, mask), [value, mask], address);
        return result;
    }

    public void ParseComplexBinaryOperation(X86Instruction instr, BinaryOperation.Operator op, bool createFlags = true)
    {
        var addr = (ulong)instr.Address;
        var details = instr.Details;

        var src = instr.Details.Operands[1]; // source operand
        var dest = instr.Details.Operands[0]; // dest operand

        var zerosItself = dest.Type == X86OperandType.Register
                          && src.Type == X86OperandType.Register
                          && dest.Register.Id == src.Register.Id
                          && op is BinaryOperation.Operator.Xor or BinaryOperation.Operator.Sub;

        var type = new IntType(src.Type == X86OperandType.Immediate, dest.Size);
        var srcValue = src.Type switch
        {
            // Xor and Sub may reset the register to zero if the register is the same
            X86OperandType.Register => ReadRegisterOperand(src, dest, instr, zerosItself),
            X86OperandType.Immediate => ReadImmediateOperand(src, instr, details),
            X86OperandType.Memory => ReadMemoryOperand(src, instr, addr),
            _ => throw new InvalidEncodingException(instr)
        };
        ParseBinaryOperation(instr, srcValue, op, type, zerosItself, createFlags);
    }
}
