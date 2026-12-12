using System.Numerics;
using Gee.External.Capstone.X86;
using RevZ.Core.IR;

namespace RevZ.Core.Decompilation.x86;

public partial class X86IrBuilder
{
    // TODO: when C# 15 will be released use a union
    private record LastComparison(Value Lhs, Value Rhs, ulong Address);

    private LastComparison? _lastComparison;

    private Value? _lastOverflow;

    private Value? _lastCarry;

    private void CreateComparison(Value lhs, Value? rhs, ulong address)
    {
        _lastComparison = new LastComparison(lhs, rhs ?? CreateConstValue(null, TypeInfo.Bit8, 0), address);
    }

    private void SetConditionCode(X86Instruction instr, X86InstructionId id, X86Operand destination)
    {
        Value result;
        if (id == X86InstructionId.X86_INS_SETO && _lastOverflow is { } overflow)
        {
            result = overflow;
        }
        else if (CreateFlagCondition(id, (ulong)instr.Address) is { } conditionValue)
        {
            result = conditionValue;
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
    }

    private Value? CreateFlagCondition(X86InstructionId id, ulong address)
    {
        (Comparison.Operand Op, bool Signed)? info = id switch
        {
            X86InstructionId.X86_INS_SETE or X86InstructionId.X86_INS_CMOVE => (Comparison.Operand.Equal, false),
            X86InstructionId.X86_INS_SETNE or X86InstructionId.X86_INS_CMOVNE => (Comparison.Operand.NotEqual, false),
            X86InstructionId.X86_INS_SETL or X86InstructionId.X86_INS_CMOVL => (Comparison.Operand.Less, true),
            X86InstructionId.X86_INS_SETLE or X86InstructionId.X86_INS_CMOVLE => (Comparison.Operand.LessEqual, true),
            X86InstructionId.X86_INS_SETG or X86InstructionId.X86_INS_CMOVG => (Comparison.Operand.Greater, true),
            X86InstructionId.X86_INS_SETGE or X86InstructionId.X86_INS_CMOVGE => (Comparison.Operand.GreaterEqual, true),
            X86InstructionId.X86_INS_SETB or X86InstructionId.X86_INS_CMOVB => (Comparison.Operand.Less, false),
            X86InstructionId.X86_INS_SETBE or X86InstructionId.X86_INS_CMOVBE => (Comparison.Operand.LessEqual, false),
            X86InstructionId.X86_INS_SETA or X86InstructionId.X86_INS_CMOVA => (Comparison.Operand.Greater, false),
            X86InstructionId.X86_INS_SETAE or X86InstructionId.X86_INS_CMOVAE => (Comparison.Operand.GreaterEqual, false),
            X86InstructionId.X86_INS_SETS or X86InstructionId.X86_INS_CMOVS => (Comparison.Operand.Less, true),
            X86InstructionId.X86_INS_SETNS or X86InstructionId.X86_INS_CMOVNS => (Comparison.Operand.GreaterEqual, true),
            _ => null,
        };

        if (info == null || _lastComparison is not { } comparison)
            return null;

        var result = CreateNamedValue("condition", new BooleanType());
        var lhs = comparison.Lhs;
        var rhs = comparison.Rhs;

        if (id is X86InstructionId.X86_INS_SETS or X86InstructionId.X86_INS_SETNS
            or X86InstructionId.X86_INS_CMOVS or X86InstructionId.X86_INS_CMOVNS)
        {
            var difference = CreateNamedValue("sign_input", new IntType(false, lhs.Type.Size));
            Add(new BinaryOperation(BinaryOperation.Operator.Sub, difference, lhs, rhs), [lhs, rhs], address);
            lhs = difference;
            rhs = CreateConstValue(false, lhs.Type.Size, 0);
        }

        Add(new Comparison(result, lhs, rhs, info.Value.Op, info.Value.Signed), [lhs, rhs], address);
        return result;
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

    private static bool HasEvenParity(byte value)
        => (BitOperations.PopCount(value) & 1) == 0;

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

        var address = (ulong)instr.Address;
        Value selected;

        if (CreateFlagCondition(instr.Id, address) is { } condition)
        {
            var result = CreateNamedValue("select", new IntType(false, destinationRegister.Size));
            Add(new Select(result, condition, sourceValue, oldValue), [condition, sourceValue, oldValue], address);
            selected = result;
        }
        else
        {
            selected = UnknownRegister(destinationRegister);
        }

        WriteRegister(destinationRegister, selected, address);
    }
}
