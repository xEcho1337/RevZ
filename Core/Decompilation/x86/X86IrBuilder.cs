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

internal sealed class InvalidEncodingException : Exception
{
    public InvalidEncodingException(X86Instruction instr)
        : base($"Invalid encoding for instruction {instr.Id}")
    { }

    public InvalidEncodingException(X86MemoryOperandValue mem)
        : base($"Invalid encoding for memory operand {mem}")
    { }
}

// TODO: Abstract IR builder to support more architectures
public class X86IrBuilder(
    byte pointerSize,
    ImmutableArray<CallingConvention>? callConvs = null,
    X86CpuProfile cpuProfile = X86CpuProfile.RyzenZen4,
    IReadOnlySet<ulong>? noReturnTargets = null) : IrBuilder
{
    // TODO: when C# 15 will be released use a union
    private record LastComparison(Value Lhs, Value Rhs, ulong Address);

    public byte PointerSize { get; init; } = pointerSize;

    public X86CpuProfile CpuProfile { get; init; } = cpuProfile;

    private IReadOnlySet<ulong> NoReturnTargets { get; } = noReturnTargets ?? new HashSet<ulong>();

    private bool UsesRyzenSemantics => CpuProfile == X86CpuProfile.RyzenZen4;

    private PointerType AddressType
        => new(new IntType(false, PointerSize), PointerSize);

    private static bool IsStackPointer(CapstoneX86Register register)
        => register.Id is X86RegisterId.X86_REG_RSP or X86RegisterId.X86_REG_RBP;
    public ImmutableArray<CallingConvention> CallConvs { get; init; } = callConvs ?? CallingConventions.Conventions;

    private LastComparison? _lastComparison;
    private Value? _lastOverflow;
    private Value? _lastCarry;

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

    private Value UnknownRegister(Register register)
        => CreateNamedValue($"unknown_{register.Name}", new UnknownType(TypeInfo.Bit64));

    private void SetConditionCode(X86Instruction instr, X86InstructionId id, X86Operand destination)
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
                X86InstructionId.X86_INS_SETNP => !HasEvenParity((byte)lhs),
                _ => (bool?)null
            };
            result = condition.HasValue
                ? CreateConstValue(false, TypeInfo.Bit8, condition.Value ? 1 : 0)
                : CreateNamedValue("setcc", new IntType(false, TypeInfo.Bit8));
        }
        else
        {
            result = CreateNamedValue("setcc", new IntType(false, TypeInfo.Bit8));
        }

        var address = (ulong)instr.Address;
        switch (destination.Type)
        {
            case X86OperandType.Register:
                WriteRegister(Registers.GetRegister(destination.Register), result, address);
                break;
            case X86OperandType.Memory:
                var memory = ComputeMemAddr(destination.Memory, instr);
                if (result.Type.Size != TypeInfo.Bit8)
                {
                    var narrowed = CreateNamedValue("setcc", new IntType(false, TypeInfo.Bit8));
                    Add(new Copy(narrowed, result), result, address);
                    result = narrowed;
                }
                Add(new Store(memory, result), [memory, result], address);
                break;
            case X86OperandType.Invalid:
            case X86OperandType.Immediate:
            default:
                throw new InvalidEncodingException(instr);
        }
        _lastComparison = null;
        _lastOverflow = null;
        _lastCarry = null;
    }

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

    private static bool UnsignedLess(long lhs, long rhs, byte size)
    {
        var mask = size >= 8 ? ulong.MaxValue : (1UL << (size * 8)) - 1;
        return (unchecked((ulong)lhs) & mask) < (unchecked((ulong)rhs) & mask);
    }

    private static bool SignedOverflow(BinaryOperation.Operator op, long lhs, long rhs, byte size)
    {
        var bits = size * 8;
        var mask = bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;
        var sign = 1UL << (bits - 1);

        var left = unchecked((ulong)lhs) & mask;
        var right = unchecked((ulong)rhs) & mask;

        var leftSigned = (long)((left ^ sign) - sign);
        var rightSigned = (long)((right ^ sign) - sign);

        var result = op == BinaryOperation.Operator.Add
            ? leftSigned + rightSigned
            : leftSigned - rightSigned;

        var min = -(1L << (bits - 1));
        var max = (1L << (bits - 1)) - 1;

        return result < min || result > max;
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

    private void ParseRotate(X86Instruction instr)
    {
        var destination = instr.Details.Operands[0];
        var countOperand = instr.Details.Operands[1];

        if (destination.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var dest = Registers.GetRegister(destination.Register);
        var value = GetRegister(destination.Register, instr);
        var count = countOperand.Type == X86OperandType.Immediate
            ? CreateConstValue(false, countOperand.Size, countOperand.Immediate)
            : GetRegister(countOperand.Register, instr);

        if (!TryGetConst(value, out var raw) || !TryGetConst(count, out var amount))
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var bits = destination.Size * 8;
        var shift = (int)(amount & (bits - 1));
        var mask = bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;
        var rotated = shift == 0
            ? unchecked((ulong)raw) & mask
            : ((unchecked((ulong)raw) >> shift) | (unchecked((ulong)raw) << (bits - shift))) & mask;

        WriteRegister(dest, CreateConstValue(false, destination.Size, unchecked((long)rotated)), (ulong)instr.Address);
        var previousOverflow = _lastOverflow;
        _lastOverflow = shift switch
        {
            0 => previousOverflow,
            1 => CreateConstValue(false, TypeInfo.Bit8,
                (long)(((rotated >> (bits - 1)) ^ (rotated >> (bits - 2))) & 1)),
            _ when UsesRyzenSemantics => previousOverflow,
            _ => null,
        };
        _lastComparison = null;
        _lastCarry = shift == 0 ? _lastCarry : CreateConstValue(false, TypeInfo.Bit8, (long)(rotated >> (bits - 1)));
    }

    private void ParseRotateThroughCarry(X86Instruction instr)
    {
        var destination = instr.Details.Operands[0];
        var countOperand = instr.Details.Operands[1];
        if (destination.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var dest = Registers.GetRegister(destination.Register);
        var value = GetRegister(destination.Register, instr);
        var count = countOperand.Type == X86OperandType.Immediate
            ? CreateConstValue(false, countOperand.Size, countOperand.Immediate)
            : GetRegister(countOperand.Register, instr);
        if (!TryGetConst(value, out var raw) || !TryGetConst(count, out var amount))
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var bits = destination.Size * 8;
        var shift = (int)(amount & 0x1f);
        var effective = shift % (bits + 1);
        if (effective == 0)
        {
            _lastComparison = null;
            return;
        }

        var carry = _lastCarry is Const c && c.Immediate != 0 ? 1UL : 0UL;
        var extended = (carry << bits) | (unchecked((ulong)raw) & ((1UL << bits) - 1));
        extended = ((extended << effective) | (extended >> (bits + 1 - effective))) & ((1UL << (bits + 1)) - 1);
        WriteRegister(dest, CreateConstValue(false, destination.Size, unchecked((long)(extended & ((1UL << bits) - 1)))), (ulong)instr.Address);

        _lastCarry = CreateConstValue(false, TypeInfo.Bit8, (long)(extended >> bits));
        var previousOverflow = _lastOverflow;
        _lastOverflow = effective switch
        {
            1 => CreateConstValue(false, TypeInfo.Bit8,
                (long)(((extended >> (bits - 1)) ^ (extended >> (bits - 2))) & 1)),
            _ when UsesRyzenSemantics => previousOverflow,
            _ => null,
        };

        _lastComparison = null;
    }

    private static bool HasEvenParity(byte value)
        => (BitOperations.PopCount(value) & 1) == 0;

    private void ParseBitScan(X86Instruction instr, bool leading)
    {
        var destination = instr.Details.Operands[0];
        var source = instr.Details.Operands[1];

        if (destination.Type != X86OperandType.Register || source.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var dest = Registers.GetRegister(destination.Register);
        var old = GetRegister(destination.Register, instr);
        var input = GetRegister(source.Register, instr);
        var result = old;

        if (TryGetConst(input, out var raw))
        {
            var bits = source.Size * 8;
            var value = unchecked((ulong)raw);
            if (value != 0)
            {
                var index = leading
                    ? BitOperations.LeadingZeroCount(value) - (64 - bits)
                    : BitOperations.TrailingZeroCount(value);
                result = CreateConstValue(false, destination.Size, index);
            }
            else
            {
                result = UsesRyzenSemantics ? old : UnknownRegister(dest);
            }
        }

        WriteRegister(dest, result, (ulong)instr.Address);
        _lastComparison = new LastComparison(input, CreateConstValue(false, source.Size, 0), (ulong)instr.Address);
        _lastOverflow = null;
    }

    private void ParseLzcnt(X86Instruction instr)
    {
        var destination = instr.Details.Operands[0];
        var source = instr.Details.Operands[1];

        if (destination.Type != X86OperandType.Register || source.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var input = GetRegister(source.Register, instr);

        if (!TryGetConst(input, out var raw))
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var bits = source.Size * 8;
        var value = unchecked((ulong)raw);
        var count = value == 0 ? bits : BitOperations.LeadingZeroCount(value) - (64 - bits);

        WriteRegister(Registers.GetRegister(destination.Register),
            CreateConstValue(false, destination.Size, count), (ulong)instr.Address);

        _lastComparison = null;
        _lastOverflow = null;
        _lastCarry = CreateConstValue(false, TypeInfo.Bit8, value == 0 ? 1 : 0);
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
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var bits = destination.Size * 8;
        var mask = bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;

        var result = operation(raw) & (long)mask;
        WriteRegister(register, CreateConstValue(false, destination.Size, result), (ulong)instr.Address);
        _lastComparison = null;
        _lastOverflow = null;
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

    private NamedValue LoadOperand(X86Operand operand, X86Instruction instr)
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

    private static bool IsUndefinedArgument(Value value, Register register)
        => value is InitialRegisterValue v && v.Register == register;

    private (FrozenDictionary<Register, Value>, FrozenSet<Register>) CaptureCallRegisters(ulong address)
    {
        var values = new Dictionary<Register, Value>();
        var defined = new HashSet<Register>();

        foreach (var register in CallConvs.SelectMany(callConv => callConv.Arguments).Distinct())
        {
            var hasValue = Regs.ContainsKey(register)
                || Predecessors.Any(pred => pred.Registers.ContainsKey(register));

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

    private bool IsNoReturnTarget(OperatorTarget target)
        => target is TargetAbsolute { Value: Const value }
           && NoReturnTargets.Contains(unchecked((ulong)value.Immediate));

    // Function entry, instructions after control flow, and direct jump targets.
    private HashSet<ulong> CollectLeaders(X86Instruction[] asm)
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
            var noReturn = instr.Id == X86InstructionId.X86_INS_CALL
                && instr.Details.Operands[0] is { Type: X86OperandType.Immediate } call
                && NoReturnTargets.Contains(unchecked((ulong)call.Immediate));
            if (!isJump && instr.Id != X86InstructionId.X86_INS_RET && !noReturn)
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
                    SetConditionCode(instr, instr.Id, details.Operands[0]);
                    break;

                case X86InstructionId.X86_INS_CMOVE:
                case X86InstructionId.X86_INS_CMOVNE:
                    ParseConditionalMove(instr);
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
        };
    }

    private Dictionary<ulong, ulong[]> CollectPredecessors(X86Instruction[] asm, HashSet<ulong> leaders)
    {
        var incoming = leaders.ToDictionary(address => address, _ => new HashSet<ulong>());
        var entry = (ulong)asm[0].Address;
        var source = entry;
        for (var index = 0; index < asm.Length; index++)
        {
            var instruction = asm[index];
            var address = (ulong)instruction.Address;
            if (leaders.Contains(address))
                source = address;
            var conditional = JccInfo.ContainsKey(instruction.Id);
            var jump = conditional || instruction.Id == X86InstructionId.X86_INS_JMP;
            if (jump && instruction.Details.Operands[0] is { Type: X86OperandType.Immediate } operand
                && incoming.TryGetValue(unchecked((ulong)operand.Immediate), out var targets))
                targets.Add(source);

            var noReturn = instruction.Id == X86InstructionId.X86_INS_CALL
                && instruction.Details.Operands[0] is { Type: X86OperandType.Immediate } call
                && NoReturnTargets.Contains(unchecked((ulong)call.Immediate));
            if (instruction.Id != X86InstructionId.X86_INS_JMP
                && instruction.Id != X86InstructionId.X86_INS_RET && !noReturn
                && index + 1 < asm.Length
                && incoming.TryGetValue((ulong)asm[index + 1].Address, out var fallThrough))
                fallThrough.Add(source);
        }
        return incoming.ToDictionary(pair => pair.Key, pair => pair.Value.Order().ToArray());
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
        bool? takeCondition = null;
        if (_lastComparison is { } comparison
            && TryGetConst(comparison.Lhs, out var lhs)
            && TryGetConst(comparison.Rhs, out var rhs))
        {
            takeCondition = instr.Id == X86InstructionId.X86_INS_CMOVE ? lhs == rhs : lhs != rhs;
            selected = takeCondition.Value ? sourceValue : oldValue;
        }

        if (takeCondition == false)
        {
            // In 64-bit mode a not-taken CMOV with a 32-bit destination still
            // clears the upper half of the canonical register.
            if (PointerSize == 8 && destinationRegister.Size == TypeInfo.Bit32)
                WriteRegister(destinationRegister, oldValue, (ulong)instr.Address);
        }
        else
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
